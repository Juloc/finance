# FullWorth inventory: bank connections and imports

Scope: how money data enters FullWorth through bank connections (Enable Banking, FinTS) and file imports.
Read-only inventory of the FullWorth repository (Juloc/FullWorth) at commit `070db14e` (release 0.90.0). No personal data.
Paths are relative to `src/` unless they start with `tests/` or `docs/`. `BS` = `FullWorth.Banking/Services/BankSyncService.cs`.
Existing prose docs: `docs/BANKING.md`, `docs/BANKING_SAFETY.md`, `docs/IMPORT.md`. They are mostly right but partly stale (see section 12). Where they disagree with code, this file follows the code.

## 0. Read this first (switch-day risks)

| # | Finding | Where | Why it matters |
|---|---|---|---|
| 1 | **All runtime banking settings live in the database, not in files.** Production compose carries no `EnableBanking__*`, `FinTs__*` or `Sync__*`. The admin menu ("Einstellungen dieser Installation") stores them in `auth.InstanceSettings` and publishes them into configuration before env vars. | `FullWorth.Web/Modules/Admin/InstanceSettingCatalogue.cs`, `InstanceSettingsModule.cs`; the production Compose file (in the private deploy repository) has only `Database__Password` and `ReceiptImports__AutoConfirm` | Dump `auth.InstanceSettings` of the old installation and compare with the new defaults. This is exactly the "provider wait time" trap. |
| 2 | Per-user Enable Banking application (app id + RSA private key, environment, active flag, redirect URLs) is stored encrypted in table `EnableBankingProfiles`; Control Panel refresh token in the same row. | `FullWorth.Backend/Modules/BankConnections/EnableBankingProfileStore.cs:88,90` | Must be migrated or re-created; the private key is not recoverable from Enable Banking. Without the app data encryption key (`data_encryption_key`) nothing decrypts. |
| 3 | The FinTS PIN and login are stored **inside** `BankConnections.AuthorizationId` as an encrypted JSON secret (also the parked TAN challenge, session state, hidden-account keys, BPD/UPD cache incl. system id). | `Banking/Services/IngFinTsService.cs:67-86,132-142`; `Backend/.../BankConnectionStore.cs:304` | Connection rows cannot be copied without the same encryption key. Safer to re-connect FinTS than to migrate. |
| 4 | Enable Banking consents are time-boxed (`ValidUntil`, max 365 days, 90 if the ASPSP states none). A new app means all connections need re-authorisation. | `BS:204-214` | Plan the re-consent day. |
| 5 | `Sync:*` hard floors in code ignore lower stored values (360 min). The admin catalogue allows values the code then clamps. | see section 7 | A "setting" can look honoured and be silently clamped. Port the clamps, not just the keys. |
| 6 | Balance types: Enable Banking `balance_type` is stored verbatim (tests use `CLBD`). The preference table that picks the "current" balance only knows `interimAvailable, closingAvailable, closingBooked, interimBooked, expected`. FinTS writes `closingBooked`. Unknown types rank last. | `BS:1431`; `Backend/Modules/Accounts/CurrentBalances.cs:63-72` | Possible latent mismatch (ISO codes vs. camelCase names). **Verify against production data** (`SELECT DISTINCT "BalanceType" FROM "BalanceSnapshots"`) before deciding the balance rule in the new app. |
| 7 | CODE-05 of the new base forbids `DateTime.Now`/`UtcNow`. FinTS message builder uses `DateTime.Now` (local time) in two headers; ingestion/registration use `DateTimeOffset.UtcNow`. | `FullWorth.FinTs/FinTsMessages.cs:205,247`; `Backend/.../IngestionService.cs:489,504` | Needs a `TimeProvider` seam; FinTS timestamps are in server-local time today. |
| 8 | "Saldenabgleich" does not exist as a name in the code (zero hits). The mechanisms behind it are listed in section 9 (recomputed anchor balance, `UseForBalanceHistory`, link/merge reconciliation). | `Backend/Modules/Import/FinanzguruBalance.cs`, `FinanzguruAccountReconciliationService.cs` | Confirm with the owner which of the three is meant. |

## 1. External packages and own code

| Area | NuGet packages (csproj) | Own code instead of a package |
|---|---|---|
| `FullWorth.FinTs` | **none** | Whole FinTS 3.0 PIN/TAN stack: wire codec (`FinTsWire.cs`), message builder (`FinTsMessages.cs`), response/segment parser (`FinTsResponse.cs`), HTTPS transport (`FinTsTransport.cs`), MT535 parser (`Mt535Parser.cs`), MT940 parsing inside `FinTsResponse.cs:520-545`. Links `Shared/Mt940Information.cs`. |
| `FullWorth.Banking` | `Microsoft.AspNetCore.OpenApi` 10.0.10, `Microsoft.OpenApi` 2.7.5 (both only for the standalone dev host, not needed unified) | Enable Banking REST client with RS256 JWT signing via `System.Security.Cryptography` (`EnableBankingClient.cs:~480`), request pacing, error classifier, control-panel sign-in (Firebase-style email link: `/api/relyingparty/*`, `/api/token`, `/api/applications`, `/api/get_today_stats`), sync engine. Project reference to `FullWorth.FinTs`. Links `Shared/SecretBootstrap.cs`, `FullWorthVersion.cs`, `UnifiedHost.cs`, `PublicUrl.cs`. |
| `FullWorth.Backend` (import and ingest side) | `Microsoft.AspNetCore.OpenApi`, `Microsoft.OpenApi`, `Microsoft.EntityFrameworkCore.Design` (design-time), `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.3, `Microsoft.Playwright` 1.62.0 (Amazon sync, not bank/import), `WebPush` 1.0.13 (not bank/import) | CSV reader, XLSX reader (`System.IO.Compression` + `System.Xml.Linq`), MT940 reader, CAMT reader, PDF statement readers, broker-PDF parser. External **binaries**, not packages: `pdftotext`, `pdftoppm`, `pdfinfo` (poppler-utils) and `tesseract` (+ `deu` data), installed in `FullWorth.Web/Dockerfile:64-65`. |
| `FullWorth.Web` (BFF only) | `Fido2`, `Indice.AspNetCore.Authentication.Apple`, `Microsoft.AspNetCore.Authentication.Google`, `Identity.EntityFrameworkCore`, `EntityFrameworkCore.Design`, `Npgsql.EntityFrameworkCore.PostgreSQL` | Proxy `/bff/banking/**` with PSU header rebuild (`Web/Security/BackendContext/BankingUserContextHandler.cs`). |

Base rule CODE-02 allows only Npgsql, Konscious Argon2, `Microsoft.IdentityModel.JsonWebTokens`, DuckDB. **Nothing in bank or import code needs another package.** RSA key generation (4096 bit), JWT signing, XLSX, XML, ZIP, HTTP all use the .NET platform. EF Core, OpenAPI, Playwright, WebPush are not needed for this area (DATA-01 also forbids ORMs: all import/ingest code here uses EF; much raw SQL via `RawSql` exists too).

## 2. Architecture and data flow

| Piece | What | Source |
|---|---|---|
| Hosting | One container. Web + Backend + Banking in one Kestrel process (`FullWorthHost__Unified=true`). Banking API under `/api/banking`, reachable only via BFF `/bff/banking/**` (allowlist `/api/banking/`). Callbacks `/connect/enable-banking/{callback,setup-callback,status-callback}` are anonymous. | `Banking/Hosting/BankingApplication.cs:20-86,98-101`; `Web/Program.cs:523,560-596` |
| Internal auth | Banking API key header `X-FullWorth-Banking-Key` (config `Security:ApiKey` in the banking host, `Services:BankingApiKey` in Web), compared fixed-time. Trusted user/space headers `X-FullWorth-User-Id`, `X-FullWorth-Space-Id` set by Web from the session; space comes from the query `fullWorthSpaceId`. Backend ingest uses `Backend:IngestKey`. | `BankingApplication.cs:84-85,755-770`; `Web/Program.cs:264-272,292`; `Banking/appsettings.json` |
| Banking to Backend | Banking has **no database**. It calls Backend over loopback HTTP (`Backend:BaseUrl`, blank = loopback in unified; timeout 5 min). Backend persists, encrypts and dedups. Hand-mirrored DTOs, no shared contract library. | `BankingApplication.cs:28-29,56-61`; `Banking/Backend/FullWorthBackendClient.cs` |
| Secrets bootstrap | Docker-secret `NAME_FILE` convention, secrets the installation owns are created at first start in `/run/fullworth-secrets` (data encryption key, internal key, ingest key, banking key, codex key). Production fails closed on missing/placeholder keys. | `Shared/SecretBootstrap.cs`; compose comment |
| Worker | `BankSyncWorker` (wake-up loop), `BankingProviderStatusWorker` (bank health feed), `BankingInstitutionCatalogWorker` (ASPSP catalogue). All wait for `ApplicationStarted`. | `BankingApplication.cs:76-79` |
| One sync at a time | Process-wide `BankSyncConcurrencyGate` (semaphore 1). Scheduled pass uses non-blocking try-enter, so a running manual sync makes a scheduled pass a no-op (`alreadyRunning`). Manual/FinTS flows use blocking enter. | `Banking/Services/BankSyncConcurrencyGate.cs`; `BS:410-414,509-510`; `IngFinTsService.cs:373-377` |

## 3. Enable Banking (PSD2 AIS)

### 3.1 API usage

| Topic | Behaviour | Source |
|---|---|---|
| Base URL | `https://api.enablebanking.com`, HttpClient timeout **90 s** | `BankingApplication.cs:37-42`; `EnableBankingOptions` in `EnableBankingClient.cs:11-32` |
| Auth | Per request a JWT: header `typ=JWT, alg=RS256, kid=<application id>`; payload `iss=enablebanking.com, aud=api.enablebanking.com, iat, exp=iat+3600`; signed with the application's RSA key (PKCS1 v1.5 SHA-256). Fresh JWT per request. | `EnableBankingClient.cs` `CreateJwt` |
| Endpoints used | `GET /application`, `GET /aspsps?country=..&service=AIS[&psu_type=..]`, `POST /auth`, `POST /sessions {code}`, `GET /sessions/{id}`, `DELETE /sessions/{id}`, `GET /accounts/{uid}/details`, `GET /accounts/{uid}/balances`, `GET /accounts/{uid}/transactions?strategy=..&date_from&date_to&continuation_key[&transaction_status]`, `GET /accounts/{uid}/transactions/{transaction_id}` | `EnableBankingClient.cs:~107-260` |
| Pacing | All AIS calls in the process are serialised and spaced by `MinimumRequestSpacingMilliseconds` (clamp 250-10000, default 1000), across users. The lease is held for the whole round trip. Control Panel calls bypass it. | `EnableBankingRequestPolicy.cs`; `EnableBankingClient.cs:401` |
| Retry | Only 408/500/502/503/504, `TransientRetryCount` (clamp 0-3, default 2). Delay = `Retry-After` if present, else `2^(attempt+1)` s + jitter [0,1), capped at **30 s**. **429 is never retried**, even though 429 is not in the transient list. | `EnableBankingClient.cs:396-440` |
| Error body | Error code read from `error_code`, then `code`, then `error`. Retry-After parsed as date or delta (delta relative to injected `TimeProvider`). | `EnableBankingClient.cs` `TryGetErrorCode`, `GetRetryAt` |
| Request validation | `transaction_status` only `BOOK, CNCL, HOLD, OTHR, PDNG, RJCT, SCHD` (no sync path uses it); requested accounts at most **50**, IBAN 15-34 alnum, other identification 1-256, scheme 1-64, issuer max 128. | `EnableBankingClient.cs:331-380` |
| PSU headers | Allowed: `Psu-Ip-Address, Psu-User-Agent, Psu-Referer, Psu-Accept, Psu-Accept-Charset, Psu-Accept-Encoding, Psu-Accept-language, Psu-Geo-Location`. Rule: send the ASPSP's complete `required_psu_headers` set or **no** PSU headers (partial set triggers `PSU_HEADER_NOT_PROVIDED`). Web rebuilds them from the real request (max lengths 64/1024/2048/1024/512/512/512), discards inbound ones. `Psu-Geo-Location` is allowed by the client but never sent by Web. Background sync sends none. | `EnableBankingClient.cs:36-90`; `BankingUserContextHandler.cs`; `BankingApplication.cs` `BuildPsuContext` |
| Proxy headers | PSU IP comes from `Connection.RemoteIpAddress`; Web trusts `X-Forwarded-For/Proto` with `ForwardLimit=1` and `ReverseProxy:KnownProxies/KnownNetworks`. If these are wrong the PSU IP sent to banks is the proxy's. | `Web/Program.cs:80-95,356` |

### 3.2 Application setup (bring-your-own, one per user)

| Topic | Behaviour | Source |
|---|---|---|
| Why per user | A restricted-production Enable Banking application may only read accounts linked to its owner. New connections never fall back to global credentials. | `EnableBankingClientResolver.cs:54-57` |
| Manual path | User pastes app id + PEM (key length 100-32768 chars). `GET /application` must return `kid == app id`, environment `SANDBOX` or `PRODUCTION`, service `AIS` in `services`, and `redirect_urls` containing **our exact `EnableBanking:RedirectUrl`**; `active` flag stored. Production profile that is not `active` blocks new connects. | `EnableBankingProfileService.cs:56-131`; `EnableBankingClientResolver.cs:47-50` |
| Automatic path | Control Panel email sign-in (email link), then register application: generates **RSA 4096** key server-side, `POST /api/applications` at `https://enablebanking.com` (`ControlPanelBaseUrl`) with name/description/privacy/terms URLs. State held in memory for **20 min** (lost on restart; swept after 30 min). Private key persisted only after `GET /application` verifies. | `EnableBankingControlPanelRegistrationService.cs:104-114,480` |
| Bank status feed | Optional: Control Panel refresh token stored encrypted; ID token cached `max(30, min(expires-90, 3300))` s; `GET /api/get_today_stats` refreshed every `BankingProviderStatus:IntervalMinutes` (default 360, clamp 15-1440). Failure keeps last good rows. | `EnableBankingControlPanelStatusService.cs:283-304,377`; `BankingProviderStatusWorker.cs:16,59` |
| ASPSP catalogue | Held locally, refreshed every `BankingInstitutionCatalog:IntervalMinutes` (default 1440, clamp 60-10080) for countries already used plus those with connections; first-ever request fills a cold catalogue synchronously. | `BankingInstitutionCatalogWorker.cs:16,57`; `BankingApplication.cs:262-317` |
| Redirect URL | `EnableBanking:RedirectUrl` is derived: `<public origin>/connect/enable-banking/callback`; read-only in admin; must match the application registration character for character. Learned from the public address at first registration. | `Shared/PublicUrl.cs:40`; `Web/Modules/Admin/InstancePublicUrlConfiguration.cs:58` |

### 3.3 Authorisation flow (`POST /api/banking/connect`, callback)

| Step | Behaviour | Source |
|---|---|---|
| Inputs | institution name (max 200 chars), country (2 letters, default `DE`), `validDays`, auth method, credentials, PSU type (`personal` default, `business`), language (2 letters), optional requested accounts, reconnect id, profile id | `BS:23-35,143-265` |
| Validation | Institution looked up by name (case-insensitive) in a fresh `/aspsps`; PSU type must be in the ASPSP's `psu_types`; auth method must exist and not be `hidden_method`; credentials: max **20** fields, name <=128, value <=4096, must be in the method's credential schema, `template` regex checked with **250 ms** timeout (PCRE vs .NET mismatch is tolerated), required fields enforced with autosubmit | `BS:190-202,1613-1721` |
| Consent lifetime | `valid_until = now + min(validDays (default 365, clamp 1-365), ASPSP maximum_consent_validity capped at 365 d)`; **90 days** if the ASPSP states none | `BS:204-214` |
| Access requested | `balances=true`, `transactions=true`, `valid_until`, optional `accounts[]` | `EnableBankingClient.cs:291-295` |
| State | 32 random bytes hex, single use, TTL `AuthorizationStateTtlMinutes` (default 15, clamp 1-60) | `BS:216-218` |
| PSU id | `sha256("<appId>\|<userId>")` hex; stable, no personal data | `BS:1751-1757` |
| Persisted | `Provider=enable-banking`, status `PENDING_AUTHORIZATION`, `AuthorizationId`, ASPSP `required_psu_headers` (json), PSU type, auth method. On **reconnect** the old status/session/validUntil are kept so an abandoned flow does not downgrade a working connection. | `BS:238-262` |
| Callback | Error: consume state; new connection becomes `CANCELLED` (`access_denied` or contains "cancel") else `INVALID`; staged reconnect left untouched. Redirect `/?bankError=<code>[&bankErrorDescription=..]` (control chars stripped, 64/180 chars). Success: `POST /sessions {code}` requires `session_id` and a parsable `access.valid_until` (else the session is closed best-effort and marked `INVALID`/`AUTHORIZATION_FAILED`, only if the connection had no session before). Old session closed best-effort (404/410 = ok). Initial sync runs inside the gate with callback PSU headers and cadence bypass; its failure never undoes the authorisation. Redirect `/?bankConnected=<institution>`. | `BS:267-408`; `BankingApplication.cs:710-752` |
| Account selection | Ownership/space checked by Backend `AuthorizeAsync` before any provider call | `BS:153-160` |

### 3.4 Sync behaviour

| Topic | Behaviour | Source |
|---|---|---|
| Scheduler | Worker loop every `Sync:IntervalMinutes` (default 15, **clamp 5-60**). The interval is only a wake-up; per-connection cadence is persisted. | `BankSyncWorker.cs:42`; `BS:12-21` |
| Per-connection floor | `max(360, Sync:MinimumBackgroundSyncIntervalMinutes)` minutes since `LastAttemptAt`, and `NextSyncAllowedAt` in the past. Persisted in Backend, so restarts do not bypass it. A new attempt sets `NextSyncAllowedAt = now + floor` immediately. | `BS:739-747,785-789` |
| Skip classification | One bucket per connection: `tan_required`, `selection_pending` (FinTS), `expired` (`ValidUntil` passed), `authorization_required` (status not AUTHORIZED or no session), `rate_limited`/`not_due` (by `NextSyncAllowedAt` and `LastError`). | `BS:42-56,727-748` |
| Order per sync | `GET /sessions/{id}`; status other than `AUTHORIZED` is stored verbatim with mapped code (`EXPIRED`->`SESSION_EXPIRED`, `REVOKED`->`SESSION_REVOKED`, `CLOSED`->`SESSION_CLOSED`, `CANCELLED`->`AUTHORIZATION_CANCELLED`, `INVALID`->`AUTHORIZATION_FAILED`); terminal statuses clear `NextSyncAllowedAt`. Then per account details (only when needed), balances, paged transactions. | `BS:794-809,1795-1803` |
| Account discovery | Accounts from session `accounts_data` (objects) plus `accounts` (objects or bare uid strings), de-duplicated by uid. Required: `uid` and `identification_hash`. Bare uid gets placeholder hash `uid:<uid>` and must be resolved via `/details`; unresolved is **skipped** with `ACCOUNT_RESOLUTION_FAILED`. `/details` is fetched on first import or when the stored sync state is not found by any alias hash (to match a renamed primary hash via `identification_hashes`); 404 on details is tolerated. | `BS:1217-1306,997-1035` |
| Account types | No type filter: every account the session lists is synced (current/savings/card/wallet). Stored fields: `product`, `cash_account_type`, `usage`, `psu_status`, `credit_limit.{amount,currency}`, IBAN last 4 and (encrypted) IBAN, `details` as display name. Display name rejects machine-generated `WORD_WORD` names (falls back to product, then institution); holder name is not used as display name. Business accounts only if PSU type `business` was chosen. | `BS:1247-1275,1517-1532`; `IngestionService.cs:205-306` |
| Currency | Account currency is what the provider states. **`XXX` (ISO "no currency", PayPal wallets) is rejected** and replaced by the first real currency among the arriving balances; last resort `EUR` with a warning log. Balance/transaction without any currency is dropped as unreadable. | `BS:1044-1056,1394-1398` |
| Initial vs incremental | Initial = no stored latest booking date: `strategy=longest`, no `date_from`/`date_to` (so the ASPSP's full history). Incremental: `strategy=default`, `date_from = latest stored booking date - OverlapDays` (default 7, clamp >= 0), `date_to = today`; a `date_from` in the future is pulled back to `today - overlap`. | `BS:1037,1059-1064`; `EnableBankingClient.cs:250-262` |
| `WRONG_TRANSACTIONS_PERIOD` | On page 0 of an incremental run with `date_from` older than **90 days**: narrow once to `today - 90 d` and retry once; never loops. | `BS:1091-1110` |
| Pagination | Follow `continuation_key` sequentially (through empty pages) up to `Sync:MaxPagesPerAccount` (default **250**, not in admin catalogue). Hitting the fuse sets `HISTORY_PAGE_LIMIT_REACHED`, does not advance `LastSyncedAt`, and suppresses pending clean-up. | `BS:1066-1076,1154-1159,1179` |
| Persist batches | `Sync:PersistBatchSize` (default 250, **floor 25** in code, admin allows 10-5000) transactions per ingest call; balances sent with the first chunk only. | `BS:1126,1135` |
| Per-account failure | A single account failing with `TransientProvider`, `InvalidRequest`, `TransactionsPeriod` or `Unknown` is logged and the loop continues (outcome `ACCOUNT_SYNC_FAILED`); consent, rate limit, app-auth, PSU-context errors abort the connection. | `BS:820-837,1879-1884` |
| Partial results | Error code from outcome: `ACCOUNT_RESOLUTION_FAILED`, `HISTORY_PAGE_LIMIT_REACHED`, `BALANCE_UNREADABLE`, `ACCOUNT_SYNC_FAILED`. Any of them keeps the previous `LastSyncedAt` and increments `ConsecutiveFailures`. | `BS:840-857` |
| Pending transactions | Fetched with the default status set (provider default; `PDNG` rows included). Key rule below. After a complete read of the window, `PendingReconciliation` (all seen pending keys + window start) goes to Backend, which removes untouched pending rows no longer reported (inside the window only). | `BS:1122-1124,1161-1173`; `Backend/.../IngestionService.cs:393-430` |
| Manual sync | UI sends `force=true`: bypasses the 360 min cadence but **never** a persisted rate-limit window (`LastError=ASPSP_RATE_LIMIT_EXCEEDED`); sends the user's PSU headers; checks `TAN_REQUIRED` before reauthorisation (a reconnect would discard the TAN). Results: `Started, PartialHistory, Error, Cooldown, AlreadyRunning, ReauthorizationRequired, TanRequired, NotFound`. | `BS:475-553` |
| Rate limit | `ASPSP_RATE_LIMIT_EXCEEDED` (or HTTP 429): cooldown = `max(Retry-After, now + max(360, Sync:RateLimitCooldownMinutes))`. Other failures: `now + max(360, MinimumBackgroundSyncIntervalMinutes)`, or `Retry-After` if later. | `BS:956-974,977-985` |
| Terminal failures | Consent codes -> status `EXPIRED/REVOKED/CLOSED`; auth codes -> `INVALID`; cooldown cleared, reauthorisation required. Bare 401/403 is `ENABLE_BANKING_AUTH_FAILED` (application auth), **not** a consent expiry. | `BS:929-954`; `EnableBankingErrorClassifier.cs` |
| Transaction details | `GET /accounts/{uid}/transactions/{transaction_id}` on demand with the user's PSU headers; returns a safe view (no full account numbers). Not available for FinTS or imported accounts. Failures do not poison connection health except consent/auth/rate-limit. | `BS:626-700` |
| Disconnect | Remote `DELETE /sessions/{id}` first (404/410 = ok; refusal on an already-terminal session is tolerated), then local delete or close-retaining-data. No browser route can delete a connection without this path. | `BS:562-624` |
| Sync history | Every attempt writes a history row (start, end, result `success/partial/error`, error code, trigger `automatic/authorization/manual`, connector `enable-banking/fints`); write failures are swallowed. | `BS:896-922`; `FullWorthBackendClient.cs:BankSyncHistoryWrite` |

### 3.5 Parsing and identity quirks (Enable Banking)

| Quirk | Handling | Source |
|---|---|---|
| Amount missing/unreadable | Never 0: row dropped (transaction) or counted as unreadable balance (connection ends `BALANCE_UNREADABLE`) | `BS:1444-1446,1419-1426` |
| Sign | `credit_debit_indicator` DBIT -> negative, CRDT -> positive (absolute value forced) | `BS:1446-1449` |
| Counterparty | Debit: creditor name (debtor as fallback); credit: debtor name (creditor fallback) | `BS:1489-1494` |
| Description | `remittance_information` lines joined with ` \| `, else `note`, else bank transaction code description; then `TransactionPurpose.Normalize` (drops EREF/MREF/KREF/CRED/DEBT/ABWA/ABWE/PURP/COAM/ENDTOEND*/MANDATE*/CREDITOR*/DEBTOR*/TRANSACTION*/TXID/REFERENCE/REF pieces, strips REMITTANCE/SVWZ/VERWENDUNGSZWECK/PURPOSE labels, prefers `SVWZ+`, up to 2 pieces joined by ` · `, **max 180 chars** with ellipsis, regex timeouts 100 ms). Raw JSON stays stored. Same rule is duplicated in JS (`wwwroot/pages/transactions/page.js` `transactionListPurpose`). | `BS:1496-1508`; `Banking/Services/TransactionPurpose.cs` |
| Dates | `booking_date` -> else `transaction_date` -> else `value_date`. Parser accepts ISO date with optional time (only if the separator is at index 10), `yyyyMMdd`, `dd.MM.yyyy`, `dd/MM/yyyy`; invariant culture, null otherwise. | `BS:1451-1455,1840-1857` |
| Numbers | JSON number, or string parsed with invariant `NumberStyles.Number` | `BS:1864-1872` |
| Identity key | `entry_reference` present: `ExternalKey = "er:<entry_reference>"` (stable across retrievals). Absent: `"fp:" + sha256(accountHash\|status\|booking\|value\|amount\|currency\|counterparty\|description)` (status-scoped, so pending never fuses with booked). `transaction_id` is only a details pointer and **never** an identity. Unique `(AccountId, ExternalKey)`. | `BS:1466-1470,1587-1600` |
| Legacy key adoption | Older rows keyed by `transaction_id` are adopted only when the incoming key is exactly `er:<entry_reference>` and exactly one stored row carries that entry reference | `Backend/.../IngestionService.cs:582-632` |
| Booked-but-still-pending | Banks keep reporting a booked card payment as pending. `PendingSupersession` pairs a pending row with its booking when **all** hold: same amount to the cent and currency; booking date between pending date -1 and +10 days; booked row not first seen before the pending row; same first word (>=3 chars) of the normalised counterparty. One booking supersedes at most one pending row. The pending key is remembered in `SupersededPendingTransactions` (pruned after **90 days**) so the next fetch does not recreate it. Only "untouched" pending rows (no note, manual category, refund/transfer link, purchase link). | `Backend/Modules/Ingestion/PendingSupersession.cs:51-53`; `IngestionService.cs:371-500` |
| Account de-duplication across providers | Same IBAN via two connections (e.g. FinTS and Enable Banking) creates two accounts; the newly created duplicate starts excluded from net worth. Connection-less duplicates (imports) step back instead. Never re-applied to existing accounts. PayPal/Wise/Revolut have no IBAN: only the owner's explicit link merges them. | `IngestionService.cs:226-290` |
| Owner flags | `IsActive` and `IncludeInNetWorth` are set at account creation only; syncs never override the owner. | `IngestionService.cs:294-304` |
| Balance semantics | Balances stored per (account, currency, type) with capture time; see risk 6 for type naming. | `BS:1400-1436` |

### 3.6 Error classification (Enable Banking)

| Provider signal | Code stored | Category | Source |
|---|---|---|---|
| HTTP 429 or `ASPSP_RATE_LIMIT_EXCEEDED` | `ASPSP_RATE_LIMIT_EXCEEDED` | RateLimit | `EnableBankingErrorClassifier.cs:32` |
| `PSU_HEADER_NOT_PROVIDED` | same | PsuContext | `:39` |
| `WRONG_TRANSACTIONS_PERIOD` | same | TransactionsPeriod | `:46` |
| code contains `CONSENT, SESSION, ACCESS_EXPIRED, TOKEN_EXPIRED, EXPIRED` | `SESSION_REVOKED` (contains REVOK), `SESSION_CLOSED` (contains CLOSED), else `SESSION_EXPIRED` | ConsentExpired | `:53-65` |
| code contains `AUTHORIZATION_FAILED, AUTHORIZATION_REQUIRED, REAUTHORIZE` | `AUTHORIZATION_FAILED` | AuthRequired | `:67` |
| 401/403 or code contains UNAUTHORIZED/FORBIDDEN | `ENABLE_BANKING_AUTH_FAILED` | ApplicationAuth | `:77` |
| 408/500/502/503/504 | `PROVIDER_UNAVAILABLE` | TransientProvider | `:85` |
| 400/404/422 | sanitised provider code (A-Z0-9_ max 80) or `PROVIDER_REQUEST_REJECTED` | InvalidRequest | `:92` |
| other | `SYNC_FAILED` | Unknown | `:99` |

Browser mapping (`BankingApplication.cs:ProviderApiError`): RateLimit 429 with `retryAt`; consent/auth `409 reauthorization_required`; ApplicationAuth/PsuContext `409`; Transient `503`; rest `502`. Raw provider bodies are never returned.

## 4. FinTS 3.0 PIN/TAN (ING Germany only)

### 4.1 Bank profile and protocol facts

| Item | Value | Source |
|---|---|---|
| Bank | One profile: id `ing-de`, BLZ `50010517`, BIC `INGDDEFFXXX`, endpoint `https://fints.ing.de/fints/` (HTTPS enforced) | `FullWorth.FinTs/KnownBanks.cs` |
| Capabilities | Accounts, Balances, Transactions, Portfolio, Tan, DecoupledTan. Read-only: no payment/order segments exist. | `KnownBanks.cs` |
| Transport | POST base64 body as `text/plain`; response base64 with whitespace stripped; HTTP client timeout **5 min**; errors `transport_https`, `transport_http`, `transport_base64` | `FinTsTransport.cs:15-33`; `BankingApplication.cs:62-65` |
| Product id | `FinTs:ProductId` (max 64, admin menu). Sent in HKVVB. **Empty = every ING connect returns HTTP 503 `fints_not_configured`.** Product version sent: hard-coded `1.0`, language `1`. | `IngFinTsService.cs:763-776`; `FinTsMessages.cs:64-72` |
| Segment versions written | HKIDN v2 (country 280), HKVVB v3, HKSYN v3, HKEND v1, HNHBK v3 (protocol 300), HNVSK v3, HNSHK v4, HNSHA v2, HNVSD v1, HNHBS v1, HKSAL (announced, fallback 7, minimum 5), HKKAZ (fallback 7, minimum 5), HKWPD (fallback **6**, min 5), HKTAN v>=6 only | `FinTsMessages.cs`; `FinTsClient.cs:85,105,126` |
| Security | PIN/TAN envelope; profile version `1` for security function `999` (one-step), `2` otherwise (must match in HNVSK and HNSHK); PIN (and TAN) go into HNSHA; signature header uses `DateTime.Now`. Payloads are never logged (they carry the PIN). | `FinTsMessages.cs:225-273` |
| Account element version boundary | `<7`: classic Kontonummer/Unterkonto/280/BLZ; `>=7`: IBAN+BIC. A depot has no IBAN: version capped at 6. | `FinTsMessages.cs:310-313`; `FinTsClient.cs:278-282` |
| HKTAN | Process 4 sent only when the bank announces HITANS version **>= 6** for the active security function (else omitted: older versions produce `9010`/`9110`). Highest announced HITANS version wins; one `HITANS` block carries all methods. TAN medium at position 11 when set. | `FinTsClient.cs:309-332`; `FinTsMessages.cs:137-158` |
| TAN methods | Security function from response `3920` allowed list, **preferring a decoupled (app approval) method**; `IsDecoupled` read from procedure identifier at HITANS v7+, with polling times. Challenge from HITAN (v>=6 fields 2/4/5). `0030`/`3955` = TAN required, `3955`/`3956` = decoupled pending, `3076` = SCA exempt, `3040` = touchdown (paging). | `FinTsResponse.cs:11-14,183-210` |
| Error codes classified | `9340, 9942` -> `pin_wrong`; `9930, 9931` -> `access_locked`; everything else `bank_error`. Others deliberately not classified until proven. All codes are logged; ING's umbrella `9800` hides the real reason in the codes behind it. | `FinTsResponse.cs:36-100` |
| Known ING rejections | `9210` if an output currency is sent in HKWPD (parameter removed); `9160@..HKWPD` if depot account element is wrong version; `9010` HKTAN unsupported; `9110`/`9050` message layout; `9010 Ungueltiger Signaturaufbau` if HNVSK/HNSHK versions disagree | `FinTsMessages.cs:100-110,282-309`; `docs/BANKING.md` FinTS sections |
| Encoding | Binary fields decoded as **Latin-1**; reserved characters escaped `? + : ' @` | `FinTsResponse.cs:319,522`; `FinTsWire.cs:35` |

### 4.2 Flow (connect, selection, TAN, sync)

| Step | Behaviour | Source |
|---|---|---|
| Connect `POST /api/banking/fints/ing/connect` | Authorise space, require product id, `SynchronizeAsync` (HKIDN+HKVVB+HKSYN, system id `0`) to obtain BPD/UPD versions, system id, accounts (HIUPD), PIN/TAN requirements (HIPINS), TAN methods; then `OpenAsync` with HKTAN. **Fetches no bookings.** Connection saved as `Provider=fints`, institution `ING`, status `AUTHORIZED` or `TAN_REQUIRED`, `LastError=FINTS_SELECTION_PENDING`, auth method `fints-pin-tan`, PSU type `personal`. Bank capabilities (segment versions, TAN methods) stored as raw-response kind `capabilities`. | `IngFinTsService.cs:114-172` |
| Selection `GET .../accounts`, `POST .../import` | Owner chooses accounts to **hide** (list of keys); new accounts created with `IsActive=false` if hidden; then a gated sync runs. Outcome counts accounts/depots/hidden/missing and carries `LastError`. | `IngFinTsService.cs:180-248,203-224` |
| TAN | A parked challenge (session + challenge) is kept in the secret; `GET .../challenge` reads it back; `POST .../tan` submits; `POST .../poll` polls a decoupled method. After a TAN, a connection still waiting for selection stays pending. A sync that meets a TAN parks it: status `TAN_REQUIRED`, `LastError=FINTS_TAN_REQUIRED`, `NextSyncAllowedAt` cleared, health `tan_required`; reconnecting would discard it. | `IngFinTsService.cs:289-360,410-418`; `BankConnectionConsentHealth.cs:23-45` |
| Account hash (identity key) | `sha256("ING\|" + upper IBAN without spaces)` or, without IBAN, `"ING\|<accountNumber>\|<subAccount>"`. Same hash is the `IdentificationHash`, the discovered-account key and the depot key. `ProviderAccountId = "fints:" + hash`. | `IngFinTsService.cs:781-784,568,637` |
| Cash accounts | Balance (HKSAL) stored as type `closingBooked`; transactions HKKAZ for `today - clamp(FinTs:HistoryDays, 1, **90**)` to today, **re-read on every sync** (no incremental window), pages via touchdown up to `FinTs:MaxPages` (default 50). Product name containing "Extra" -> account type `savings`, else `checking`. Both booked and pending (unbooked MT940) are read; pending flagged `PDNG`. | `IngFinTsService.cs:520-582` |
| Depots | A depot is a separate account (`securities`) created via the normal ingest path **before** the investment snapshot; no balance is sent (value = valuation of holdings). Holdings via HKWPD with touchdown paging; MT535 parsed (see 4.3); snapshot posted to Backend (`FinTsInvestmentSnapshot`). Raw MT535 response stored encrypted (kind `mt535`). | `IngFinTsService.cs:584-662` |
| Cadence | Same persisted floor `max(360, Sync:Minimum...)`; first background sync only after the floor (connect sets `NextSyncAllowedAt = now + floor`). | `IngFinTsService.cs:148,431-441` |
| Failure handling | `pin_wrong`/`access_locked` -> status `INVALID`, cooldown cleared (terminal). Other bank error -> `FINTS_<CODE>`, `ConsecutiveFailures+1`. Anything else `FINTS_SYNC_FAILED` plus floor cooldown. Missing secret `FINTS_SECRET_MISSING`. | `IngFinTsService.cs:466-500,741-745` |
| Session key | `fints:ing:<space>:<sha256(login)>` stored as `ProviderSessionId` (blind-indexed in Backend). The row is skipped by the Enable Banking sync because `Provider=fints` dispatches to `IngFinTsService`. | `IngFinTsService.cs:778-779`; `BS:762-778` |
| Disconnect | Skips the remote session close (no remote consent for FinTS). Known gap: deleting with data does not remove depot (`InvestmentPortfolios`) rows (test `FinTsDepotDeletionTests` exists). | `BS:575-576` |

### 4.3 MT940 and MT535 reading

| Topic | Behaviour | Source |
|---|---|---|
| MT940 booking line | Regex `:61:` date `yyMMdd`, optional value `MMdd`, mark C/D, optional funds letter, amount with comma, rest; `:86:` description follows. Currency from `:60F/:60M` (default `EUR`). Year of `MMdd` resolved within +-180 days of the booking date. Amount via `TryDecimal` (comma->dot, invariant). | `FinTsResponse.cs:520-545,576-593` |
| Transaction key | `fints:` + `sha256(booking\|value\|amount\|currency\|rest-of-:61:\|description-with-newlines-as-spaces\|pending)`. The key material deliberately keeps the old "newline becomes space" form so stored rows keep their key. **`pending` is part of the key**, so a pending row and its booked successor are two rows (PendingSupersession cleans up). | `FinTsResponse.cs:536-539` |
| `:86:` structured (German DK format) | `Shared/Mt940Information.cs`: `?00` posting text, `?10` ignored, `?20-29` and `?60-63` purpose pieces concatenated **without separator** (27-char pieces), `?30` bank code, `?31` counterparty IBAN/account, `?32/?33` name concatenated, hard wraps at 65 chars are not spaces; SEPA tags `EREF KREF MREF CRED DEBT SVWZ ABWA ABWE IBAN BIC COAM OAMT`; free text without sub-fields is the purpose. Counterparty IBAN is needed by transfer detection to pair two own accounts. | `Shared/Mt940Information.cs` |
| Repair | Old FinTS rows stored with raw `:86:` are repaired from `RawJson` by `Mt940TextRepairService` (batches of 500, selects rows whose text contains `?20`/`?00`). | `Backend/Modules/Transactions/Mt940TextRepair.cs` |
| MT535 (depot) | Reads `FIN` blocks: `:35B:` identifier + name, `:93B:` quantity (`AGGR//UNIT` or `FAMT`), `:90B:` price (`:90A:` percent), `:98A:` price date, `:19A:` market value, `:94B:` exchange, narrative cost price. Missing fields stay empty (no guessed numbers); a holding with neither ISIN nor name is dropped; holdings without a quantity are visible in a field-shape log (identifiers only, never values). If HIWPD has no MT535, a legacy field-guessing fallback runs. Decimal comma mandatory, digits after it optional ("10,"). Holding key = `fints:` + sha256(ISIN or WKN or name). | `FullWorth.FinTs/Mt535Parser.cs`; `FinTsResponse.cs:256-308,548-565`; `IngFinTsService.cs:785-786` |

## 5. Backend ingest side (shared by both providers)

| Topic | Behaviour | Source |
|---|---|---|
| Batch | `FinanceIngestBatch`: connection, accounts, balances, transactions, optional pending reconciliations. Idempotent by `(AccountId, ExternalKey)`. | `Backend/Modules/Ingestion/IngestionService.cs:24-48` |
| Account identity | Primary `IdentificationHash` plus alias hashes; primary can be promoted, previous kept as alias; refuses to steal another account's primary hash; throws on ambiguous multi-match. | `IngestionService.cs:145-206` |
| Encryption | Session id and `AuthorizationId` encrypted with `FieldCipher` (`v1:` ciphertext) plus a blind index for session lookup; Enable Banking private key and Control Panel refresh token encrypted; FinTS raw responses encrypted. A repaired pitfall: callers must receive decrypted values (decrypted fully, loops until plaintext). | `BankConnectionStore.cs:13-26,304-306,440-460` |
| Consent health | `authorized, expiring (<=7 days left), cooldown, error, partial_history, tan_required, selection_pending, expired, revoked, closed, reauthorization_required` computed from status, `ValidUntil`, failures, last error, next allowed time. | `BankConnectionConsentHealth.cs` |
| Auto-sync consequence | Newly created transfers/duplicates: after ingest, `TransferDetectionService` and `FinanzguruAccountReconciliationService.ReconcileAsync` run (links imported history to the new live account). | `IngestionService.cs:75-81` |

## 6. File imports: overview

| Import | Endpoint (all under space-scoped API) | Formats and limits | Writes |
|---|---|---|---|
| Source detection | `POST /api/import/detect` (`ImportDetectionEndpoints.cs`) | Detects by **content** not extension: PDF by `%PDF-` -> statement (Ikano/C24) else broker PDF; ZIP (`PK`) -> Finanzguru workbook (14 fixed headers); MT940/CAMT by content; CSV/XLSX by columns (investment columns `isin, wkn, stueck, stueckzahl, shares, anteile, quantity, assetclass, wertpapier, ticker` -> investments; date+amount -> transactions); else `unknown` (user picks) | nothing |
| Transaction CSV/XLSX | `/api/import-mapping/*` (UI) and `/api/import-jobs/upload` (fixed target) | `.csv`, `.xlsx`, **25 MB**; staging job, preview, duplicate preview, commit, rollback | `ImportJobs`, `ImportCandidates`, `Transactions`, `ImportTransactionLinks` |
| Statement MT940/CAMT/PDF | `/api/import-jobs/upload` | `.sta .mt940 .940 .txt .xml .camt .pdf`, 25 MB (PDF max **12 MB**, max **30 pages**) | same, plus closing balance snapshot |
| Finanzguru workbook | `/api/import/finanzguru/*` (`stage`, `jobs/{id}/commit`, `jobs/{id}/targets`, link-preview, link, confirm-history, legacy direct `POST /api/import/finanzguru`) | `.xlsx`, 25 MB, **100 000 rows**, worksheet <= 64 MB, shared strings <= 32 MB | same, plus categories, splits, balance anchor |
| Depot CSV/XLSX | `/api/investment-import/{upload,summary,commit}` | CSV/XLSX | `InvestmentImport*`, `InvestmentTrades` |
| Broker PDF | `/api/investment-import/pdf/detect`, `/pdf/ocr-detect` | `.pdf`, 25 MB, `%PDF-` magic; capability `investments.manage` | nothing itself; browser turns rows into CSV and uses the depot import |
| Staging retention | `ImportStagingCleanupService` daily (24 h loop) | `ImportStagingRetention:RetentionDays` default **30** | deletes stale candidate rows, keeps jobs; open rollbackable jobs never touched |

## 7. Settings, defaults, clamps (complete list)

Section keys are the configuration keys; "Admin" = editable in the admin menu (stored in `auth.InstanceSettings`).

| Key | Default | Code clamp / floor | Admin range | Meaning | Source |
|---|---|---|---|---|---|
| `EnableBanking:BaseUrl` | `https://api.enablebanking.com` | none | URL | AIS API | `EnableBankingClient.cs:14` |
| `EnableBanking:ControlPanelBaseUrl` | `https://enablebanking.com` | none | URL | Control Panel | `:15` |
| `EnableBanking:ApplicationId` | empty | n/a | not in catalogue | legacy global credential (pre-BYO connections only) | `:20` |
| `EnableBanking:PrivateKeyPath` | `/run/secrets/enable-banking-private-key.pem` | file must exist | not in catalogue | legacy key file; see `docker-compose.enable-banking-legacy.yml` | `:21` |
| `EnableBanking:PrivateKeyBase64` | empty | base64 of PEM | not in catalogue | legacy key as env value | `:24` |
| `EnableBanking:RedirectUrl` | derived `<origin>/connect/enable-banking/callback` | required | read-only | OAuth redirect, must equal the registered one | `Shared/PublicUrl.cs:40` |
| `EnableBanking:DefaultCountry` | `DE` | 2 letters | max 2 chars | default ASPSP country | `:28` |
| `EnableBanking:DefaultPsuType` | `personal` | `personal`/`business` | choice | default PSU type for catalogue/connect | `:29` |
| `EnableBanking:AuthorizationStateTtlMinutes` | 15 | 1-60 | 1-60 | lifetime of the callback state | `BS:217` |
| `EnableBanking:MinimumRequestSpacingMilliseconds` | 1000 | 250-10000 | 250-10000 | spacing between provider calls | `:401` |
| `EnableBanking:TransientRetryCount` | 2 | 0-3 | 0-3 | retries for 408/5xx | `:396` |
| `EnableBanking:ApplicationName` / `ApplicationDescription` / `PrivacyUrl` / `TermsUrl` | `FullWorth` / `Private finance web app` / the privacy and terms addresses of the installation | none | max 120/300/URL/URL | sent when the application is registered automatically | `:16-19` |
| `FinTs:ProductId` | empty | trimmed | max 64 | **required** for FinTS | `IngFinTsService.cs:13` |
| `FinTs:HistoryDays` | 90 | **1-90 (code)** | **1-3650 (admin)** | booking window per FinTS sync; the admin form accepts values the code silently clamps | `IngFinTsService.cs:535`; catalogue |
| `FinTs:MaxPages` | 50 | min 1 | 1-200 | touchdown page fuse (cash and depot) | `IngFinTsService.cs:536,594` |
| `Sync:IntervalMinutes` | 15 | **5-60 (code)** | 5-1440 | worker wake-up only | `BankSyncWorker.cs:42` |
| `Sync:MinimumBackgroundSyncIntervalMinutes` | 360 | **`max(360, value)`** (can only be raised) | 5-10080 | per-connection cadence floor | `BS:744,785` |
| `Sync:RateLimitCooldownMinutes` | 360 | `max(360, value)` | 1-10080 | cooldown after `ASPSP_RATE_LIMIT_EXCEEDED` | `BS:958` |
| `Sync:OverlapDays` | 7 | `max(0, value)` | 0-90 | incremental re-read window | `BS:1060` |
| `Sync:PersistBatchSize` | 250 | `max(25, value)` | 10-5000 | transactions per ingest call | `BS:1126` |
| `Sync:MaxPagesPerAccount` | 250 | `max(1, value)` | not in catalogue | Enable Banking history page fuse | `BS:1068` |
| `BankingProviderStatus:IntervalMinutes` | 360 | 15-1440 | not in catalogue | bank health feed refresh | `BankingProviderStatusWorker.cs:16,59` |
| `BankingInstitutionCatalog:IntervalMinutes` | 1440 | 60-10080 | not in catalogue | ASPSP catalogue refresh | `BankingInstitutionCatalogWorker.cs:16,57` |
| `ImportStagingRetention:RetentionDays` | 30 | `max(0, value)` | not in catalogue | import staging retention | `ImportStagingCleanupService.cs:25` |
| `Backend:BaseUrl` / `Backend:IngestKey` | blank (loopback) / required secret | n/a | n/a | banking -> backend ingest | `Banking/appsettings.json` |
| `Security:ApiKey` / `Services:BankingApiKey` | required secret (auto-created) | n/a | n/a | BFF -> banking key | `BankingApplication.cs:84-85` |
| `ReverseProxy:KnownProxies` / `KnownNetworks` | none | n/a | n/a | needed for correct PSU IP | `Web/Program.cs:84-95` |

Secrets and files: `data_encryption_key` (volume `fullworth-secrets`, never prune), banking/ingest/internal keys, `/run/secrets/enable-banking-private-key.pem` (legacy), per-user encrypted PEM in the database.

### Timeouts, retries, limits (constants)

| Constant | Value | Source |
|---|---|---|
| Enable Banking HttpClient and Control Panel HttpClient timeout | 90 s | `BankingApplication.cs:41,47,54` |
| FinTS HttpClient timeout; Banking->Backend client; Web->Banking proxy; Web->Backend client | 5 min each | `BankingApplication.cs:60,64`; `Web/Program.cs:261,266` |
| Retry delay cap | 30 s; backoff `2^(attempt+1)` s + jitter | `EnableBankingClient.cs:437-439` |
| JWT lifetime | 3600 s | `EnableBankingClient.cs` `CreateJwt` |
| Authorisation state in-memory registration / status connections | 20 min (swept 30 min) | `...RegistrationService.cs:114,480`; `...StatusService.cs:91` |
| Background floor / rate-limit cooldown | 360 min each | `BS:744,958` |
| Manual-sync rules | cadence bypass yes, rate-limit window no | `BS:503-515` |
| Enable Banking narrowing fallback | 90 days | `BS:1096` |
| Consent default when ASPSP states none / max | 90 d / 365 d | `BS:204-210` |
| Superseded-pending retention | 90 d | `IngestionService.cs:489` |
| Pending supersession window | -1 / +10 days, first word >= 3 chars | `PendingSupersession.cs:51-53` |
| Purpose text limit; regex timeouts | 180 chars; 100 ms (purpose), 250 ms (credential templates) | `TransactionPurpose.cs:96`; `BS:1701` |
| Callback value sanitation | 64 / 180 chars | `BankingApplication.cs` `CallbackErrorRedirect` |
| Credential limits | 20 fields, 128 name, 4096 value | `BS:1648-1655` |
| Upload limits | 25 MB (all file imports); PDF statements 12 MB, 30 pages; Finanzguru 100 000 rows | see section 6 |
| `pdftotext` for statements | `-enc UTF-8 -bbox-layout -f 1 -l 30`, timeout 60 s | `Documents/PdfWords.cs:65-67` |
| `pdftotext` for broker PDF | `-layout -nopgbrk -enc UTF-8`, timeout 20 s, max text 4 MiB | `Portfolio/Investments/PdfTextExtractor.cs:24`; endpoint |
| Broker OCR | `pdftoppm -jpeg -r 220` timeout 45 s, up to 12 pages; `tesseract -l deu+eng --psm 6` timeout 35 s per page; max 4 MiB text; page confidence >= 0.65 | `BrokerPdfOcr.cs:20,34`; `InvestmentPdfOcrImportEndpoints.cs:10-12,79,92` |
| LocalTool | no shell, timeout kills the process tree, stderr read and **discarded** (it contains temp paths) | `Documents/LocalTool.cs` |
| Match tolerance (Finanzguru link) | 3 days | `FinanzguruAccountReconciliationService.cs:814` |

## 8. Number, date, encoding rules for imports

| Topic | Rule | Source |
|---|---|---|
| Numbers | `Validation/ImportNumber.cs` only; decides from separators, never culture. Strips `€ $ £ ' _`, all whitespace incl. NBSP/NNBSP. Trailing or leading sign (`1.234,56-` = debit). Both separators: the **last** is decimal. One separator repeated = grouping (`1.234.567`; last segment not 3 digits = decimal part). One separator once: 1-2 or >3 trailing digits = decimal; exactly 3 digits = caller decides `ThreeDigitTail.Grouping` (bookings, statements amounts, Finanzguru: `1.234` = 1234) or `Decimal` (MT940/CAMT, depot prices/quantities: `1.234` = 1.234). Malformed (`1..2`, letters) throws `FormatException` with the original text. | `Backend/Validation/ImportNumber.cs` |
| Dates | `Validation/ImportDate.cs`: ISO date with optional time at index 10, then formats `yyyy-MM-dd, yyyy/MM/dd, dd.MM.yyyy, d.M.yyyy, dd/MM/yyyy, d/M/yyyy, MM/dd/yyyy, dd-MM-yyyy, yyyyMMdd` (invariant; slash dates are day-first and ambiguous, `IsAmbiguousSlashDate` exists but is not surfaced), Excel serial only when the caller allows (20000-100000, epoch 1899-12-30). Never culture, never "today"; unreadable = error. | `Backend/Validation/ImportDate.cs` |
| Finanzguru dates | `Buchungstag`: OADate number first, else `DateTime.TryParse` with `de-DE` then invariant. **This is a culture-based path** that differs from `ImportDate` (e.g. `03.04.2026` is fine under de-DE; ambiguous slash forms resolved by `de-DE` first). | `FinanzguruWorkbookReader.cs:249-271` |
| Investment dates | Excel serial, then `yyyy-MM-dd, dd.MM.yyyy, d.M.yyyy, dd/MM/yyyy, MM/dd/yyyy, yyyy/MM/dd`, then a full ISO timestamp reduced to the calendar date (Trade Republic), then `ImportDate`. | `InvestmentImportFile.cs:55-80` |
| CSV encoding | **UTF-8 only**, BOM stripped. No Windows-1252/Latin-1 fallback (a German bank CSV in cp1252 will garble umlauts). Delimiter = most frequent of `; , tab` in the header line. Records split respecting quotes (`""` is an escaped quote, newlines inside quotes allowed); cells trimmed. Rows keyed by header (case-insensitive), short rows padded with empty. | `ImportTabularFile.cs:69-142` |
| XLSX | Only first sheet `xl/worksheets/sheet1.xml` (Finanzguru: alphabetically first worksheet); shared strings and `inlineStr` multi-run text joined; dates as serial. | `ImportTabularFile.cs:144-193` |
| MT940/CAMT text | UTF-8 strict, fallback Latin-1; content sniff (`<` = CAMT; `:61:`, `:20:` or `:60F:` = MT940). | `BankStatementFile.cs:80-101` |
| Currency in files | 3 upper letters or error; missing currency column -> space base currency (not hard-coded EUR). `XXX` means "no currency": never conflicts with a real one. | `ImportJobEndpoints.cs:254-260`; `ImportCurrency.cs` |
| Column suggestion (aliases) | date: `date, datum, booking date, buchungsdatum, buchungstag`; amount: `amount, betrag, value, umsatz`; currency: `currency, währung, waehrung`; counterparty: `counterparty, empfänger, empfaenger, payee, merchant, gegenpartei`; description: `description, verwendungszweck, text, purpose, memo`; account: `account, konto, account name, referenzkonto`; category: `category, kategorie`; id: `id, booking id, transaction id, buchungs-id`. Normalised (lower-case, only letters/digits). | `ImportTabularFile.cs:52-65` |
| UI presets (browser) | Transactions `outbank`, `finanzfluss`; depots `traderepublic`, `parqet`, `finanzfluss` (alias lists in `wwwroot/pages/settings/import/page.js:46-80`). These are header-name lists, not separate parsers. | same |

## 9. Import semantics per source

### 9.1 Generic transactions (CSV/XLSX)

| Topic | Behaviour | Source |
|---|---|---|
| Amount | `ImportNumber.Parse(..., Grouping)`; date `ImportDate.Parse(allowExcelSerial: true)` | `ImportJobEndpoints.cs:263-265` |
| Row fingerprint | `sha256("yyyy-MM-dd\|amount\|currency\|party\|desc\|external")`; mapped-import external key = `mapped-import:external:<sha256(id)>` if an id column exists, else `mapped-import:fingerprint:<fingerprint>` | `ImportMappingEndpoints.cs:358-361` |
| Duplicate classes | `in_file` (same key or same semantic key twice), `external_key` (key exists on account), `existing` (same account+date+amount+currency+normalised counterparty), else new; a *probable* match (same day, amount, currency, different name; booking **or value** day of the existing row) stays new but is not preselected. | `ImportMappingEndpoints.cs:295-336`; `ExistingBookings.cs` |
| Booking shape | Status `BOOK`; the file's single date is booking **and** value date; `FirstSeenAt` now | `ImportCommitWrites.cs:38-62` |
| Account | Existing account or `newAccountName(s)`; new account is created **inside** the commit transaction and is a full account (visible, in net worth). | `docs/IMPORT.md` |
| Rollback | Via `ImportTransactionLinks`; merge of duplicates (`TransactionMergeService`) moves 14+ dependent tables so user work survives. | `TransactionMergeService.cs:48-62` |

### 9.2 Bank statements (MT940, CAMT, PDF)

| Format | Reading rules | Source |
|---|---|---|
| MT940 | `:25:` account, `:60F/M:` opening currency, `:62F/M:` closing balance (`D` = negative), `:61:` lines (`R` reversal flips sign), `:86:` attached to the preceding `:61:` via `Mt940Information`. External key = bank reference after `//`, else customer reference, `NONREF` ignored. Entry date year resolved within 6 months of value date. Currency only from statement balances (none = error). | `BankStatementFile.cs:115-280` |
| CAMT.052/053 | Matched by local element names, any version. IBAN or `Othr/Id` as account; `Amt` with `Ccy` attribute else account currency; `CdtDbtInd=DBIT` negative; booking/value date (`Dt` or `DtTm`, first 10 chars); remittance from all `Ustrd` joined by space else `AddtlNtryInf`; counterparty is the creditor for debits else debtor; key = `NtryRef`, `AcctSvcrRef`, `Refs/AcctSvcrRef`, `Refs/EndToEndId`. **Only closing balance `CLBD` anchors an account** (not CLAV/OPBD/PRCD). | `BankStatementFile.cs:283-407` |
| PDF (Ikano card, C24 Smartkonto) | Words read with `pdftotext -bbox-layout` (positions), not `-layout`. **A PDF is recomputed, not believed:** Ikano: opening + sum of rows must equal closing exactly, plus an independent check credit limit - available amount; C24: start + credits + debits = end and rows sum per sign. If it does not reconcile no row is preselected (`not_reconciled`), the closing balance is dropped (balance only kept when at least one check holds). Ikano transfers between card and instalment sections are shown but not preselected (`internal_transfer`). Recognition strings: `Ikano Bank` + `Abrechnung vom`; `C24 Bank` + `Kontoauszug`. Unknown banks: "FullWorth cannot read this PDF statement yet". | `BankStatementPdf.cs:22-364` |
| Closing balance anchoring | Applied only if currency equals account currency and no existing balance (provider **or** manual) has an as-of date >= the statement date; reasons `currency_mismatch`, `newer_provider_balance`, `newer_manual_balance`. Stored as `closingBooked`, source Import. | `StatementBalanceAnchor.cs` |

### 9.3 Finanzguru XLSX export

| Topic | Behaviour | Source |
|---|---|---|
| Required headers (exact, by name not position) | `Buchungstag, Betrag, Waehrung, Buchungs-ID, Referenzkonto, Name Referenzkonto, Beguenstigter/Auftraggeber, Verwendungszweck, E-Ref, Analyse-Hauptkategorie, Analyse-Unterkategorie, Analyse-Umbuchung, Referenz-Original-ID, Split-Typ` (14). Optional: `IBAN Beguenstigter/Auftraggeber`, `Kontostand`. Duplicate headers rejected. | `FinanzguruWorkbookReader.cs:41-57,143` |
| Row rules | `Buchungs-ID` mandatory; partially filled rows are errors (blank trailing rows ignored); currency 3 upper letters; `Split-Typ` in `Original, Teilbuchung, Restbetrag` (else error); a split child needs `Referenz-Original-ID`; `Analyse-Umbuchung = ja` -> transfer. Row numbers in errors. | `:98-153` |
| Splits | A split's children must add up to the original amount and stay in the same account; parent rows are booked, children become allocations (categories). | `FinanzguruImportService.cs:664-688` |
| Source account key | Normalised `Referenzkonto` (spaces removed, upper) else `NAME:<UPPER NAME>:<currency>`; both empty = error. Import account hash `sha256("finanzguru\|<key>")`, provider `finanzguru-import`, account id `finanzguru:<hash[..24]>`. | `FinanzguruImportService.cs:693-712,645` |
| External key | `finanzguru:<Buchungs-ID>` (trimmed). | `:720` |
| Dedup (re-import) | (1) known external key on the target account -> already imported. (2) Only for a **live-account match** (a real bank account): semantic signature (booking date, amount, upper currency, normalised counterparty or normalised description) against bank rows in the file's date range that are booked (`!= PDNG`) and not themselves Finanzguru (`finanzguru:` prefix); matched pairs are not duplicated, instead the bank row is **enriched** with category, split, transfer flag - only if nobody has decided anything on it (`EnrichExisting`, `ImportTransactionEnrichment.MayEnrich`). | `FinanzguruImportService.cs:185-250,403-410,446-482` |
| Account matching to live accounts | Order: confirmed link (`ImportLinkedAccountId`, currency conflict ignoring `XXX`) > chosen target in preview > remembered target (`ImportSourceAccountStore`) > unique IBAN last-4 among the user's own non-import accounts with compatible currency > else create/keep an import account. | `FinanzguruImportService.cs:496-575` |
| Categories | `Analyse-Hauptkategorie` / `Unterkategorie` resolved to categories, created only if the importer is space owner; category source `finanzguru`. | `FinanzguruImportService.cs:744-830`; `CategoryPredictorAsync` |
| Balance (the recomputed anchor) | Column `Kontostand` = balance **after** each booking. Per source account: take parent rows dated `<= today`, newest first (ties by file row order); the newest balance must equal the second-newest balance + newest amount, otherwise **no balance at all** (a wrong balance is worse than none). One row only = accepted without check. Applied through the same anchoring rule as statements; stored `closingBooked`, source Import, note `Finanzguru`; activates an import account and marks its rows `UseForBalanceHistory`. | `FinanzguruBalance.cs:25-48`; `FinanzguruImportService.cs:358-395` |
| History trust (`UseForBalanceHistory`) | Finanzguru rows start `false`; only become part of the balance back-calculation after the account is linked to a live account or the owner confirms (`ConfirmAttachedHistory`), so imported history never double-counts against bank rows. Consumers: `AccountBalanceHistoryStore.cs:97`, `NetWorthSnapshotService.cs:126`. | `FinanzguruImportService.cs:269`; `FinanzguruAccountReconciliationService.cs:402,461,623,698` |
| Linking an import account to a bank account (merge pass) | Three passes, each only on what the previous left: `exact` (same day, amount, currency, name), `near` (same name, <= **3 days**), `probable` (same amount, <= 3 days, different name). Closest bank row wins per pass; the bank row keeps identity and key, content (category, split, note, transfer) goes by rule (manual user edits always win; otherwise import fills a bank row that is not manual). Rows both sides have splits on stay as separate rows. Preview lists each pair. Typed current balance (< 1e12) becomes a manual balance snapshot. | `FinanzguruAccountReconciliationService.cs:740-815,630-700` |
| Staging | Reading, preview and commit are separate: encrypted rows live on the job until commit, the file is not uploaded twice. | `FinanzguruStagingService.cs` |

### 9.4 Depot imports

| Topic | Behaviour | Source |
|---|---|---|
| CSV/XLSX | Columns guessed (German/English aliases: trade date, type, settlement, security, isin, wkn, ticker, quantity, price, gross, amount, currency, fees, taxes, withholding tax, asset class, id). Numbers read with `ThreeDigitTail.Decimal`. Trade ordering within a day: buy, split, sell. | `InvestmentImportFile.cs:30-52`; `InvestmentImportCandidates.cs:160-166` |
| Dedup | Key `investment-import:external:<sha256(id)>` or `investment-import:fingerprint:<fp>`; classes `in_file`, `external_key`, `existing` against `InvestmentTrades` of the portfolio. | `InvestmentImportCandidates.cs:154-157`; `InvestmentImportStore.cs:579-598` |
| Broker PDF parser | Brokers recognised by name: Trade Republic, Scalable Capital, ING (also "ING-DiBa"), DKB, comdirect, flatex, else `unknown`. Types buy/sell/dividend/interest from the first 5 000 characters; date labels `Ausführungstag/Handelstag/Schlusstag/Geschäftstag/Datum`; ISIN by pattern; confidence 0.55 + 0.08 known broker + 0.12 identifier + 0.08 quantity + 0.06 price + 0.05 labelled currency, max 0.95; missing type/date/amount = no trade; several confirmations in one PDF = warning, only safe rows offered. Result key `broker-pdf:<sha256(file)>`. | `BrokerPdfTradeParser.cs`; `InvestmentPdfImportEndpoints.cs:94-96` |
| FinTS depot | See 4.2/4.3; separate path through `FinTsInvestmentSnapshot*`. | `Backend/Modules/Ingestion/FinTsInvestmentSnapshot*.cs` |

## 10. Known quirks (each with file:line)

| # | Quirk | Where |
|---|---|---|
| 1 | Enable Banking `transaction_id` is unstable; `entry_reference` is the identity; legacy rows adopted only on unique entry reference | `BS:1466-1470`; `IngestionService.cs:582-632` |
| 2 | Pending rows without `entry_reference` get a status-scoped fingerprint; never merged with booked by similarity | `IngestionService.cs:633-640` |
| 3 | Bank keeps reporting booked card payments as pending; supersession table prevents recreation (90 days) | `PendingSupersession.cs`; `IngestionService.cs:434-492` |
| 4 | `XXX` currency (PayPal wallets) replaced from balances; blocked Finanzguru linking before (#112) | `BS:1382-1398`; `ImportCurrency.cs` |
| 5 | Sparse sessions: uid-only accounts need `/details` to get a hash; unresolved account is skipped and the connection ends in error | `BS:997-1017` |
| 6 | One failing account (PayPal-style multi-wallet) must not freeze the others | `BS:820-837` |
| 7 | `WRONG_TRANSACTIONS_PERIOD` after initial sync: narrow once to 90 days | `BS:1091-1110` |
| 8 | Partial PSU header set -> `PSU_HEADER_NOT_PROVIDED`; send all required or none | `EnableBankingClient.cs:82-92` |
| 9 | Bare 401 is not necessarily an expired session; classified as app-auth | `EnableBankingErrorClassifier.cs:74-83` |
| 10 | Reconnect staging: abandoning the bank flow must not downgrade a working connection | `BS:246-250,275-279` |
| 11 | TAN parked in the connection; reconnecting discards it, so TAN state is checked before reauth state everywhere | `BS:497,729`; `BankConnectionConsentHealth.cs` |
| 12 | FinTS HKTAN sent only if the bank announces HITANS >= 6; one HITANS block carries all methods | `FinTsClient.cs:309-332` |
| 13 | FinTS depot has no IBAN: classic account group, version cap 6; no output currency in HKWPD (ING `9210`) | `FinTsMessages.cs:100-120,310-313` |
| 14 | ING sends `9800` as umbrella; classification looks at all codes | `FinTsResponse.cs:36-60` |
| 15 | FinTS key keeps legacy newline-to-space material so old rows are not re-imported as new | `FinTsResponse.cs:534-539` |
| 16 | FinTS `:86:` pieces concatenate without separators; hard 65-char wrap is not a space (a name split as "Musterma nn") | `Shared/Mt940Information.cs`; `Mt940TextRepair.cs` |
| 17 | FinTS bank data is re-read for 90 days every sync (idempotent by key), cash and depots in one dialog; TAN may arrive mid-sync | `IngFinTsService.cs:535-543`; `RequireDataOrInteractive` |
| 18 | A depot dropped silently once ("skip without IBAN"); now keyed by account number | `IngFinTsService.cs:~470-480` |
| 19 | Same IBAN through FinTS and Enable Banking = two accounts; duplicate excluded from net worth at creation | `IngestionService.cs:226-290` |
| 20 | `IsActive`/`IncludeInNetWorth` belong to the owner after creation | `IngestionService.cs:294-304` |
| 21 | Account display name: machine-like `A_B` names rejected; provider name refresh only if the user did not rename it | `BS:1517-1532`; `IngestionService.cs:208-222` |
| 22 | CSV culture bug: German `culture + AllowThousands` read `1234.56` as 123456 (fixed by `ImportNumber`); same for dates (`03.04.2026`) | `ImportNumber.cs:5-14`; `ImportDate.cs:5-25` |
| 23 | Finanzguru export is newest-first; balance anchor sorts by date desc then file row | `FinanzguruBalance.cs:25-35` |
| 24 | A PDF statement is rejected unless it reconciles to the cent | `BankStatementPdf.cs` |
| 25 | MT940 `D` closing balance = overdrawn (negative); `NONREF` is not an identity | `BankStatementFile.cs:153-158,222-230` |
| 26 | Broker CSV `datetime` columns hold full timestamps; reduce to date | `InvestmentImportFile.cs:66-72` |
| 27 | Local tools never echo stderr (contains temp paths); `pdftotext` missing = 503 | `LocalTool.cs`; `docs/IMPORT.md` |
| 28 | Banking has no DB; DTOs mirrored by hand between Banking and Backend; no compiler catches a drift | `FullWorthBackendClient.cs:~90-110` |
| 29 | Admin form and code clamps disagree (FinTs HistoryDays 1-3650 vs 1-90; Sync interval max 1440 vs 60; min background 5 vs 360; PersistBatchSize 10 vs 25) | section 7 |
| 30 | Dead or unused: `transaction_status` filter (no caller), `Psu-Geo-Location` (never sent), `BankingInstanceSettings` entity (pre-cutover FinTS product id, kept for migration history) | `EnableBankingClient.cs:331`; `BankingInstanceSettings.cs` |

## 11. Tests that pin behaviour (candidates for test data)

**There are no fixture files.** `find` over `tests/` finds no `.sta/.mt940/.xml/.xlsx/.csv/.pdf` data files; everything is built in C# (inline strings, in-memory ZIP/XLSX builders, hand-built PDF line lists). Statement PDFs are explicitly invented ("Namen, Betraege, Kartennummer erfunden"). IBANs in tests are public sample IBANs (checked by pattern: values such as the well-known DE89 3704 0044 0532 0130 00 example, bank-sample `DE02...` and `DE00...` numbers); no real names, accounts or amounts were found in the files read. A final grep for real data before copying is still advised (see note at end).

### 11.1 FullWorth.FinTs.Tests (docs say 5 tests; actually 17 test files, about 85 tests)

| File | Pins |
|---|---|
| `FinTsWireTests.cs` | wire escaping round trip, binary, no phantom elements; sized FINTS 3.0 envelope; read-only ING profile |
| `FinTsResponseTests.cs` | HNVSD unwrap and balance parse; MT940 booking parse; error diagnostics |
| `FinTsBankCodeTests.cs` | all bank codes kept; telling code decides class; `9340/9942` pin, `9930/9931` locked; unknown not invented |
| `HitansFixture.cs`, `HitansParsingTests.cs` | HITANS layout (21 fields #6, 26 fields #7), highest version wins, decoupled flag and polling, medium required rule |
| `HkTanVersionTests.cs` | HKTAN only from announced v6; name at position 2, medium at 11; 7 elements without medium |
| `AccountGroupVersionTests.cs`, `AccountParsingTests.cs` | account element per version; depot without IBAN; account kind from HIUPD |
| `SignatureHeaderTests.cs` | one-step vs two-step profile versions in HNVSK/HNSHK; shape covers envelope and signature |
| `SegmentReferenceTests.cs` | rejected segment named by number and type |
| `Mt940InformationTests.cs` | `:86:` purpose without separators, newline is not a space, SEPA tags, fallback text, counterparty IBAN, key stays old |
| `Mt535ParserTests.cs`, `Mt535MissingQuantityTests.cs`, `Mt535RoundAmountTests.cs`, `Mt535CostPriceTests.cs`, `Mt535WithoutSubsafeTests.cs`, `Mt535NarrativeShapeTests.cs`, `HoldingsShapeTests.cs` | MT535 fields per holding, multi-line names, missing quantity visible, "10," round numbers, cost price per unit, with/without SUBSAFE, shape log carries no values |
| `CapturingTransport.cs` | fake transport capturing sent messages |

### 11.2 FullWorth.Banking.Tests (all synthetic, WebApplicationFactory + fake handlers)

| File | Pins |
|---|---|
| `BankSyncFlowTests.cs` | rate-limit cooldown >= 360 min; `Retry-After` later than local cooldown wins; delta counted from the sync clock; simultaneous sync skipped; background sends no PSU headers; continuation through empty page; incremental = latest booking - overlap; `WRONG_TRANSACTIONS_PERIOD` narrows once; initial = longest, no dates; page limit = partial, no timestamp advance |
| `BankSyncSafetyTests.cs` | defaults above floor; unsafe config cannot go below 360; persisted cooldown survives new service/gate |
| `ManualSyncTests.cs`, `SyncSkipReasonTests.cs` | force vs cooldown, expired consent beats force, gate, provider rate limit wins over force; every connection in exactly one bucket |
| `EnableBankingAisContractTests.cs` | documented endpoints, auth body optional fields, account restrictions, all status filters, invalid inputs rejected before a call, JWT claims and `kid`, complete vs incomplete PSU set |
| `EnableBankingClientSafetyTests.cs` | 429 not retried; only listed statuses retried; retries capped; calls serialised; minimum spacing |
| `EnableBankingErrorClassifierTests.cs` | code mapping table in 3.6 |
| `EnableBankingSessionShapeTests.cs` | sparse `accounts_data`, uid-only accounts, hash resolution, skipped accounts surface as error, holder name not used as display name, malformed entries skipped, connect completion survives failing initial sync |
| `AccountLevelFailureTests.cs`, `AccountCurrencyTests.cs`, `UnreadableAmountTests.cs` | one account failing; `XXX`/missing currency; unreadable amount never 0 |
| `EnableBankingCallbackTests.cs`, `BankConnectTenancyTests.cs`, `BankDisconnectTests.cs`, `TransactionDetailsTests.cs`, `BankingApiKeyGateTests.cs`, `BankingNotConfiguredTests.cs` | callback outcomes, tenancy and ownership, disconnect order, details pointer, API key gate, not-configured behaviour |
| `EnableBankingProfileServiceTests.cs`, `EnableBankingClientResolverTests.cs`, `EnableBankingControlPanel*Tests.cs`, `EnableBankingRegistrationLostTests.cs` | BYO profile verification, resolver rules, Control Panel registration and status incl. fallback, lost in-memory registration |
| `FinTs*Tests.cs` (`FinTsTanFlowTests`, `FinTsProductIdTests`, `FinTsImportOutcomeTests`, `FinTsOptionsReloadTests`, `FinTsSyncGateGuardTests`) | TAN flow, product id required, import outcome counts, options reload, FinTS sync goes through the gate |
| `TransactionPurposeTests.cs` | purpose normalisation (technical pieces dropped, labels stripped, 180 chars) |
| `Configuration/PublicUrlTests.cs`, `LearnedRedirectUrlTests.cs` | derived redirect URL |

### 11.3 FullWorth.Backend.Tests (import and ingestion, with `FULLWORTH_TEST_POSTGRES`)

| Path | Pins |
|---|---|
| `Import/ImportNumberTests.cs`, `ImportNumberIsTheOnlyParserTests.cs`, `ThousandsInImportedAmountsTests.cs`, `ImportDateTests.cs` | number and date rules; guard that no other parser exists |
| `Import/BankStatementFileTests.cs` | MT940 and CAMT (inline strings) |
| `Import/BankStatementPdfTests.cs`, `PdfStatementImportTests.cs` | Ikano and C24 line lists, reconciliation, review notes; `Documents/PdfWordsTests.cs`, `LocalToolTests.cs` |
| `Import/FinanzguruWorkbook.cs` | **reusable builder** of a Finanzguru workbook (headers, `Row(...)` helper) used by 8+ test files |
| `Import/FinanzguruImportTests.cs`, `FinanzguruStagingTests.cs`, `FinanzguruEnrichExistingTests.cs`, `FinanzguruBalanceTests.cs`, `FinanzguruReconciliationTests.cs`, `FinanzguruLinkChoiceTests.cs`, `FinanzguruTargetChoiceTests.cs`, `FinanzguruLivePreferenceTests.cs`, `FinanzguruRollbackTests.cs`, `FinanzguruImportProvenanceTests.cs` | import, stage, enrich, balance anchor, link/merge passes, remembered target, rollback |
| `Import/ImportSourceDetectionTests.cs`, `ImportEngineAgreementTests.cs`, `StatementImportIntegrationTests.cs`, `TransactionMergeTests.cs`, `ImportStagingCleanupServiceTests.cs`, `RememberedSourceAccountTests.cs`, `NonEuroAccountImportIntegrationTests.cs`, `PayPalCurrencyLinkTests.cs`, `ImportAccountDoubleCountTests.cs`, `PromoteImportAccountsMigrationTests.cs` | detection, both engines write the same, statements end to end, merge, retention, non-EUR and `XXX`, double counting |
| `Ingestion/IngestionBaselineTests.cs`, `BalanceIngestionTests.cs`, `PendingReconciliationTests.cs`, `PendingResolutionTests.cs`, `PendingSupersessionMatcherTests.cs`, `IngestionOwnershipTests.cs` | ingest identity, balances, pending clean-up and supersession matcher (pure, no DB) |
| `BankConnections/*` (consent health, encryption, tenancy, delete, history detail, FinTS raw responses, depot deletion, institution store, provider status store, profile) | consent states, encryption round trip, deletion, catalogue storage |
| `Transactions/Mt940TextRepairTests.cs` | repair of raw FinTS rows |

Pure unit tests (no database) among these: `ImportNumber*`, `ImportDate*`, `PendingSupersessionMatcherTests`, `BankStatementFileTests`, `BankStatementPdfTests` (parser part), `FinanzguruBalanceTests`, `ConsentHealth`. Banking and FinTs projects need no database.

## 12. Doc drift to watch (docs vs code)

| Claim in docs | Code reality |
|---|---|
| `BANKING.md`: "no separate sync-history table", attempts only as audit event | `RecordSyncHistoryAsync` writes history rows with trigger and connector (`BS:896-922`, tests `BankSyncHistoryDetailTests`) |
| `BANKING.md`: `Services/Scheduling/BankSyncScheduleService.cs` exists but unwired | No such folder or test folder exists any more |
| `BANKING.md` failure modes 1-2 (FinTS TAN reported as generic error) | `ManualSyncStatus.TanRequired` and skip reason `tan_required` exist (`BS:71,497`) |
| `BANKING.md`: connect "fetches no booking"; FinTS history "last 90 days" | correct; note the admin range 1-3650 is not honoured |
| `IMPORT.md` "No transaction importer writes a BalanceSnapshot except the statement import" | Finanzguru import also anchors a balance (`FinanzguruImportService.cs:358-395`) |
| `BANKING.md` unit counts ("five FinTS tests") | about 85 tests in `FullWorth.FinTs.Tests` |

## 13. Suggested switch-day checklist (from this inventory)

1. Export `auth.InstanceSettings` (all `EnableBanking:*`, `FinTs:*`, `Sync:*` values) and compare to the new defaults; port the code clamps (`max(360, ...)`, 90-day FinTS cap, 5-60 wake-up).
2. List `EnableBankingProfiles` per user: environment, `Active`, redirect URLs. The new redirect URL must be registered in the Enable Banking application before any connection works.
3. List `BankConnections`: provider, status, `ValidUntil`, `LastSyncedAt`, `NextSyncAllowedAt`, `LastError`. Plan re-consent (Enable Banking) and re-connect (FinTS: PIN is re-entered, product id must be set first).
4. Verify distinct `BalanceSnapshots.BalanceType` values and the balance preference rule (risk 6).
5. Carry over `SupersededPendingTransactions` or accept a one-time reappearance of pending rows; carry over entry-reference keys (`er:*`, `fp:*`, `fints:*`, `finanzguru:*`, `mapped-import:*`, `investment-import:*`) unchanged, otherwise the first sync duplicates history.
6. FinTS: keep the exact key construction (including the legacy newline-to-space material) if old rows are migrated.
7. Check that `pdftotext`, `pdftoppm`, `tesseract` (deu) exist in the new image, or drop PDF import deliberately.
8. Confirm `ReverseProxy:KnownProxies/KnownNetworks` so PSU IP headers are real.
9. Decide the CSV encoding policy (today UTF-8 only) and the Finanzguru date parser (culture-based today).

Note on test data: before copying any test as data, grep it for real names; the files read here contain only invented counterparties ("Moebelhaus Beispiel", "Onlineshop") and public sample IBANs, but not every test file was read in full (about 60 files in `tests/FullWorth.Backend.Tests/Import` and `Ingestion` were only listed and skimmed by name).
