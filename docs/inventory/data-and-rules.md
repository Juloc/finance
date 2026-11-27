# FullWorth FINANCE part: DATA and RULES inventory

Source: `src/FullWorth.Backend` (all paths below relative to `src/FullWorth.Backend/` unless prefixed), `src/FullWorth.Banking`, `CLAUDE.md` "Money rules", `docs/IMPROVEMENT_PLAN.md`, `docs/PRODUCT_DECISIONS.md`, `Validation/ImportNumber.cs`.
No personal data. Amounts are `numeric(20,8)` (money), `numeric(24,10)` (quantity/price). All dates `DateOnly` (date) except audit/created stamps (`timestamptz`).
Vocabulary: "Space" = `FullWorthSpace` = household/tenant. Almost every finance table carries `FullWorthSpaceId` (51 entity types; 0 EF global query filters, filtering is by hand: IMPROVEMENT_PLAN P2 "Tenant isolation", NEEDS DECISION).
Persistence style: two worlds. (a) EF entities (about 64 tables, snapshot `Migrations/FullWorthDbContextModelSnapshot.cs`); (b) tables created by raw-SQL migrations and read by raw SQL in stores (about 85 tables, e.g. `Migrations/20260830150000_FullFeatureParity.cs`). The domain vocabulary is still "Finance*" (FinanceAccount, FinanceTransaction, FinanceCategory, FinanceTag).

---

## 1. Entities

Legend: S = stored, D = derived (computed at read or by DB). Enum values listed are the ones the code accepts.

### 1.1 Space, people, sharing (module FullWorthSpaces, Users, Security)

| Entity (table) | Purpose | Key fields | Relations | Owner module |
|---|---|---|---|---|
| FullWorthSpace (`FullWorthSpaces`) | Household/tenant root | `BaseCurrency` (default EUR; the reporting currency for everything), `DefaultCategoryLanguage` (de/en), `DefaultCategoriesSeededAt` (seed-once marker, #117) | 1:n to nearly everything | FullWorthSpaces/FullWorthSpace.cs:3 |
| FullWorthSpaceMember (`FullWorthSpaceMembers`) | User in Space | `Role` = `owner` or `member` | Space, User | FullWorthSpaces/FullWorthSpace.cs:24 |
| FullWorthSpaceInvite (`FullWorthSpaceInvites`) | Invitation | `TokenHash`, `Status` (pending/...), `ExpiresAt` | Space | FullWorthSpaces/FullWorthSpaceInvite.cs |
| FinanceMemberRoleTemplates | Per-member permission template | `Template` CHECK in (`owner`,`editor`,`viewer`) | Space, User | Migrations/20260830154000_PermissionsAndErgonomics.cs |
| FinanceCapabilityGrants | Per-member single-capability override | `Capability`, `IsAllowed` (override beats template) | Space, User | Migrations/20260830150000_FullFeatureParity.cs |
| AccountOwner (`AccountOwners`) | Account-level access (PK AccountId+UserId) | `OwnershipType` = `owner` or `viewer` | Account, User | Accounts/AccountOwnership.cs:8 |
| FullWorthUser (`Users`) | Finance-side user mirror (login lives in Web, schema `auth`) | | | Users |
| UserPreference (`UserPreferences`) | per user x space JSON blob, allowlisted keys, max 64 KB | `Key`, `ValueJson` | | Preferences/PreferenceStore.cs:12 |

Capabilities (Security/SpaceCapabilities.cs:6): `transactions.read, transactions.categorize, transactions.write, budgets.manage, contracts.manage, purchases.manage, investments.manage, banking.manage, sharing.manage, export.read, audit.read`. Template viewer = only `transactions.read`; editor = all except `banking.manage`, `sharing.manage`, `audit.read`; owner = all. Order of evaluation: unknown capability -> no; not a member -> no; Space owner -> yes; explicit grant; else template (SpaceCapabilities.cs:46-73).
Visibility of an account: only via `AccountOwners` row (`RawSql.VisibleAccountIdsAsync` Data/RawSql.cs:86); writable = ownershipType owner (Data/RawSql.cs:93). Space owner does NOT see all accounts automatically.

### 1.2 Accounts and balances (module Accounts)

| Entity | Purpose | Key fields | Relations | Notes |
|---|---|---|---|---|
| FinanceAccount (`Accounts`) | One account/wallet/depot-account | `Provider` (`enable-banking`, `fints`, `manual`, `finanzguru-import`), `IdentificationHash` (+ `IdentificationHashesJson` aliases), `ProviderAccountId`, `Currency` (declared, may be `XXX` for multi-currency wallets), `AccountType` (ISO cash_account_type string from bank, free text), `Product`, `Usage`, `PsuStatus`, `CreditLimitAmount/Currency`, `IbanLast4`, `IbanLookup` (keyed token, never the IBAN), `IsActive`, `IncludeInNetWorth`, `DuplicateOfAccountId`, `IncludeInNetWorthBeforeLink`, `ImportLinkedAccountId`, `DisplayName` (user) vs `ProviderDisplayName` (bank), `SortOrder`, `GroupId` | BankConnection (null = manual/import), Space, AccountGroup, AccountOwners | Accounts/AccountModels.cs:7-85. No account "kind" enum: manual = `Provider=manual` + `BankConnectionId null` |
| AccountGroup (`AccountGroups`) | user group of accounts, one default per Space (undeletable) | `Name`, `SortOrder`, `IsDefault` | Space | AccountModels.cs:75-98 |
| AccountAppearances / AccountGroupAppearances | icon and colours | `Icon, IconColor, BackgroundColor` | Account/Group | moved out of prefs blobs (#177), Migrations/20260924100000 |
| AccountTransactionSeenStates | per user x account "last seen" | `LastSeenAt` | | same |
| BalanceSnapshot (`BalanceSnapshots`) | Append-only balance history | `Amount`, `Currency` (own, may differ from account), `BalanceType` (provider values `interimAvailable`, `closingAvailable`, `closingBooked`, `interimBooked`, `expected`; app values `manual`), `Source` (`provider`, `manual`, `import`), `Note` (<=200), `ReferenceDate` (as-of date valid FOR), `CapturedAt` | Account | AccountModels.cs:100-130. Current balance is D (selection rule, see 2.2) |
| BankConnection (`BankConnections`) | consent/session to a bank | `Provider`, `Status` (`PENDING_AUTHORIZATION`, `AUTHORIZED`, `TAN_REQUIRED`, `EXPIRED`, `REVOKED`, `CLOSED`, `INVALID`), `ValidUntil`, `LastAttemptAt`, `NextSyncAllowedAt`, `ConsecutiveFailures`, `LastError`; secrets encrypted | Space, EnableBankingProfile | BankConnections/BankConnectionModels.cs |
| EnableBankingProfiles, BankingInstanceSettings (FinTsProductId), BankingProviderStatuses(+Refreshes), BankingInstitutions(+Refreshes), FinTsRawResponses | provider/instance plumbing, institution catalog cache, raw FinTS debugging payloads (encrypted) | | | BankConnections/*, Migrations/2026091*, 2026092* |

### 1.3 Transactions (module Transactions; ingestion in Ingestion; Banking project)

| Entity | Purpose | Key fields | Relations | Notes |
|---|---|---|---|---|
| FinanceTransaction (`Transactions`) | booking | `ExternalKey` (unique per account), `ProviderTransactionId`, `Status` (`BOOK` default, `PDNG`; code also tolerates other provider codes), `BookingDate?`, `ValueDate?`, `Amount` (signed ledger: negative = outflow), `Currency` (original), `Counterparty`, `NormalizedCounterparty`, `Description`, `MerchantCategoryCode`, `EntryReference`, `CounterpartyAccountLookup` (keyed token), `UserNote`, `IsIgnored`, `IsTransfer`, `UseForBalanceHistory`, `TransferGroupId`, `TransferPurpose`, `RefundOfTransactionId`, `RefundCategoryId`, `CategorizationSource` (`none`, `rule`, `learned`, `cloud` legacy, `instance`, `catalog`, `manual`, `finanzguru`, other external), `RawJson` (encrypted), `FirstSeenAt`, `UpdatedAt` | Account, Category | Transactions/TransactionModels.cs:7-56. **D (DB generated, read-only):** `TimelineSortKey` (pay date 8 + UpdatedAt 20 + Id 32, #161), `SearchVector` (tsvector GIN over counterparty, description, note). Unique `(AccountId, ExternalKey)` |
| TransactionAllocation (`TransactionAllocations`) | split lines; all lines NET to parent amount | `Amount` (ledger sign; positive line = coupon/discount), `CategoryId`, `Note`, `PurchaseItemId` (link to Belege), `CreatedByImportJobId` | Transaction | TransactionModels.cs:58-76 |
| TransactionTags (n:m) | booking <-> collection | composite key, `ON CONFLICT DO NOTHING` | Transaction, FinanceTag | Migrations/20260830134000_CategoryIntelligence.cs:72 |
| TransactionReviewStates | "reviewed" flag per booking | `IsReviewed` | Transaction | same migration:47 |
| TransferRule (`TransferRules`) | learned "this counterparty on this account/direction is a transfer" | `AccountId`, `NormalizedCounterparty`, `Direction` (`income`/`expense`), `TargetAccountId?` (null = external account not tracked) | Account | Transactions/TransferRules.cs:25-50 |
| SupersededPendingTransaction | tombstone: this pending key must not be re-created | `AccountId`, `ExternalKey`, `SupersededAt` (pruned by age) | | Ingestion/PendingSupersession.cs:11 |
| RefundSuggestionDismissals | dismissed refund<->expense pairs | PK (refund tx, original tx) | 2x Transaction | Migrations/20260830150000_FullFeatureParity.cs |
| ContractTransactionLinks | booking <-> contract | `Amount`, `LinkSource`, `Confidence`, unique (contract, tx) | Contract, Transaction | same |

### 1.4 Categories, rules, merchants, collections

| Entity | Purpose | Key fields | Notes |
|---|---|---|---|
| FinanceCategory (`Categories`) | hierarchical categories (unbounded depth) | `Key` (stable dotted key e.g. `housing.rent`, NEVER changes, rules target the key), `Name` (editable), `ParentId`, `Icon`, `IsSystem`, `IsArchived`, `SortOrder` | Categories/CategoryModels.cs:5. 88 default keys in 22 roots (income housing food transport vehicle shopping health insurance subscriptions leisure travel education family pets cash fees taxes donations savings debt transfers other), names de/en in Data/DefaultCategoryNames.cs. Seeded once per Space (FullWorthSpace.DefaultCategoriesSeededAt) |
| CategoryAppearances | icon/colour | | |
| CategorizationRule (`CategorizationRules`) | personal rule | `Priority`(100), `IsEnabled`, `Target` (`transaction`, also purchase item), `MatchField` (`combined`,`counterparty`,`description`,`normalized_counterparty`,`mcc`), `MatchMode` (`contains`,`equals`,`starts_with`,`ends_with`), `Pattern`, `Direction` (`any`,`income`,`expense`), `MinAmount/MaxAmount` (on abs), `MerchantCategoryCode`, `CategoryId`, `MarkAsTransfer`, `StopProcessing`(true) | Categories/CategoryModels.cs:19 |
| GermanyCategorizationCatalog | built-in merchant/text -> category-key catalog (code, not DB) | brand aliases matched as normalized token phrases against counterparty; most specific first | Categories/GermanyCategorizationCatalog.cs:21. Doc: docs/CATEGORIZATION_CATALOG.md |
| Merchant / MerchantAlias | merchant registry | `Name`, `NormalizedName` (unique per Space); alias `NormalizedAlias` (unique per Space) | Merchants/MerchantModels.cs |
| LearnedMerchantMapping, InstanceMerchantMapping (IntelligenceDbContext) | user-confirmed and instance-wide counterparty->category-key mappings | `Direction` (`income`/`expense`/`any`), `Confidence`, `AliasKey` | in the separate `IntelligenceDbContext` (27 DbSets: AI credentials, runs, suggestions, feedback, jobs, digests, financial signals, brand assets) |
| FinanceTag = Collection (`FinanceTags`) | "Sammlung" (trip, project) | `Name`, `NormalizedName` (unique per Space), `Color`, `Icon`, `Description`, `StartDate/EndDate` (hint only, CHECK end>=start), `Status` CHECK (`active`,`completed`,`archived`) | **Class lives in the Purchases module** (Purchases/PurchaseArticleModels.cs:219) and is shared with receipts via `PurchaseTagLinks`: one system for both, by design (#124). Store: Collections/CollectionStore.cs |

### 1.5 Contracts, income, budgets, loans

| Entity | Key fields | Notes |
|---|---|---|
| RecurringContract (`Contracts`) | `Kind` (default `contract`, free text lowercase), `ProviderName`, `CategoryId`, `AccountId` (payment account), `MergedIntoContractId`, `Amount` (positive magnitude), `Currency`, `BillingCycle` (`daily`,`weekly`,`monthly`,`quarterly`,`yearly`; unknown = monthly), `Interval`, `StartDate/EndDate/NextDueDate`, `AutoDetected`, `IsActive`, `CountsAsFixedCost` (default true; false = excluded from cashflow/forecast but stays listed), `Notes` | Contracts/ContractModels.cs:4-42 |
| ContractCancellationDetails | `MinimumTermEnd`, notice/renewal period value+unit, `AutoRenews`, `CancellationDeadline`, `CancellationStatus`(`none`...), `CancellationSentAt/ConfirmedAt`, `CustomerNumber`, `ProviderContact` | 1:1 | 
| ContractBundles / ContractBundleMembers | one provider, several contracts (one payment) | |
| PriceChangeSuggestion | `OldAmount,NewAmount,PercentChange,DetectedOn,EvidenceTransactionId`, `Status` (`pending`,`confirmed`,`ignored`) | Contracts/PriceChanges/PriceChangeModels.cs:6-26 |
| DismissedContractCandidate | detection candidates the user rejected | |
| IncomeSchedules | expected income: `Cycle`, `Interval`, `ExpectedAmount?`, `AnchorDate`, `NextExpectedDate`, `ValueMode` (`manual`/auto), `AutoDetected`, `AccountId`, `NormalizedCounterparty` | feeds salary-cycle budgets, cashflow, wealth forward preview |
| IncomeCandidateDismissals | PK (space, account, counterparty, currency, cycle) | |
| CashflowPlanSettings | per Space: `HorizonMode` (`next_income`), `SafetyReserveAmount/Currency`, `IncludePendingIncome`(false), `IncludePendingExpenses`(false), `VariableForecastMode` (`pace_blend`) | |
| Budget (`Budgets`) | `Name`, `CategoryId?`, `Amount`, `Currency`, `Period` (`weekly`,`monthly`/`month`,`quarterly`,`yearly`/`annual`,`custom`; "salary cycle" via IncomeSchedule), `CarryOver`, `CarryOverOverspend`, `CarryOverStart` (`as-far-back-as-possible`/NULL, `this-period`, `from-date`), `CarryOverFrom`, `IsActive`, `StartDate/EndDate` | Budgets/BudgetModels.cs:5-31 |
| BudgetCategories (with `IncludeDescendants`), BudgetAccounts, BudgetTags, BudgetMerchants (normalized merchant), BudgetAdvancedSettings (`IncomeScheduleId`, `AlertNearPercent`=80, `AlertCriticalPercent`=100, `ScopeVersion`, `GroupId`), BudgetGroups | scope of a budget; budget = union of scopes | Migrations/20260830150000_FullFeatureParity.cs:29-67 |
| Loan (`Loans`) | `OriginalPrincipal`, `CurrentBalance`, `PaymentAmount`, `NominalInterestRate` (percent p.a.), `StartDate/EndDate`, `FixedTermMonths`, `Fees`, `PaymentFrequency` (`monthly` default; parsed by AmortizationCalculator), `Currency`, `CategoryId`, `AccountId`, `IsActive` | Loans/LoanModels.cs. Amortization schedule is D (Loans/Amortization/AmortizationCalculator.cs:26-60) |

### 1.6 Wealth: manual assets, liabilities, snapshots, investments

| Entity | Key fields | Notes |
|---|---|---|
| Asset (`Assets`) | `Kind` (`real_estate`,`vehicle`,`precious_metal`,`collectible`,`receivable`,`business_interest`,`insurance_pension`,`other`; Portfolio/Assets/Valuations/AssetValuationStore.cs:61), `CurrentValue`, `Currency`, `ValuedAt` (ONLY a stated date, else NULL), `ValueRecordedAt` (trigger `fullworth_prepare_asset`, when WE learned it), `AnnualGrowthRate`, `IncludeInNetWorth` | Portfolio/PortfolioModels.cs:5-33 |
| AssetValuations | history: `Amount>=0`, `Currency` ^[A-Z]{3}$, `ValuedAt`, `ValuedAtIsStated`, `Method` (`manual`,`purchase_price`,`internal_estimate`,`external_provider`,`appraisal`,`import`,`legacy`...), `Low/HighEstimate`, `Confidence` 0..1, `IsCurrent`, `IsAccepted` (CHECK current implies accepted) | Migrations/20260901203000_AssetValuationHistory.cs:411 |
| Asset detail tables (1:1 with Asset) | RealEstateAssetDetails, RealEstateAcquisitionCosts, PropertyUnits, RentalLeases, AssetCashflowEntries (link to Transactions), PropertyImprovements(+Cashflows), PropertyEnergyCertificates, AssetDocuments, AssetRecurringContractLinks (Asset<->Contract), VehicleAssetDetails, PreciousMetalAssetDetails, CollectibleAssetDetails, ReceivableAssetDetails + ReceivablePayments (link to Transactions), BusinessInterestAssetDetails, InsurancePensionAssetDetails, HousingCostEntries (2026-11) | Migrations/20260901220000..20260902113000, 20261111140000 |
| AssetDebtLinks | Asset <-> Loan or Liability (exactly one, CHECK), `RelationType` (`mortgage`,`vehicle_finance`,`secured_loan`,`other`), `AllocationPercent` (0,100] | Migrations/20260901220000_RealEstateCore.cs:568 |
| Liability (`Liabilities`) | `Kind` (default `loan`), `CurrentBalance`, `Currency`, `InterestRate`, `RegularPayment`, `PaymentCycle`, `NextDueDate`, `EndDate`, `IncludeInNetWorth` | manual liabilities, distinct from Loan |
| NetWorthSnapshot (`NetWorthSnapshots`) | legacy cols `Accounts, Assets, Liabilities, NetWorth, Currency` (native-currency semantics) + component cols `ManualAssets, Investments, Loans, OtherLiabilities, RealEstateEquity..., ComponentCurrency, IsComplete, MissingCurrenciesJson`; unique (Space,User,Date) where components not null | Portfolio/PortfolioModels.cs:54, Migrations/20260901210000_WealthSnapshotComponents.cs. NULL components = legacy day, NOT zero |
| InvestmentPortfolios | `Name`, `Currency`, `AccountId?` (linked settlement/depot account), `BenchmarkSecurityId`, `IsArchived`, `ProviderName` (`fints:{connectionId}:{depotKey}` for bank depots) | |
| Securities | `Name`, `Isin`, `Wkn`, `Ticker`, `AssetType`, `Currency`, `Exchange` | per Space |
| InvestmentTrades | the LEDGER. `TradeType` in (`buy`,`sell`,`cancellation`,`dividend`,`interest`,`fee`,`tax`,`deposit`,`withdrawal`,`security_transfer_in`,`security_transfer_out`,`split`,`other`), `TradeDate`, `Quantity`, `Price`, `GrossAmount`, `Amount` (unsigned; direction is in the type), `Fees`, `Taxes`, `CostPrice` (bank-reported Einstandskurs; NULL = unknown), `Source` (`fints_snapshot` etc.), `ExternalKey` | A POSITION IS NOT STORED: it is D = running sum of ledger rows. DB trigger `TR_InvestmentTrades_ValidateLedger` rejects oversell and non-positive qty (Migrations/20260830161000_InvestmentLedgerIntegrity.cs:14-75) |
| SecurityPrices | PK (security, date, source), `Price`, `Currency` | price source = configurable provider, default `none` (Portfolio/Investments/MarketDataOptions.cs) |
| Watchlists / WatchlistItems | per user, `TargetPrice` | |
| BenchmarkDefinitions | built-in or Space benchmark | |
| InvestmentImportJobs/Candidates, InvestmentImportTradeLinks, InvestmentImportSecurityLinks | broker CSV/XLSX/PDF staging and rollback provenance | |
| DismissedSecuritiesBookings | giro bookings the owner marked "not a securities purchase" | Reconciliation |
| FxRate (`FxRates`) | `Date`, `Currency`, `Rate` = value of 1 EUR in that currency; EUR itself never stored; cross rates derived via EUR | Fx/FxModels.cs:12. Global (not per Space) |

### 1.7 Import staging and provenance (module Import)

ImportJobs (`AdapterKey`, e.g. `finanzguru_xlsx`, `FileSha256`, counters, `Status`), ImportCandidates (staging rows, `RowFingerprint`, `DuplicateStatus`, `ValidationStatus`, encrypted raw), ImportTransactionLinks (job -> created tx, unique per tx), ImportTransactionEnrichments (what the import SET on an existing booking: category, transfer flag), ImportJobCreatedAccounts, ImportSourceAccountLinks ((Space, SourceKey) -> Account memory), TransactionAllocations.CreatedByImportJobId. All power "roll back this import" (see 2.7).

### 1.8 Other finance-adjacent stores

| Entity | Purpose |
|---|---|
| SavedAnalyses (`OwnerUserId`, `ConfigJson`, `SchemaVersion`) | saved analytics views |
| SpendingReviews, CoachConversations, CoachMessages | AI/deterministic spending review and coach chat (Coach module) |
| NotificationDedups (user, Space, `Type`, `DedupKey`) | once-per-occurrence marker for threshold notifications |
| PushDevices, PushInstanceKeys | Web Push subscriptions and VAPID key |
| AuditEvents | permanent audit log (retention permanent by default) |
| InstallationEncryptionMarkers | guards that the data-encryption key matches the DB |

---

## 2. Special cases and quirks handled (with file:line)

### 2.1 Currency
| Case | Handling | Where |
|---|---|---|
| Original vs base currency | Booking keeps `Amount`+`Currency` (original); conversion is derived at read time with the rate of THAT booking day; a converted value never overwrites the original | CLAUDE.md money rules; Reconciliation/FinancialReconciliationService.cs:104 (`fx.ToBaseOn(amount, currency, date)`) |
| Missing FX rate | the aggregate is flagged `IncompleteFx`/`IsComplete=false` and the missing currencies are named; never 1:1, never 0; a day with an unconvertible row reports unknown (null), not a partial sum | FinancialReconciliationService.cs:105-110, Accounts/AccountBalanceHistoryStore.cs:27-33, Portfolio/Wealth (P1-12) |
| FX table shape | rates stored as EUR->X; cross-rate via EUR reports the OLDER fixing date; lookback 14 days, "stale" badge after 4 days; an amount already in base currency never needs a rate | Fx/FxSnapshot.cs:21,28,69-75 |
| FX fetch | Frankfurter (ECB) API, refresh every 12 h, re-check last 60 days, one-time deep backfill 400 days when table does not reach back | Fx/FxRateFetch.cs:12-30,112 |
| Space base currency | all dashboards default to the Space `BaseCurrency`, not EUR; explicit request wins | P1-10; AnalyticsService.ResolveCurrencyAsync |
| Account currency vs balance currency | a balance carries its OWN currency; net worth buckets by the balance row's currency, not the account's | P0-2; Accounts/CurrentBalances.cs |
| Multi-currency wallet (multi-currency wallets) | one balance row per (account, currency); newest capture wins per (account, currency); headline = declared currency, else largest holding | Accounts/CurrentBalances.cs (P1-6) |
| `XXX` = "no currency" | a wallet reporting `XXX` contradicts nobody; only two REAL differing codes conflict | Import/ImportCurrency.cs:1-25 |
| Currency defaulting | provider omits account currency -> take currency the balance arrived in; EUR only as last resort and logged; import file without currency column -> Space base currency; present-but-unreadable currency cell -> row error | Banking/Services/BankSyncService.cs:1043-1056; P2 items |
| Foreign-currency booking on a EUR account | legitimate (card abroad); not an error | P2 "import stamps EUR" note |
| Manual balance currency | must equal account currency | Accounts/AccountStore.cs:384-387 |
| Asset valuation in another currency | refused (relabelling is not a conversion); asset currency is not in the UPDATE | P2 "asset valuation overwrites" |
| Contract currency unknown | does not vote in a merge; survivor adopts the one known code | Contracts/ContractMergeCurrency.cs (O-6) |

### 2.2 Balances
| Case | Handling | Where |
|---|---|---|
| Which balance is "current" | ONE table: preference order `interimAvailable > closingAvailable > closingBooked > interimBooked > expected`; unknown types rank last; ties on identical `CapturedAt` (a sync stamps all types identically) broken by this order so the pick never flips | Accounts/CurrentBalances.cs:65-88 |
| Meaning label | derived from type: available / booked / expected / recorded; manual/import get none | CurrentBalances.cs:104 |
| Pending authorisations | history back-cast anchors on the BOOKED balance of the same (account, currency), today keeps the preferred figure | Portfolio/NetWorthSnapshotService.cs:103-117; Accounts/AccountBalanceHistoryStore.cs:25-33 |
| Back-cast of history | latest balance is the anchor, walk back through bookings with `UseForBalanceHistory=true` in the SAME currency only | NetWorthSnapshotService.cs:119-130,237-242 |
| `UseForBalanceHistory` | provider/user bookings true; raw imports false until the account gets a balance anchor, then flipped | Transactions/TransactionModels.cs:29-31; Accounts/AccountStore.cs:431-446 |
| Measured snapshot vs back-cast | a snapshot written on/before its day is a measurement and is KEPT; back-cast only fills days without one and re-anchors on measured days; today stays live | NetWorthSnapshotService.cs:151,276,324-331 |
| Unreadable provider balance | skipped + counted, account reports `BALANCE_UNREADABLE` -> connection error state; never 0 | P1-8 |
| Balance provenance | `Source` provider/manual/import, `ReferenceDate` = owner as-of date, future date refused | Accounts/AccountStore.cs:389-397; AccountModels.cs:100-130 |
| Statement closing balance | applies only if not older than the newest provider/manual balance (compared on AS-OF dates, equal loses) and currency matches; reason codes returned | Import/StatementBalanceAnchor.cs |
| Finanzguru balance column | balance after newest booking up to today is used ONLY if it recomputes (previous + amount); else no anchor | Import/FinanzguruBalance.cs:5-17 |
| Account with no balance | not "incomplete", simply has no value yet (contributes 0 but subtotal is not flagged) | P2 "subtotals" |
| Credit limit | stored (`CreditLimitAmount/Currency`) for display; balances of credit accounts are plain signed provider values (no inversion in code); PDF statement import warns `credit_limit_mismatch` | Accounts/AccountModels.cs:41; Import/BankStatementPdf.cs:38,145 |

### 2.3 Pending vs booked
| Case | Handling | Where |
|---|---|---|
| Status | `BOOK` / `PDNG`. Pending shown in lists, excluded from budgets, category analytics, forecast spend, balance history (unless `includePending`) | Budgets/BudgetScopeStore.cs:194; Analytics/AnalyticsService.cs:88; Reconciliation:90 |
| Same payment arrives booked under a new key | pending key is `fp:<fingerprint incl. status>`; booked arrives as a second row. Resolved two ways: (1) complete sync sends `PendingReconciliation` (keys still reported + window start) -> stale pending rows in window deleted, audited `transaction.pending_resolved`, rows with user input (note, manual category, refund/transfer link, linked purchase) are kept; truncated run (page limit) sends nothing | Ingestion/IngestionService.cs:47,405-420; Banking BankSyncService.cs:1070-1076 |
| Bank keeps reporting the pending after booking | `PendingSupersession.Pair`: same amount to the cent + currency, booking 0 to 10 days after pending date (never before), same first word of normalized counterparty (>=3 chars), booking not first seen before the pending; one booking replaces max one pending; ties by oldest, nearest, Id. Replaced key is tombstoned in `SupersededPendingTransactions` | Ingestion/PendingSupersession.cs:36-38,46-60; IngestionService.cs:440-491,605 |
| External key shape | `er:{entry_reference}` when bank gives one, else `fp:{hash(account, status, booking, value, amount, currency, counterparty, description)}`; `manual:{guid}` manual; `finanzguru:{bookingId}` | Banking BankSyncService.cs:1469-1470; TransactionStore.cs:792; FinanzguruImportService.cs:720 |
| Key upgrade | existing `fp:` row is re-keyed to `er:` when entry reference appears later | IngestionService.cs:609-628 |
| List order | by pay date (`BookingDate ?? ValueDate ?? FirstSeen`) via generated `TimelineSortKey`; pending sit at their pay date with a marker, not on top (changed 2026-11-06 from "pending first") | Migrations/20261106100000_TimelineSortByPayDate.cs:9-27 |
| Booking date NULL | day = `BookingDate ?? ValueDate`; UI shows value date, never invents a timestamp | P2/O-1 |
| New-booking push | only rows created by this fetch, account already had history, not announced as pending, <1 week old, not ignored, not own-account transfer, only to account owners, amount shown only if `notifications.display.showAmounts` | Notifications/NewBookingNotificationService.cs:8-19 |

### 2.4 Transfers, refunds, splits, ignore
| Case | Handling | Where |
|---|---|---|
| Transfer between own accounts | explicit relationship `TransferGroupId` (two legs), excluded from income/expense stats, correctable; `TransferPurpose` classifies savings without making it an expense; `IsTransfer` flag also set by rule (`MarkAsTransfer`) or import | Transactions/TransactionModels.cs:28,32-33; docs/PRODUCT_DECISIONS.md:85-92 |
| Auto-detection | opposite amount, same currency, different account, window +-3 days, no existing group, booking date set, not ignored; candidates paired only when mutually unique AND an identifier relationship scores (own-account identifier token or last4); confidence `high` (owned identifier or previously confirmed pair) / `medium` (last4) / `suggested` | Transactions/TransferDetection.cs:36,167-205,120-127 |
| Learned transfer memory | `TransferRule`: counterparty+direction+account -> target account or NULL (external/untracked); a pair is "confirmed" only when rules point at each other | Transactions/TransferRules.cs:1-50; TransferDetection.cs:140-160 |
| Transfer to untracked account | stays a transfer, never consumption | TransferRules.cs:20-24 |
| Same IBAN visible on two accounts | tokens via keyed `IbanLookup` (full IBAN never persisted) | AccountModels.cs:45-46 |
| Refund | positive booking with `RefundOfTransactionId` (+ optional `RefundCategoryId`); reporting modes: `reverse` (default: reduces original expense, inherits category/tags/contract link, proportional across split lines), `exclude`, other = counts as income; refund never widens a filtered report (original must be in the selected accounts) | Reconciliation/FinancialReconciliationService.cs:159-215 |
| Refund suggestion | scoring on amount, merchant, days apart, text, plus hard match "same order"; dismissals stored | Transactions/RefundCandidateScoring.cs:18-25 |
| Split booking | `TransactionAllocations`; analytics read ONLY the lines (never parent + lines); line magnitudes scale contract-linked amount proportionally; positive line allowed | Reconciliation/FinancialReconciliationService.cs:138-152; TransactionModels.cs:58-60 |
| Ignore | `IsIgnored` independent of transfer status; excluded everywhere unless `includeIgnored` | FinancialReconciliationService.cs:88 |
| Spend formula | `Spend = max(0, sum(expense) - sum(refund))`, rounded 2; `VariableSpend` removes the contract-linked part per item | FinancialReconciliationService.cs:224-244 |
| Contract-linked spend | each contribution carries `ContractLinkedNativeAmount`, clamped to [0,|amount|] | same |

### 2.5 Accounts: duplicates, hidden/archived, import accounts
| Case | Handling | Where |
|---|---|---|
| Same IBAN via two connections (e.g. FinTS depot + Enable Banking bookings) | keep BOTH, count once: only at account CREATION, a duplicate starts `IncludeInNetWorth=false` (audited `account.duplicate_excluded_from_net_worth`); connection-less duplicate (import/manual) steps back instead of the new bank account; never re-applied by sync | Ingestion/IngestionService.cs:242-292 (P1-14) |
| Explicit duplicate link (no IBAN needed: wallets, cash, manual) | `DuplicateOfAccountId` + `IncludeInNetWorthBeforeLink` (restores previous flag on unlink); statement about COUNTING only, moves nothing; no chains/cycles; the surviving side must be counted; PATCHing the flag back on drops the link | Accounts/AccountModels.cs:48-66; Accounts/AccountStore.cs:455+ (O-4/O-5) |
| `ImportLinkedAccountId` | a MERGE marker: Finanzguru archive's bookings are MOVED onto the target on every sync. Deliberately a different thing from the duplicate link | AccountModels.cs:17-23; Import/FinanzguruAccountReconciliationService.cs |
| Owner owns `IsActive`/`IncludeInNetWorth` | a sync may set them only on creation; a hidden account is never re-activated by sync; display name refreshed only if user did not rename (DisplayName == InstitutionName or == ProviderDisplayName) | IngestionService.cs:219-224,293-300; AccountModels.cs:25-36 (#125) |
| Import accounts are full accounts | created active, counted, in default group; migration promoted legacy archived containers (except those that duplicate a live IBAN -> marked duplicate); `UseForBalanceHistory` left false until balance anchor | Migrations/20260916120000_PromoteImportAccounts.cs:9-35; docs/IMPORT.md "An import creates a real account" |
| Manual account | `Provider=manual`, identification `manual:{guid}`, optional initial balance snapshot; manual bookings allowed only here (not on import archives); delete only if key starts `manual:` and unreferenced | Accounts/AccountStore.cs:296-360; Transactions/TransactionStore.cs:780-815 |
| Manual balance gate | the BANK CONNECTION (null), not the provider label | AccountStore.cs:379-395 |
| Hidden/archived | `IsActive=false`: listed under a marker, still offers "set balance"; excluded from sync totals | P0-4, O-4 |
| Group | every account is in a group (default group undeletable); SetNull on group delete | AccountModels.cs:67-98 |
| Linked portfolio | an account linked to a portfolio is excluded from account sums ONLY if the portfolio valued usably (has trades, no missing price/rate, converted); else account keeps own balance and result flagged incomplete | Portfolio/Investments/InvestmentNetWorthService.cs:39-110 (P1-7) |
| Depot account detection (FinTS) | depot account linked via `IdentificationHash == DepotKey`; `AND AccountId IS NULL` so a manual link is never overwritten | Ingestion/FinTsInvestmentSnapshotStore.cs:87-117 |

### 2.6 Categorisation
| Case | Handling | Where |
|---|---|---|
| Precedence | personal rule (priority order, `StopProcessing`) -> user-confirmed learned merchant mapping -> existing meaningful classification (anything not none/rule/learned/cloud/instance/catalog is protected) -> instance mapping (confidence >= 0.80, exact normalized alias, direction-aware) -> built-in Germany catalog | Categories/TransactionRuleEngine.cs:55-102 |
| `cloud` source | legacy value written before 2026-09-26; stays in the "recomputable" tuple FOREVER or old auto-classifications freeze as if manual | TransactionRuleEngine.cs:75-85 |
| Manual protection | `manual` is never overwritten by bulk reapply; external sources (e.g. `finanzguru`) count as user-level too | Categories/CategoryStore.cs:255; TransactionBulkAdvancedEndpoints.cs:233 |
| Key resolution | catalog keys fall back up the dotted path (`a.b.c` -> `a.b` -> `a`) to an existing active category | TransactionRuleEngine.cs:139-152 |
| Rules match on | abs(amount) for min/max; MCC exact case-insensitive; text case-insensitive; empty pattern matches all | TransactionRuleEngine.cs:154-189 |
| Category merge | one transaction across 8 tables, atomic; budget scopes keep the wider `IncludeDescendants` | Categories/CategoryMergeStore.cs |
| Seeding | default set seeded once per Space in chosen language; deleted default never returns; keys stable, names editable | Data/FullWorthSeeder.cs:180-200; Migrations/20260915140000_DefaultCategoryLanguage.cs:9-26 |
| Normalized counterparty | upper-case, non-alphanumerics -> space, collapsed | Merchants/MerchantNormalization.cs:8-13 |

### 2.7 Imports (Finanzguru and others)
| Case | Handling | Where |
|---|---|---|
| Number parsing | `ImportNumber.TryParse(value, ThreeDigitTail)`: both separators -> last is decimal; one separator repeated -> grouping; once + 1-2 digits -> decimal; once + >3 digits -> decimal; once + exactly 3 digits -> caller policy (`Grouping` for statement/Finanzguru money, `Decimal` for prices/quantities); strips currency symbols, all spaces, `'`, `_`; trailing sign `1.234,56-` = debit; each segment must be digits (rejects `1..2`) | Validation/ImportNumber.cs:5-117 |
| Finanzguru workbook | required headers checked by NAME not position (Buchungstag, Betrag, Waehrung, Buchungs-ID, Referenzkonto, Name Referenzkonto, Beguenstigter/Auftraggeber, Verwendungszweck, E-Ref, Analyse-Hauptkategorie, Analyse-Unterkategorie, Analyse-Umbuchung, Referenz-Original-ID, Split-Typ); optional `IBAN Beguenstigter/Auftraggeber`, `Kontostand`; first sheet only; max 100 000 rows, 64 MB sheet; date as OADate serial or text; blank trailing rows skipped but partially filled row = error | Import/FinanzguruWorkbookReader.cs:30-135 |
| Finanzguru fields mapped | `Buchungs-ID` -> `ExternalKey finanzguru:{id}` + `ProviderTransactionId`; `Analyse-Umbuchung = ja` -> `IsTransfer`; Haupt/Unterkategorie -> category via `CategoryResolver` (creates/matches), source `finanzguru`; `E-Ref` -> `EntryReference`; booking date used for value date too; `UseForBalanceHistory=false`; raw row + children kept encrypted in `RawJson` | Import/FinanzguruImportService.cs:236-275 |
| Finanzguru splits | `Split-Typ` in (`Original`,`Teilbuchung`,`Restbetrag`); children need `Referenz-Original-ID`; children must sum to the original, same account, original must have children; parent stored as ONE booking, children become `TransactionAllocations` with `CreatedByImportJobId`; parent carries no category | FinanzguruWorkbookReader.cs:123-128; FinanzguruImportService.cs:153-158,665-686,296-312 |
| Re-import onto a live account | semantic match (date, amount, currency, counterparty) against the bank's own rows enriches them (category, transfer flag, splits if not yet split) instead of duplicating; enrichments recorded for rollback | FinanzguruImportService.cs:190-246; Import/ImportTransactionEnrichment.cs |
| Duplicate detection in file imports | `Has` (same day, amount, currency, counterparty -> not booked again) vs `Probably` (same day/amount/currency, other spelling; day = booking OR value date; shown unselected) | Import/ExistingBookings.cs:6-22 |
| Fingerprints | investment import counts repeated identical rows in the same file (two real buys same day != duplicate); security match strict: ISIN alone decides, WKN/ticker/name only if exactly one hit | Portfolio/Investments/InvestmentImportCandidates.cs:23-45 |
| Statement import (MT940/CAMT/PDF) | existing account chosen by the user (never creates), closing balance may anchor; PDF statements for bank B/bank A | docs/IMPORT.md:188-240; Import/BankStatementFile.cs, BankStatementPdf.cs |
| Rollback of an import | provenance tables list what the job created; merges (`TransactionMergeService`) re-point 16 FKs so user work (tags, reviews, contract links, purchases) survives; guarded by `TransactionMergeGuardTests` against schema drift | Import/TransactionMergeService.cs:1-66; ImportTransactionProvenance.cs:13 |
| Staging retention | candidate rows and receipt source text scrubbed after 30 days | Import/ImportStagingCleanupService.cs:25,144-170 |
| MT940 text from FinTS | old rows stored the raw `:86:` block (subfields `?20`, `?32`); repaired once at startup from `RawJson`, only counterparty/text/counter-account token changed, user input untouched | Transactions/Mt940TextRepair.cs:9-23,93 |
| Import account mapping | `SourceKey` normalized account ref -> Account remembered per Space | Import/ImportSourceAccountStore.cs |

### 2.8 Contracts, budgets, collections, loans
| Case | Handling | Where |
|---|---|---|
| Contract detection | expenses grouped by normalized provider key (legal suffixes stripped) + currency; >=3 occurrences, >=2 gaps; cycle from median gap (5-9 d weekly, 12-16 bi-weekly, 25-36 monthly, 55-70 bi-monthly, 80-100 quarterly, 170-195 half-year, 340-385 yearly); amount variation <= 35 % of median; confidence = .45 gap + .35 amount + .20 sample, kept >= 0.68; becomes a CANDIDATE needing confirmation | Contracts/ContractDetectionService.cs:56-110,308-314; ContractIdentity.cs |
| Contract merge | merged-away rows keep `MergedIntoContractId` and their payment account; bookings keep counting for survivor; preview token revalidated against chosen survivor | Contracts/ContractMergeExecutionService.cs:68-94 (O-6) |
| Cadence math | shared `ContractCycle` (next, periods/year, next on/after); unknown cycle = monthly | Contracts/ContractCycle.cs |
| Fixed-cost flag | `CountsAsFixedCost=false` removes it from available/forecast without deactivating | Contracts/ContractModels.cs:24-38 |
| Price change | evidence transaction, pending/confirmed/ignored | PriceChanges |
| Budget spend | counts only visible accounts, not ignored, not transfer, not `PDNG`; date `BookingDate ?? ValueDate`; category scope expands to descendants | Budgets/BudgetScopeStore.cs:188-232 |
| Budget cycle | calendar month default; weekly = custom 7-day from anchor; quarter; year; `custom` needs both dates else falls back; salary-cycle via IncomeSchedule | Budgets/Cycles/BudgetCycleCalculator.cs:201-215 |
| Carry-over | modes Disabled / PositiveOnly (overspend never reduces next) / Enabled (remainder either way); start `as-far-back-as-possible` (NULL), `this-period`, `from-date`; pure calc, never rewrites history | Budgets/CarryOver/BudgetCarryOverCalculator.cs:5-40; BudgetModels.cs:17-25 |
| Budget alerts | near 80 %, critical 100 %; once per cycle+threshold via NotificationDedup; skipped when partial access or FX incomplete | Notifications/BudgetNotificationService.cs:55-71 |
| Collection sums | each booking counted ONCE per collection; collections overlap, so NEVER sum across collections; computed in base currency, missing rate -> incomplete + names the currency; list grouped by (collection, currency, day) in one query; status only affects sort (active, completed, archived) | Collections/CollectionStore.cs:21-60,95-140 |
| Loan | amortization: rounds each step to 2 d.p. away-from-zero, last payment = balance + interest, throws if payment <= interest, caps at 10 000 periods | Loans/Amortization/AmortizationCalculator.cs:26-60 |
| Linked mortgage on property | share of residual debt per property = `AllocationPercent`; only counted debts that are in net worth; currency stays the debt's until converted together with market value | Portfolio/Wealth/WealthOverviewService.cs:489-501 |

### 2.9 Investments
| Case | Handling | Where |
|---|---|---|
| Position | derived from ledger; oversell/zero-qty impossible (DB trigger) | Migrations/20260830161000...:14-75 |
| FinTS depot snapshot | MT535 gives only TODAY's holdings: one `security_transfer_in` row per security (`Source=fints_snapshot`, key `fints-position:*`) rewritten per sync; holdings no longer reported are removed; snapshot reduced to the REST not explained by buys recognised from giro bookings (`SnapshotRestRule`) to avoid double quantity; applied in two places identically | Ingestion/FinTsInvestmentSnapshotStore.cs:47-85,279-300; Reconciliation/SnapshotRestRule.cs:20-50 |
| Securities from giro bookings | `SecuritiesBookingMatcher` reconstructs buys from the paying booking; quantity null if no price that day; auto-applied only if sum matches holding; user can dismiss (`DismissedSecuritiesBookings`) | Reconciliation/SecuritiesBookingMatcher.cs:45-72 |
| Price missing | position unpriced, portfolio incomplete; unit price derived from reported market value if bank sent none | P1-8; InvestmentNetWorthService.cs:84-86 |
| Holding without ISIN | allowed (untyped NULL param bug fixed) | P1-8 |
| Cost basis | `CostPrice` own column, NULL = unknown (not 0, not Price) | Migrations/20260917140000_InvestmentTradeCostPrice.cs |
| Performance | TWR default, MWR/XIRR when dated flows; buys/sells/deposits cause no artificial jumps | docs/PRODUCT_DECISIONS.md:127-128; Portfolio/Investments/InvestmentPerformanceMath.cs |
| Delete FinTS connection | also removes portfolios (`ProviderName` carries connection id), trades cascade, securities nothing else uses (watchlist/benchmark/import/other trades keep it) | P1-15 |
| Imported amounts | unsigned; direction in `TradeType` | InvestmentImportCandidates.cs:41-45 |

### 2.10 Net worth / wealth
| Case | Handling | Where |
|---|---|---|
| Definition | accounts (included, current balance per currency, minus duplicates, minus accounts represented by a usable depot) + manual assets + investments + (real estate equity breakdown) - loans (active) - liabilities (included) | Portfolio/Wealth/WealthOverviewService.cs; P0-3 |
| One implementation | dashboard tile, wealth page and sparkline must agree; pinned by tests; single-writer guard for snapshots | tests/.../Architecture/NetWorthSingleWriterGuardTests.cs |
| Snapshot writer | background worker every 6 h (`CaptureTodayAsync`); first run `RebuildAllHistoryAsync` | Portfolio/NetWorthSnapshotService.cs:350-376 |
| Components | PensionAssets (Asset kind `insurance_pension`) and RealEstateAssets are SUBSETS of ManualAssets converted with same rates | Wealth/WealthOverviewService.cs:77-110,200-207 |
| Rates used | each converted component reports per-currency rate, fixing date, `IsStale` | WealthOverviewService.cs:12-17 |
| Negative balances | counted in the headline; donut drops negative slice but is labelled "Anlagemix" | P3 |
| Emergency fund | prefs `wealth.emergencyFund` (scope of accounts) | Preferences |
| Projection | prefs `wealth.projection` (years, savings, return, inflation; years 0 = off); projected points never touch measured series | O-6 |

### 2.11 Spaces, privacy, encryption
| Case | Handling | Where |
|---|---|---|
| IBAN | never stored; keyed lookup token + last 4 | AccountModels.cs:45-46 |
| Encrypted columns | `Transactions.RawJson`, BankConnection session/authorization secrets, EB profile private key + refresh token, FinTS raw responses, import candidate raw source, staging payload | Ingestion/IngestionService.cs:131,660; BankConnectionStore.cs:304-305; EnableBankingProfileStore.cs:88 |
| Key loss | `DataEncryptionKeyGuard` refuses to start if the key cannot be the DB's | Security/DataEncryptionKeyGuard.cs |
| Account deletion | purge manifest classifies EVERY table (space-owned, user-owned, historical actor, global, instance); a new unclassified table fails a test | DataErasure/PersonalDataPurgeManifest.cs:12-80 |
| Partial access | members with only some accounts: budgets/reports flag `PartialAccess`; reports with an inaccessible account throw | FinancialReconciliationService.cs:60-66; BudgetReconciliationService |

---

## 3. Rules learned

### 3.1 Money rules (CLAUDE.md "Money rules that must not be broken")
1. Parse imported numbers only with `Validation/ImportNumber.cs`, never a culture.
2. Never overwrite an original-currency amount with a base-currency conversion; a conversion is derived.
3. An account's own balance must reach the user without a link to a separate asset entity; display must not depend on a manual post-import step.
4. A missing FX rate marks the result incomplete: never 1:1, never 0.
5. A historical value is stored as of its date; never recompute the past with today's rate.

### 3.2 IMPROVEMENT_PLAN: one rule per defect (docs/IMPROVEMENT_PLAN.md)
Finance-relevant items. Items about the Cloud, Codex, release, CI, tenant-isolation process are listed at the end as non-finance.

| ID | Rule it teaches |
|---|---|
| P0-1 | Decide decimal vs grouping from separator shape, never from culture (`AllowThousands` accepts `1234.56` as 123456); ambiguous "one separator + exactly 3 digits" is a per-field caller policy (money = grouping, price/qty = decimal). |
| P0-2 | A balance row carries its own currency; bucket and convert by the row's currency, and select amount+currency from the SAME row (one correlated subquery, not two). |
| P0-3 | The headline net worth must include loans and portfolios, from the same service as the wealth page; component mapping is tested separately from the total. |
| P0-4 | An import cannot know its balance, but the owner must be able to give it one; reconciliation/sync must never undo an owner decision; "needs a manual follow-up step" is itself a defect (later: import creates a real account, counted as incomplete until anchored). |
| P0-5 | The data-encryption key volume must never be removable by compose (`down -v`); losing it makes every encrypted column unreadable. |
| P1-6 | Per (account, currency) the newest capture wins; per account choose a headline currency separately, deterministic (declared currency, then largest); one selection rule used by every surface. |
| P1-7 | Exclude a linked account from sums only if its portfolio produced a usable valuation, else keep the account's own balance and flag incomplete; track incompleteness per portfolio. |
| P1-8 | An unreadable amount is null/skipped and reported, never 0 (a fingerprint key would have made the 0 permanent); derive depot unit price from reported market value; holdings without ISIN must not break the snapshot. |
| P1-9 | A trend chart reads the already-converted series; unknown days are gaps, never 0, and never mix currencies. |
| P1-10 | Default reporting currency is the Space base currency, never hard-coded EUR. |
| P1-11 | The only path that gives an account a balance needs an end-to-end test (every wallet stored, currency kept, history appended not overwritten, unannounced account ignored). |
| P1-12 | Back-fill FX history deep enough for the chart window; a day that cannot convert a row is unknown, not a smaller net worth. |
| P1-13 | A pending-TAN state is its own health state with its own action; reconnect dispatches on provider and never rewrites a connection's provider. |
| P1-14 | Same IBAN connected twice: keep both connections, count the money once; decide only at creation, never silently flip an owner's choice; show why an account is not counted. |
| P1-15 | Deleting a connection deletes the data it created (portfolios, unused securities) but never unrelated investment history. |
| O-1 | Never substitute a sync timestamp for a missing booking date; fall back to value date visibly or say "date unknown" (needs raw provider sample; still open #109). |
| O-2 | A pending row must be resolved when it books or cancels (reconcile against what the provider still reports, only on a COMPLETE run); never delete rows carrying user input. |
| O-3 | Fix list ordering in the ordering, not the display (null dates, pending position); (superseded 2026-11-06: order by pay date). |
| O-4/O-5 | "These two accounts are the same" needs an explicit, user-chosen, reversible link independent of IBAN; counting links move no data; no chains; restore the stored previous flag on unlink; a different concept (merge marker) must not be reused. |
| O-6 | One shared rule for an unknown currency in a merge (does not vote; two known codes conflict); nothing is deleted on merge; the merged-away rows stay for history. Forward projections are dashed, same scale, never mixed with measured series; null net worth must not pass `isFinite(Number(null))` as 0. |
| O-8 | An empty picker must say WHY (only institutions enabled in your own Enable Banking app appear). |
| O-9 | A backend capability nobody can reach in the UI is not a feature; statement import must target an existing account and report why a balance was not applied. |
| P2 rate provenance | A converted total states which rate and date produced it; cross rate reports the older fixing; only actually converted currencies are listed; rates print with significant digits. |
| P2 balance provenance | A balance says where it came from (provider/manual/import), carries the owner's note and an as-of date; future as-of refused. |
| P2 subtotals | A subtotal that omits unconvertible money is marked; silence is the defect. |
| P2 history rewriting | A measured snapshot is kept; back-cast only fills gaps and re-anchors; use a strict "observed" predicate, not one with slack. |
| P2 pending offset | Anchor the back-cast on the BOOKED balance so anchor and deltas describe the same money. |
| P2 asset valuation | A valuation may never relabel currency; "date valued" and "date recorded" are two facts, never stamp "today" as a valuation date; accepting an older stated date than the current one is refused. |
| P2 balance meaning | Show whether a figure is booked/available/expected; derive it from type in one place; never client-side copy of the table. |
| P2 preference x7 | One balance-type preference table feeding rank, "is settled", and label; several types with identical CapturedAt must not flip. |
| P2 wallet-level failure | One account failing must not abort the connection; connection-level errors (rate limit, consent expired) still abort. |
| P2 account currency EUR default | Never invent the currency; resolve from what arrived; EUR only as logged last resort. |
| P2 import stamps EUR | Unreadable currency cell = visible row error; absent column = Space base currency; do not reject foreign-currency bookings on a EUR account. |
| P2 forecast balance | Forecast reads the same current-balance selection as everything else (per account x currency). |
| P2 allocation donut | Do not split a converted total with unconverted ratios; return converted subsets. |
| P2 demo seed | Seed data must exercise the real path (wallet with bookings, refunds not income) or it reproduces the bug. |
| P2 drawer details | Never infer `isManual`/"has bank details" from absent fields; send explicit flags. |
| P2 dead scheduler | Do not keep a second unreferenced scheduler; cadence floor lives in `CanBackgroundSync`. |
| P2 EB registration | In-memory registration state is right (holds a private key); the answer on loss is an explicit `expired`/`registration_lost`, not 404. |
| P2 tenant isolation (open) | 51 entity types carry `FullWorthSpaceId`, 690 hand-written filters, 0 global query filters: a forgotten filter leaks; options = EF global filter, dev/test interceptor, per-module isolation tests. DECISION for the rebuild: choose structurally. |
| P3 test templates | Test DB templates must be fingerprinted and advisory-locked, or parallel runs destroy each other. |
| P3 negative balances | Hero total and donut must say what they exclude. |
| P3 rename | The Finance*->FullWorth* vocabulary mismatch was never fixed (pure churn): pick names once in the rebuild. |

Non-finance items from the plan (ignore for Finanzen): P1-1..P1-5 (Cloud/knowledge packs, now abolished), O-7 (company car on gross, Gehalt), O-10 (bAV, Gehalt/Pension), and P2 Cloud/Codex/version/healthcheck items.

### 3.3 Further rules found in code comments (not in the plan)
- Seed default categories ONCE per Space; never re-seed a deleted one (Migrations/20260915140000...).
- Category identity is the dotted KEY, never the name; keep keys stable across languages (Data/DefaultCategoryNames.cs:3-9).
- An automatic classifier must keep treating legacy `cloud` as recomputable forever (TransactionRuleEngine.cs:75-83).
- Prefer leaving a duplicate over deleting a real payment when pairing pending/booked (PendingSupersession.cs:21-23).
- Do not reinterpret an existing column to mean something new (CostPrice got its own column, NULL = unknown) (Migrations/20260917140000...).
- A rule that must hold in two places is ONE pure function (SnapshotRestRule, ImportCurrency, ExistingBookings, CurrentBalances).
- A synchronized background value must not overrule an owner's field (IsActive, IncludeInNetWorth, DisplayName, depot-account link) (IngestionService.cs:219-300, FinTsInvestmentSnapshotStore.cs:97).
- A hand-written FK list over `Transactions` rots: guard it against the live schema (TransactionMergeService.cs:13, `TransactionMergeGuardTests`).
- Raw SQL referencing tables that tests create by hand diverges: the test harness hand-created a subset of the raw-SQL schema (P1-15 note).
- Provider payload facts (measured, not assumed): banks keep reporting a card payment as pending after it booked; `transaction_id` is an unstable pointer, `entry_reference` is the stable key but rare for pending (IngestionService.cs:583, PendingSupersession.cs:6-9).
- Sync is throttled: >= 360 min per connection (persisted `NextSyncAllowedAt`), wake-up every 15 min, rate-limit cooldown 360 min, 7-day overlap window, max 250 pages per account (Banking BankSyncService.cs:12-21,745-748; docs/BANKING_SAFETY.md mandatory).
- FinTS the FinTS bank: depots via FinTS, bookings via Enable Banking is a real setup; FinTS needs `FinTsProductId`; TAN may park a connection.
- Retention is permanent by default for transactions, raw provider data and audit; only import staging expires (30 d) (docs/PRODUCT_DECISIONS.md:194-199).

---

## 4. Background jobs

| Name (class) | What | Schedule | Where |
|---|---|---|---|
| BankSyncWorker | sync all due bank connections (Enable Banking + FinTS), per-connection floor 360 min | wakes every 15 min (clamp 5-60); per-conn >= 6 h | FullWorth.Banking/Services/BankSyncWorker.cs, BankSyncService.cs:12-21 |
| BankingProviderStatusWorker | refresh provider status cache | every 360 min (15-1440) | Banking/Services/BankingProviderStatusWorker.cs:16 |
| BankingInstitutionCatalogWorker | refresh bank picker catalog | every 1440 min (60-10080) | Banking/Services/BankingInstitutionCatalogWorker.cs:16 |
| FxRateFetchWorker | ECB rates (+ one-time 400-day backfill, 60-day recheck) | every 12 h (clamp 1-168) | Backend/Modules/Fx/FxRateFetch.cs:112 |
| NetWorthSnapshotWorker | rebuild all history once on start, then capture today | every 6 h | Portfolio/NetWorthSnapshotService.cs:350 |
| ContractDueNotificationWorker | push for contracts due within 3 days (once per occurrence) | every 24 h | Notifications/ContractDueNotificationWorker.cs:45 |
| PropertyAssetNotificationWorker | energy-certificate expiry, stale valuation push | every 24 h | Notifications/PropertyAssetNotificationWorker.cs:8 |
| (event) BudgetNotificationService | near/over budget push, after reconciliation | on demand | Notifications/BudgetNotificationService.cs |
| (event) NewBookingNotificationService | new bookings push | per sync | Notifications/NewBookingNotificationService.cs |
| ImportStagingCleanupWorker | purge stale import candidates and receipt source text | every 24 h, retention 30 d | Import/ImportStagingCleanupService.cs:144 |
| Mt940TextRepairWorker | one-off repair of raw MT940 bookings | once after start (30 s delay) | Transactions/Mt940TextRepair.cs:94 |
| IntelligenceSchedulePlannerService / IntelligenceScheduledJobWorker | AI categorisation/classification jobs (daily incremental, weekly deep, quarterly), leases, heartbeat 2 min, defers 6 h on missing credential | planner every 15 min | Intelligence/ScheduledIntelligenceJobs.cs:16,77 |
| TaxAutomaticAnalysisWorker | tax candidate analysis (tax assistant, unassigned domain) | every 30 min | Tax/TaxAutomaticAnalysisScheduler.cs:11 |
| AccountDeletionPurgeWorker | purge deleted accounts after grace period | `PurgeInterval` option | FullWorth.Web/Modules/Auth/AccountDeletionPurgeWorker.cs:12 |
| Not finance (Belege/Gehalt) | PurchaseNotificationWorker (hourly), ReceiptScanQueueWorker, AmazonSyncWorker, PaperlessAutoImportWorker, PaperlessDocumentFetchWorker, Compensation DocumentImportWorker | | |

Also on startup: category seeder per Space (Data/FullWorthSeeder.cs), `DataEncryptionKeyGuard`, EF migrations.

---

## 5. Settings and preferences that change finance behaviour

| Key | Scope | Meaning | Default |
|---|---|---|---|
| Space `BaseCurrency` | Space | reporting currency for all converted totals | EUR |
| Space `DefaultCategoryLanguage` | Space | language of seeded categories (fixed at seed) | de/en chosen at setup |
| `dashboard.layout`, `dashboard.layout.mobile`, `navigation.mobile` | user x Space pref | UI layout blobs | empty `{}` |
| `notifications.types` | user x Space pref | map of notification type -> on/off (keys = NotificationTypes: `bank_reauth, bank_sync_error, contract_due, budget_near, budget_over, backup_failed, transactions_new`, plus Belege/property types) | all on |
| `notifications.display` | user x Space pref | `showAmounts` on lock-screen pushes | off (amount shown only if allowed) |
| `wealth.emergencyFund` | pref | which accounts count as reserve | empty |
| `wealth.projection` | pref | years (0 = off), savings/month, return %, inflation % | off/empty |
| `wealth.window` | pref | chart window | empty |
| CashflowPlanSettings | Space | horizon mode, safety reserve, include pending income/expenses, variable forecast mode | `next_income`, 0, false, false, `pace_blend` |
| Budget fields | budget | `CarryOver`, `CarryOverOverspend`, `CarryOverStart/From`, alert near/critical % | off, off, NULL, 80, 100 |
| Contract `CountsAsFixedCost`, `IsActive` | contract | forecast inclusion | true |
| Account `IsActive`, `IncludeInNetWorth`, `GroupId`, `SortOrder`, appearance | account | visibility and counting | true/true |
| FinanceMemberRoleTemplates / CapabilityGrants / AccountOwners | member | permissions and account visibility | viewer template |
| Options `Fx` (`Enabled`, `ProviderBaseUrl`=api.frankfurter.app, `RefreshIntervalHours`=12, `BackfillDays`=60, `HistoryBackfillDays`=400) | instance | rate source | as listed |
| Options `Sync` (`IntervalMinutes`=15, `MinimumBackgroundSyncIntervalMinutes`=360, `RateLimitCooldownMinutes`=360, `OverlapDays`=7, `PersistBatchSize`=250, `MaxPagesPerAccount`=250) | instance (Banking) | bank sync cadence | as listed |
| Options `MarketData` (`Provider` preset/`custom`/`none`, URL templates, `ApiKey`, `BackfillDays`=400) | instance | security price source | `none` |
| Options `ImportStagingRetention.RetentionDays` | instance | staging purge | 30 |
| BankingInstanceSettings.FinTsProductId, EnableBankingProfiles | instance/Space | bank provider credentials | none |
| `FullWorthHost__Unified` etc. | deployment | unified container | true |

Space-scoped lists are NOT preferences: account visuals, seen states and saved analyses moved to their own tables (#177).

---

## 6. Links into receipts (Belege), compensation (Gehalt), pension

Each of these becomes a capability call in the new world. Direction: who holds the FK.

### 6.1 Finance <-> Receipts/Purchases (Belege)
| Link | Direction | Detail |
|---|---|---|
| `Purchases.TransactionId` | Belege -> booking | a purchase is matched to a payment booking (also `PurchaseTransactionLinks`, `PurchasePaymentLinks` (PurchaseId, TransactionId unique), `PurchaseAllocationLinks`) |
| `PurchaseRefunds.TransactionId`, `PurchaseItemReturns.RefundTransactionId` | Belege -> booking | refund booking attached to a return |
| `TransactionAllocations.PurchaseItemId` | Finance -> Belege | a split line IS a purchase item (article split); item-level categories feed category budgets |
| `PurchaseTagLinks` + `FinanceTags` | shared | Collections are the same table as receipt tags; the `FinanceTag` class is defined in Purchases (PurchaseArticleModels.cs:219) |
| `Categories` | shared | purchases, items, `ProductIdentities.DefaultCategoryId`, `Products` reference `FinanceCategory`; `CategorizationRule.Target` also matches purchase items |
| `Merchants`/NormalizedCounterparty | shared | merchant normalization used by purchase matching and analytics |
| Transaction merge | finance -> Belege | `TransactionMergeService` re-points Purchases, PurchasePaymentLinks, PurchaseRefunds, PurchaseItemReturns on merge (Import/TransactionMergeService.cs:56-60) |
| Notifications | Belege uses finance dispatcher | purchase_* types in `NotificationTypes` |
| Deletion/erase | `AccountPurgeService`, purge manifest | covers purchases tables too |
| Import jobs | shared | `ImportJobs`-like tables for receipts (`ReceiptImportBatches`, `PurchaseImportLinks`); `ImportStagingCleanupService` scrubs receipt text |
| Paperless/Amazon | Belege only | not finance, but `PaperlessReceiptConnections`, `AmazonConnections` hang off Space |

### 6.2 Finance <-> Compensation/Pension (Gehalt)
| Link | Detail |
|---|---|
| Compensation tables (`compensation_profiles`, `_scenarios`, `_history`, `_payslips`, other-income, `CompensationDocumentImports`, `EmploymentContractStates`) | created by their own stores via `CREATE TABLE IF NOT EXISTS` (Modules/Compensation/*Store.cs:175..582); NO FK into Accounts/Transactions found; scoped by user. |
| `IncomeSchedules` | finance-side expected income (can be auto-detected from salary bookings); feeds salary-cycle budgets, cashflow, wealth preview. Natural capability: Gehalt could provide "expected net salary + pay day" to Finanzen. |
| `Categories` `income.salary` | salary bookings categorised in Finanzen |
| `BavContracts.AssetId` -> `Assets` (SET NULL) | pension contract mirrors a manual asset of kind `insurance_pension`, which Wealth counts as `PensionAssets` |
| `BavContracts.RecurringContractId` -> `Contracts` (SET NULL) | pension contribution is a recurring contract |
| `BavSnapshots/Contributions/Costs/InvestmentAllocations/Documents` | pension-only; `BavDocuments` ties to document extraction |
| Wealth preview basis | `WealthPreviewBasisService` reads Contracts, Budgets, IncomeSchedules (not Compensation directly) |
| Orphans to assign | Tax assistant (`TaxCandidates` reference Transactions/Contracts/Categories; `TaxAnalysisRuns`; 17 endpoints) and Coach/AI Intelligence (`IntelligenceDbContext`, learned merchant mappings, financial signals) belong to none of the three named apps. |

---

## 7. Size

| Item | Number |
|---|---|
| Migration files in Backend (`[Migration]`) | 106 (+ about 30 in `Modules/Intelligence/Migrations`, + Web auth migrations); first 2026-08-11, most 2026-08-30 to 2026-09-26; a few classes in the folder are helpers not migrations |
| Distinct tables ever created (union EF + raw) | about 153; about 3 dropped (PurchaseReconciliationConfirmations, BankValidationRecords, Legacy*) |
| Tables that are finance (this inventory) | about 85 (accounts 8, transactions 9, categories/rules/merchants/tags 8, contracts/income/budgets 17, loans/assets/liabilities/valuations/snapshots/real-estate detail 25, investments 11, fx 1, imports 9, banking 8, prefs/notifications/push/audit/spaces 11); minus overlap with Belege (about 30 purchase/receipt/paperless/amazon), Tax 9, Pension 6, Compensation 8 |
| EF `DbSet`s on `FullWorthDbContext` | 95; `IntelligenceDbContext` 27 |
| HTTP routes (all backend, recorded) | 651 in `tests/FullWorth.Backend.Tests/Architecture/route-surface.txt` (+27 in Banking project) |
| Route mappings per finance module (rough count of `Map*` calls) | Portfolio 121 (assets, investments, wealth), Contracts 27, BankConnections 26, Analytics 24, Accounts 24, Categories 22, Import 21, Transactions 20, Budgets 16, Coach 12, FullWorthSpaces 10, Collections 10, Merchants 8, Loans 6, Export 6, Push 5, Ingestion 5, Reconciliation 3, Users 2, Preferences 2, Audit 1 = about 380 finance; non-finance: Purchases 134, Compensation 44, Pension 21, Tax 17, Paperless 10, Intelligence 41 |
| Backend C# size of finance modules | Import 6.4 k lines, Banking project 3.3 k lines in Services alone |
| Architecture guards | route surface list, layer separation (store is only DB access), module boundaries, endpoint registration, net-worth single-writer, spending-review reason parity |
| Docs worth reading in the new repo | docs/IMPORT.md (760 lines), docs/BANKING.md, docs/BANKING_SAFETY.md, docs/PRODUCT_DECISIONS.md, docs/CATEGORIZATION_CATALOG.md, docs/POTENTIAL_FINANCE_DATA_IDEAS.md, docs/DATABASE_CONVENTIONS.md |

### Open questions for the design
1. Account visibility model (AccountOwners owner/viewer + capability grants + templates): keep? It is the most complex permission surface (3 layers).
2. Collections = receipt tags: in a split into apps, who owns `FinanceTags`? (Belege links to it via PurchaseTagLinks.)
3. Investments: ledger-as-truth with DB trigger vs FinTS "snapshot row" hack (`Source=fints_snapshot` + `SnapshotRestRule`): a proper position-snapshot table would remove the rest rule.
4. Two persistence styles (EF + raw SQL) caused drift (hand-written FK lists, test harness copies): choose one.
5. Space-scoping without global query filters (P2 tenant isolation) is still undecided.
6. Tax assistant and Coach/Intelligence are unassigned.
7. Open data question #109: wallet booking dates (needs a raw provider row).
