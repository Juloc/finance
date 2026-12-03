# The report of `migrate-1.0.sh`, and where every line of it is done

Written by `scripts/migrate-1.0.sh` of base **v1.0.0** (the newest release tag, read live on 2026-12-01) on 2026-12-01, step M0 of [MOVE-1.0.md](MOVE-1.0.md). The script's own file (`docs/migration-1.0.md`, 2 733 lines of service and page stubs) is replaced by this one: the stubs said `TODO` for the types, the permission and the body of every endpoint, so what is kept is what the script found, with a place for each line. A place is **M0** (done in this step, with the proof) or **M1 to M8** (the step of MOVE-1.0.md where it is done). `/api/...` addresses of 0.x are still mapped as JSON (decision 4, `src/Finance/Legacy.cs`, a stopgap that each step shrinks).

The script found 185 endpoints (MOVE-1.0.md counts 167 routes: the script counts every method of every route), 32 pages of the router, 1 714 texts, no own colour, 9 inline sizes, 9 script tricks, 30 test lines on 0.x addresses, 4 findings of `check-app.sh`.

## What the script did (all M0)

| What the script said | Place |
|---|---|
| `base/` renewed 0.5.1 to 1.0.0 (release v1.0.0) | M0: `base/VERSION` is 1.0.0, `check-app.sh`: "unchanged (246 files)" and "up to date" |
| `Directory.Packages.props` merged | M0: the base's versions for Npgsql and the JWT package (a patch step each); no package added (C-13) |
| Dockerfile: the line that copies `base/ui` is gone | M0: the image builds the modules only; the heap ceiling of 240 MB stays (docs/DECISIONS.md) |
| `Finance.csproj` references Base.Ui, Base.Accounts and Base.Web | M0 |
| `Finance.slnx`: the modules of `base/` listed again | M0 |
| folders `Data`, `Logic`, `Service`, `Pages`, `Components`, `Texts`, `Assets` | M0 made them; `Pages/Moving` and `Components/Moving.cs` hold the placeholder; `Logic` fills in M1 to M7 (the 32 stores move there), `Service` in M1 to M7, `Data` from M1 |
| `Migrations/` stays where it is | M0: all 32 unchanged (the set is still called `app`, DATA-02, DATA-04) |
| the csproj embeds Texts, Assets/app.css and the files beside the pages | M0 |
| `Assets/app.css`: the app's colour; "the other rules of `wwwroot/app.css` are hand work" | M0 for the colour (`--accent-color` black and white, the same as `AccentColor` in `FinanzenHost`); the other rules went with the 0.x frontend and come back as page styles (`Pages/<Name>/<Name>Page.css`) in M1 to M7 |
| Texts written (1 714 and 1 714) | M0: `Texts/de.txt` and `en.txt`, the same keys in both (the start fails and `ErrorTextTests` fails otherwise); two blocks added: `moving.*` and `err.request.refused`; the renamed keys are the table in "Texts" below |

## What is left, in the order of the script (the eight points)

| Point | Place |
|---|---|
| 1. The definition and the four calls | M0: `src/Finance/FinanzenHost.cs` (id `finance`, name Finanzen, icon `wallet`, colour, the menu, roles and permissions, the settings rules, the migrations) and `Program.cs` |
| 2. Every endpoint becomes a service | M1 to M7, area by area: the table "Endpoints" below names the step of each |
| 3. Every JavaScript page becomes a C# page | M1 to M7: the table "Pages" below; until then each address answers with "this part is being moved" (M0) |
| 4. `wwwroot/app.css` becomes page styles; remove `wwwroot/app.js`, the page scripts, `index.html`, `i18n/` | M0 removed all of `wwwroot` (the 0.x frontend, 38 files) and its guard tests; page styles come with each page |
| 5. The texts: look at the keys that changed, write the texts the new pages need | M0 converted; each step writes the texts of its pages into both files |
| 6. The tests are pointed at services and pages; the rows of every list into `budget-seed.sql`; `PageBudgetTests` | M0: `PageBudgetTests`, `AppKit`, `TestDbGuard` and `budget-seed.sql` (25 accounts, 100 000 bookings); M1 to M7 point their area's tests and add their rows; M8 the whole |
| 7. The walkthrough: `walkthrough-seed.sql`, `walkthrough-pages.txt`, `dev/screenshots.sh` `PAGES` | M0: the three files exist with accounts and bookings; each step adds its pages and rows; the README pictures are made in M8 |
| 8. `base/tools/check.sh` green; the CI workflow and the Dockerfile as `new-app.sh` writes them | M0: `check.sh` runs (docs/DEVELOPMENT.md; the result is in MOVE-1.0.md "State"); the CI triggers include `migrate-1.0`; the Dockerfile differs from the template only by the heap ceiling and the project name; the workflow keeps its own test step (`scripts/test.sh`) |

## Roles today

| The script said | Place |
|---|---|
| roles `admin` and `member` | M0: `FinanzenHost`: `admin` holds every permission and names none; `member` holds `finance.read` and `finance.write`; `finance.admin` (the installation: feeds, intervals, limits) is held by `admin` only. There is no read-only role: a guest of a share is narrowed by the share's mode (DATA-03), not by a role. `FinanzenHostTests` holds this. |

## Endpoints (185): the step of each

Method, address of 0.x, the file it is mapped in, and the step where it becomes a service (or is folded into its page's read, MOVE-1.0.md decision 3). "Role today" was "any signed-in person" for every one of them; the permission each service names is `finance.read` for a read and `finance.write` for a change (`finance.admin` for the settings of the installation, M2, M3, M6, M7). Step-up (decision 10) is declared on the service; the ten endpoints that ask for a proof today (some only for one of their modes: the raise of a share to Schreiben) are named in the last column.

| Method | Address | File | Step | Note |
|---|---|---|---|---|
| GET | `/api/groups` | Accounts/AccountEndpoints.cs | M1 done | service ReadAccounts (the page reads groups, accounts, balances and shared accounts in one trip) |
| POST | `/api/groups` | Accounts/AccountEndpoints.cs | M1 done | service CreateGroup |
| PUT | `/api/groups/{id:guid}` | Accounts/AccountEndpoints.cs | M1 done | service RenameGroup |
| DELETE | `/api/groups/{id:guid}` | Accounts/AccountEndpoints.cs | M1 done | service DeleteGroup |
| GET | `/api/accounts` | Accounts/AccountEndpoints.cs | M1 done | service ReadAccounts |
| GET | `/api/accounts/totals` | Accounts/AccountEndpoints.cs | M1 done | service ReadAccountTotals |
| POST | `/api/accounts` | Accounts/AccountEndpoints.cs | M1 done | service CreateAccount |
| PUT | `/api/accounts/{id:guid}` | Accounts/AccountEndpoints.cs | M1 done | service UpdateAccount |
| POST | `/api/accounts/{id:guid}/hide` | Accounts/AccountEndpoints.cs | M1 done | service SetAccountActive |
| POST | `/api/accounts/{id:guid}/show` | Accounts/AccountEndpoints.cs | M1 done | service SetAccountActive |
| DELETE | `/api/accounts/{id:guid}` | Accounts/AccountEndpoints.cs | M1 done | service DeleteAccount |
| POST | `/api/accounts/{id:guid}/balances` | Accounts/AccountEndpoints.cs | M1 done | service AddBalance |
| GET | `/api/analysis` | Analysis/AnalysisEndpoints.cs | M6 |  |
| GET | `/api/balances/day-ends` | Balances/BalanceEndpoints.cs | M1 done | service folded into ReadBookings (Logic/DayEnds, the second trip of the page) |
| GET | `/api/bank/profile` | Banks/BankEndpoints.cs | M3 done | folded into ReadBanks (the application is one statement of the page's one trip) |
| PUT | `/api/bank/profile` | Banks/BankEndpoints.cs | M3 done | service SaveBankProfile, step-up `bank.key` declared on it (the proof is the confirm page, not a field) |
| POST | `/api/bank/profile/verify` | Banks/BankEndpoints.cs | M3 done | service VerifyBankProfile |
| DELETE | `/api/bank/profile` | Banks/BankEndpoints.cs | M3 done | service DeleteBankProfile (its question is a page: `/settings/banks/profile/delete`) |
| GET | `/api/bank/institutions` | Banks/BankEndpoints.cs | M3 done | service ReadBankInstitutions (the page of choosing a bank filters the provider's list) |
| POST | `/api/bank/connect` | Banks/BankEndpoints.cs | M3 done | service ConnectBank, step-up `bank.connect` declared on it (renewing is the same service with the connection it replaces) |
| POST | `/api/bank/connect/finish` | Banks/BankEndpoints.cs | M3 done | service FinishBankConnection; the callback page `/bank/callback` posts it from a form (the page changes nothing by being opened) |
| GET | `/api/bank/connections` | Banks/BankEndpoints.cs | M3 done | folded into ReadBanks (connections, bank accounts and the last runs, one trip) |
| GET | `/api/bank/connections/{id:guid}` | Banks/BankEndpoints.cs | M3 done | folded into ReadBankChoice (the choice of accounts) and ReadBanks |
| PUT | `/api/bank/connections/{id:guid}/accounts` | Banks/BankEndpoints.cs | M3 done | service ChooseBankAccounts (page `/settings/banks/choose/{id}`) |
| POST | `/api/bank/connections/{id:guid}/sync` | Banks/BankEndpoints.cs | M3 done | service StartBankRead: the read runs beside the request (`BankReads`), the page `/settings/banks/read/{job}` follows it live |
| GET | `/api/bank/connections/{id:guid}/runs` | Banks/BankEndpoints.cs | M3 done | service ReadBankRuns (page `/settings/banks/{id}/runs`; the last five are in ReadBanks) |
| POST | `/api/accounts/{id:guid}/refresh` | Banks/BankEndpoints.cs | M3 done | service StartBankRead for the account; page `/accounts/{id}/refresh` |
| DELETE | `/api/bank/connections/{id:guid}` | Banks/BankEndpoints.cs | M3 done | service RemoveBankConnection (its question is a page: `/settings/banks/{id}/remove`) |
| POST | `/api/bank/fints/connect` | Banks/FinTs/FinTsEndpoints.cs | M3 done | service ConnectFinTs, step-up `bank.key` declared on it |
| GET | `/api/bank/connections/{id:guid}/challenge` | Banks/FinTs/FinTsEndpoints.cs | M3 done | folded into ReadFinTsTan (page `/settings/banks/{id}/tan` and its live part) |
| POST | `/api/bank/connections/{id:guid}/tan` | Banks/FinTs/FinTsEndpoints.cs | M3 done | service SubmitFinTsTan |
| POST | `/api/bank/connections/{id:guid}/poll` | Banks/FinTs/FinTsEndpoints.cs | M3 done | service PollFinTs (the server asks the bank itself meanwhile, `ApprovalWaits`) |
| POST | `/api/bank/connections/{id:guid}/cancel` | Banks/FinTs/FinTsEndpoints.cs | M3 done | service CancelFinTs |
| PUT | `/api/bank/connections/{id:guid}/pin` | Banks/FinTs/FinTsEndpoints.cs | M3 done | service ChangeFinTsPin, step-up `bank.key` declared on it (page `/settings/banks/{id}/pin`) |
| GET | `/api/bookings` | Bookings/BookingEndpoints.cs | M1 done | service ReadBookings (two trips) |
| POST | `/api/bookings` | Bookings/BookingEndpoints.cs | M1 done | service CreateBooking (GuestMay Book) |
| PUT | `/api/bookings/{id:guid}` | Bookings/BookingEndpoints.cs | M1 done | service UpdateBooking |
| DELETE | `/api/bookings/{id:guid}` | Bookings/BookingEndpoints.cs | M1 done | service DeleteBooking |
| GET | `/api/bookings/{id:guid}` | Bookings/BookingEndpoints.cs | M1 done | service ReadBooking (GuestMay Read) |
| PUT | `/api/bookings/{id:guid}/lines` | Bookings/BookingEndpoints.cs | M1 done | service SetBookingLines (GuestMay Split) |
| PUT | `/api/bookings/{id:guid}/note` | Bookings/BookingEndpoints.cs | M1 done | service SetBookingNote (GuestMay Note) |
| PUT | `/api/bookings/{id:guid}/collections` | Bookings/BookingEndpoints.cs | M1 done | service SetBookingCollections |
| PUT | `/api/bookings/{id:guid}/transfer` | Bookings/BookingEndpoints.cs | M1 done | service MarkTransfer |
| PUT | `/api/bookings/{id:guid}/refund-of` | Bookings/BookingEndpoints.cs | M1 done | service SetRefundOf ; on the booking page (M1); the offers of refunds and transfers are M4 |
| GET | `/api/bookings/{id:guid}/refund-candidates` | Bookings/BookingEndpoints.cs | M1 done | service ReadRefundCandidates ; on the booking page (M1); the offers of refunds and transfers are M4 |
| POST | `/api/bookings/{id:guid}/refund-candidates/dismiss` | Bookings/BookingEndpoints.cs | M1 done | service DismissRefundCandidate ; on the booking page (M1); the offers of refunds and transfers are M4 |
| GET | `/api/budgets` | Budgets/BudgetEndpoints.cs | M5 |  |
| GET | `/api/budgets/{id:guid}` | Budgets/BudgetEndpoints.cs | M5 |  |
| POST | `/api/budgets` | Budgets/BudgetEndpoints.cs | M5 |  |
| PUT | `/api/budgets/{id:guid}` | Budgets/BudgetEndpoints.cs | M5 |  |
| DELETE | `/api/budgets/{id:guid}` | Budgets/BudgetEndpoints.cs | M5 |  |
| POST | `/api/budgets/suggest` | Budgets/BudgetEndpoints.cs | M5 |  |
| GET | `/api/budgets/{id:guid}/bookings` | Budgets/BudgetEndpoints.cs | M5 |  |
| GET | `/api/categories` | Categories/CategoryEndpoints.cs | M4 done | service CRUD: ReadCategories, SeedCategories, CreateCategory, UpdateCategory, DeleteCategory ; /categories |
| POST | `/api/categories` | Categories/CategoryEndpoints.cs | M4 done | service CRUD: ReadCategories, SeedCategories, CreateCategory, UpdateCategory, DeleteCategory ; /categories |
| PUT | `/api/categories/{id:guid}` | Categories/CategoryEndpoints.cs | M4 done | service CRUD: ReadCategories, SeedCategories, CreateCategory, UpdateCategory, DeleteCategory ; /categories |
| DELETE | `/api/categories/{id:guid}` | Categories/CategoryEndpoints.cs | M4 done | service CRUD: ReadCategories, SeedCategories, CreateCategory, UpdateCategory, DeleteCategory ; /categories |
| POST | `/api/categories/{id:guid}/merge` | Categories/CategoryEndpoints.cs | M4 done | service MergeCategory ; /categories/{id}/merge |
| POST | `/api/categories/{id:guid}/move` | Categories/CategoryEndpoints.cs | M4 done | service MoveCategory ; "Nach oben/unten" on /categories/{id} |
| GET | `/api/rules` | Categories/CategoryEndpoints.cs | M4 done | service ReadRules, CreateRule, UpdateRule, DeleteRule, SetRuleEnabled ; /rules |
| POST | `/api/rules` | Categories/CategoryEndpoints.cs | M4 done | service ReadRules, CreateRule, UpdateRule, DeleteRule, SetRuleEnabled ; /rules |
| PUT | `/api/rules/{id:guid}` | Categories/CategoryEndpoints.cs | M4 done | service ReadRules, CreateRule, UpdateRule, DeleteRule, SetRuleEnabled ; /rules |
| DELETE | `/api/rules/{id:guid}` | Categories/CategoryEndpoints.cs | M4 done | service ReadRules, CreateRule, UpdateRule, DeleteRule, SetRuleEnabled ; /rules |
| POST | `/api/rules/{id:guid}/move` | Categories/CategoryEndpoints.cs | M4 done | service MoveRule ; /rules/{id} |
| POST | `/api/rules/preview` | Categories/CategoryEndpoints.cs | M4 done | service PreviewRule (Execute: scan lock) ; /rules/preview ("Vorschau") |
| POST | `/api/rules/reapply` | Categories/CategoryEndpoints.cs | M4 done | service StartReapply (job of the registry) ; /rules/reapply and /rules/reapply/{job} |
| PUT | `/api/bookings/{id:guid}/category` | Categories/CategoryEndpoints.cs | M4 done | service SetBookingCategory (M7) |
| GET | `/api/bookings/{id:guid}/learn-preview` | Categories/CategoryEndpoints.cs | M4 done | service ReadLearnPreview |
| POST | `/api/bookings/bulk` | Categories/CategoryEndpoints.cs | M4 done | service BulkOrder (Op.Write) ; NoteBookings and DeleteBookings are M2 |
| GET | `/api/collections` | Collections/CollectionEndpoints.cs | M4 done | service ReadCollections, CreateCollection, UpdateCollection, DeleteCollection, ChangeCollectionMembers ; /collections/* |
| POST | `/api/collections` | Collections/CollectionEndpoints.cs | M4 done | service ReadCollections, CreateCollection, UpdateCollection, DeleteCollection, ChangeCollectionMembers ; /collections/* |
| GET | `/api/collections/{id:guid}` | Collections/CollectionEndpoints.cs | M4 done | service ReadCollections, CreateCollection, UpdateCollection, DeleteCollection, ChangeCollectionMembers ; /collections/* |
| PUT | `/api/collections/{id:guid}` | Collections/CollectionEndpoints.cs | M4 done | service ReadCollections, CreateCollection, UpdateCollection, DeleteCollection, ChangeCollectionMembers ; /collections/* |
| DELETE | `/api/collections/{id:guid}` | Collections/CollectionEndpoints.cs | M4 done | service ReadCollections, CreateCollection, UpdateCollection, DeleteCollection, ChangeCollectionMembers ; /collections/* |
| POST | `/api/collections/{id:guid}/bookings` | Collections/CollectionEndpoints.cs | M4 done | service ReadCollections, CreateCollection, UpdateCollection, DeleteCollection, ChangeCollectionMembers ; /collections/* |
| POST | `/api/collections/{id:guid}/bookings/remove` | Collections/CollectionEndpoints.cs | M4 done | service ReadCollections, CreateCollection, UpdateCollection, DeleteCollection, ChangeCollectionMembers ; /collections/* |
| GET | `/api/contracts` | Contracts/ContractEndpoints.cs | M5 |  |
| GET | `/api/contracts/summary` | Contracts/ContractEndpoints.cs | M5 |  |
| GET | `/api/contracts/{id:guid}` | Contracts/ContractEndpoints.cs | M5 |  |
| POST | `/api/contracts` | Contracts/ContractEndpoints.cs | M5 |  |
| PUT | `/api/contracts/{id:guid}` | Contracts/ContractEndpoints.cs | M5 |  |
| DELETE | `/api/contracts/{id:guid}` | Contracts/ContractEndpoints.cs | M5 |  |
| GET | `/api/contracts/proposals` | Contracts/ContractEndpoints.cs | M5 |  |
| POST | `/api/contracts/proposals/accept` | Contracts/ContractEndpoints.cs | M5 |  |
| POST | `/api/contracts/proposals/dismiss` | Contracts/ContractEndpoints.cs | M5 |  |
| POST | `/api/contracts/merge` | Contracts/ContractEndpoints.cs | M5 |  |
| GET | `/api/contracts/price-changes` | Contracts/ContractEndpoints.cs | M5 |  |
| POST | `/api/contracts/price-changes/{id:guid}/confirm` | Contracts/ContractEndpoints.cs | M5 |  |
| POST | `/api/contracts/price-changes/{id:guid}/ignore` | Contracts/ContractEndpoints.cs | M5 |  |
| PUT | `/api/bookings/{id:guid}/contract` | Contracts/ContractEndpoints.cs | M5 |  |
| GET | `/api/depots` | Depot/DepotEndpoints.cs | M6 |  |
| GET | `/api/depots/{accountId:guid}` | Depot/DepotEndpoints.cs | M6 |  |
| GET | `/api/depots/{accountId:guid}/trades` | Depot/DepotEndpoints.cs | M6 |  |
| POST | `/api/depots/{accountId:guid}/trades` | Depot/DepotEndpoints.cs | M6 |  |
| PUT | `/api/depots/{accountId:guid}/trades/{id:guid}` | Depot/DepotEndpoints.cs | M6 |  |
| DELETE | `/api/depots/{accountId:guid}/trades/{id:guid}` | Depot/DepotEndpoints.cs | M6 |  |
| GET | `/api/depots/{accountId:guid}/proposals` | Depot/DepotEndpoints.cs | M6 |  |
| POST | `/api/depots/{accountId:guid}/proposals/accept` | Depot/DepotEndpoints.cs | M6 |  |
| POST | `/api/depots/{accountId:guid}/proposals/dismiss` | Depot/DepotEndpoints.cs | M6 |  |
| GET | `/api/depots/{accountId:guid}/performance` | Depot/DepotEndpoints.cs | M6 |  |
| GET | `/api/securities` | Depot/DepotEndpoints.cs | M6 |  |
| PUT | `/api/securities/{id:guid}` | Depot/DepotEndpoints.cs | M6 |  |
| DELETE | `/api/securities/{id:guid}` | Depot/DepotEndpoints.cs | M6 |  |
| POST | `/api/securities/{id:guid}/prices` | Depot/DepotEndpoints.cs | M6 |  |
| POST | `/api/depots/prices/refresh` | Depot/DepotEndpoints.cs | M6 |  |
| GET | `/api/bookings/ahead` | Expected/ExpectedEndpoints.cs | M5 | the expected future in Buchungen |
| GET | `/api/export/info` | Export/ExportEndpoints.cs | M2 done | service ReadExportInfo (Op.Read, one trip) |
| POST | `/api/export` | Export/ExportEndpoints.cs | M2 done | service StartExport (`StepUp: "export"`, a job; the file is offered once at `GET /settings/data/export/{id}/file`) |
| POST | `/api/export/import/plan` | Export/ExportEndpoints.cs | M2 done | service StartRestoreCheck (`StepUp: "export.import"`, a job) |
| POST | `/api/export/import/apply` | Export/ExportEndpoints.cs | M2 done | service StartRestoreApply (`StepUp: "export.import"`, a job; the same file again with the digest) |
| GET | `/api/forecast` | Forecast/ForecastEndpoints.cs | M5 |  |
| GET | `/api/forecast/day` | Forecast/ForecastEndpoints.cs | M5 |  |
| GET | `/api/hints` | Hints/HintEndpoints.cs | M7 | the start page (M7) |
| POST | `/api/hints/dismiss` | Hints/HintEndpoints.cs | M7 | the start page (M7) |
| GET | `/api/imports` | Imports/ImportEndpoints.cs | M2 done | service ReadImportRuns (Op.Read) |
| POST | `/api/imports` | Imports/ImportEndpoints.cs | M2 done | service StartImportUpload (a job; the CSV waits for its columns in memory) |
| PUT | `/api/imports/{id:guid}/accounts` | Imports/ImportEndpoints.cs | M2 done | service StartImportMap (a job) |
| GET | `/api/imports/{id:guid}/rows` | Imports/ImportEndpoints.cs | M2 done | service ReadImportRows (paged, cursor) |
| POST | `/api/imports/{id:guid}/apply` | Imports/ImportEndpoints.cs | M2 done | service StartImportApply (a job, the digest of each run) |
| POST | `/api/imports/{id:guid}/rollback` | Imports/ImportEndpoints.cs | M2 done | service StartImportRollback (a job) |
| GET | `/api/jobs/{id:guid}` | Jobs/JobEndpoints.cs | M2 done | service ReadJob (the live part `/jobs/panel` is the page's view of it) |
| GET | `/api/loans` | Loans/LoanEndpoints.cs | M6 |  |
| GET | `/api/loans/{id:guid}` | Loans/LoanEndpoints.cs | M6 |  |
| POST | `/api/loans` | Loans/LoanEndpoints.cs | M6 |  |
| PUT | `/api/loans/{id:guid}` | Loans/LoanEndpoints.cs | M6 |  |
| DELETE | `/api/loans/{id:guid}` | Loans/LoanEndpoints.cs | M6 |  |
| POST | `/api/loans/{id:guid}/balances` | Loans/LoanEndpoints.cs | M6 |  |
| GET | `/api/loans/{id:guid}/schedule` | Loans/LoanEndpoints.cs | M6 |  |
| POST | `/api/loans/{id:guid}/contract` | Loans/LoanEndpoints.cs | M6 |  |
| GET | `/api/merchants` | Merchants/MerchantEndpoints.cs | M4 done | service ReadMerchants, ReadMerchant, ReadMerchantProposals, ReadCommonCounterparties (Op.Read); Create/Update/Delete/Merge/Spelling/Proposal (Execute: Assigner); SetMerchantPicture, RemoveMerchantPicture (Op.Write); FetchMerchantPicture (Execute: network) ; /merchants/*; the picture bytes stay at GET /api/merchants/{id}/picture (PictureEndpoint) |
| GET | `/api/merchants/proposals` | Merchants/MerchantEndpoints.cs | M4 done | service ReadMerchants, ReadMerchant, ReadMerchantProposals, ReadCommonCounterparties (Op.Read); Create/Update/Delete/Merge/Spelling/Proposal (Execute: Assigner); SetMerchantPicture, RemoveMerchantPicture (Op.Write); FetchMerchantPicture (Execute: network) ; /merchants/*; the picture bytes stay at GET /api/merchants/{id}/picture (PictureEndpoint) |
| POST | `/api/merchants` | Merchants/MerchantEndpoints.cs | M4 done | service ReadMerchants, ReadMerchant, ReadMerchantProposals, ReadCommonCounterparties (Op.Read); Create/Update/Delete/Merge/Spelling/Proposal (Execute: Assigner); SetMerchantPicture, RemoveMerchantPicture (Op.Write); FetchMerchantPicture (Execute: network) ; /merchants/*; the picture bytes stay at GET /api/merchants/{id}/picture (PictureEndpoint) |
| GET | `/api/merchants/{id:guid}` | Merchants/MerchantEndpoints.cs | M4 done | service ReadMerchants, ReadMerchant, ReadMerchantProposals, ReadCommonCounterparties (Op.Read); Create/Update/Delete/Merge/Spelling/Proposal (Execute: Assigner); SetMerchantPicture, RemoveMerchantPicture (Op.Write); FetchMerchantPicture (Execute: network) ; /merchants/*; the picture bytes stay at GET /api/merchants/{id}/picture (PictureEndpoint) |
| PUT | `/api/merchants/{id:guid}` | Merchants/MerchantEndpoints.cs | M4 done | service ReadMerchants, ReadMerchant, ReadMerchantProposals, ReadCommonCounterparties (Op.Read); Create/Update/Delete/Merge/Spelling/Proposal (Execute: Assigner); SetMerchantPicture, RemoveMerchantPicture (Op.Write); FetchMerchantPicture (Execute: network) ; /merchants/*; the picture bytes stay at GET /api/merchants/{id}/picture (PictureEndpoint) |
| DELETE | `/api/merchants/{id:guid}` | Merchants/MerchantEndpoints.cs | M4 done | service ReadMerchants, ReadMerchant, ReadMerchantProposals, ReadCommonCounterparties (Op.Read); Create/Update/Delete/Merge/Spelling/Proposal (Execute: Assigner); SetMerchantPicture, RemoveMerchantPicture (Op.Write); FetchMerchantPicture (Execute: network) ; /merchants/*; the picture bytes stay at GET /api/merchants/{id}/picture (PictureEndpoint) |
| POST | `/api/merchants/{id:guid}/merge` | Merchants/MerchantEndpoints.cs | M4 done | service ReadMerchants, ReadMerchant, ReadMerchantProposals, ReadCommonCounterparties (Op.Read); Create/Update/Delete/Merge/Spelling/Proposal (Execute: Assigner); SetMerchantPicture, RemoveMerchantPicture (Op.Write); FetchMerchantPicture (Execute: network) ; /merchants/*; the picture bytes stay at GET /api/merchants/{id}/picture (PictureEndpoint) |
| POST | `/api/merchants/{id:guid}/spellings` | Merchants/MerchantEndpoints.cs | M4 done | service ReadMerchants, ReadMerchant, ReadMerchantProposals, ReadCommonCounterparties (Op.Read); Create/Update/Delete/Merge/Spelling/Proposal (Execute: Assigner); SetMerchantPicture, RemoveMerchantPicture (Op.Write); FetchMerchantPicture (Execute: network) ; /merchants/*; the picture bytes stay at GET /api/merchants/{id}/picture (PictureEndpoint) |
| DELETE | `/api/merchants/{id:guid}/spellings` | Merchants/MerchantEndpoints.cs | M4 done | service ReadMerchants, ReadMerchant, ReadMerchantProposals, ReadCommonCounterparties (Op.Read); Create/Update/Delete/Merge/Spelling/Proposal (Execute: Assigner); SetMerchantPicture, RemoveMerchantPicture (Op.Write); FetchMerchantPicture (Execute: network) ; /merchants/*; the picture bytes stay at GET /api/merchants/{id}/picture (PictureEndpoint) |
| POST | `/api/merchants/{id:guid}/proposals` | Merchants/MerchantEndpoints.cs | M4 done | service ReadMerchants, ReadMerchant, ReadMerchantProposals, ReadCommonCounterparties (Op.Read); Create/Update/Delete/Merge/Spelling/Proposal (Execute: Assigner); SetMerchantPicture, RemoveMerchantPicture (Op.Write); FetchMerchantPicture (Execute: network) ; /merchants/*; the picture bytes stay at GET /api/merchants/{id}/picture (PictureEndpoint) |
| GET | `/api/merchants/{id:guid}/picture` | Merchants/MerchantEndpoints.cs | M4 done | service ReadMerchants, ReadMerchant, ReadMerchantProposals, ReadCommonCounterparties (Op.Read); Create/Update/Delete/Merge/Spelling/Proposal (Execute: Assigner); SetMerchantPicture, RemoveMerchantPicture (Op.Write); FetchMerchantPicture (Execute: network) ; /merchants/*; the picture bytes stay at GET /api/merchants/{id}/picture (PictureEndpoint) |
| PUT | `/api/merchants/{id:guid}/picture` | Merchants/MerchantEndpoints.cs | M4 done | service ReadMerchants, ReadMerchant, ReadMerchantProposals, ReadCommonCounterparties (Op.Read); Create/Update/Delete/Merge/Spelling/Proposal (Execute: Assigner); SetMerchantPicture, RemoveMerchantPicture (Op.Write); FetchMerchantPicture (Execute: network) ; /merchants/*; the picture bytes stay at GET /api/merchants/{id}/picture (PictureEndpoint) |
| DELETE | `/api/merchants/{id:guid}/picture` | Merchants/MerchantEndpoints.cs | M4 done | service ReadMerchants, ReadMerchant, ReadMerchantProposals, ReadCommonCounterparties (Op.Read); Create/Update/Delete/Merge/Spelling/Proposal (Execute: Assigner); SetMerchantPicture, RemoveMerchantPicture (Op.Write); FetchMerchantPicture (Execute: network) ; /merchants/*; the picture bytes stay at GET /api/merchants/{id}/picture (PictureEndpoint) |
| POST | `/api/merchants/{id:guid}/picture/fetch` | Merchants/MerchantEndpoints.cs | M4 done | service ReadMerchants, ReadMerchant, ReadMerchantProposals, ReadCommonCounterparties (Op.Read); Create/Update/Delete/Merge/Spelling/Proposal (Execute: Assigner); SetMerchantPicture, RemoveMerchantPicture (Op.Write); FetchMerchantPicture (Execute: network) ; /merchants/*; the picture bytes stay at GET /api/merchants/{id}/picture (PictureEndpoint) |
| GET | `/api/rates/status` | Rates/RateEndpoints.cs | M6 |  |
| GET | `/api/rates` | Rates/RateEndpoints.cs | M6 |  |
| GET | `/api/accounts/{id:guid}/shares` | Shares/ShareEndpoints.cs | M7 |  |
| POST | `/api/accounts/{id:guid}/shares` | Shares/ShareEndpoints.cs | M7 | asks for a proof today (AUTH-15): `StepUp:` on the service, decision 10 |
| PUT | `/api/accounts/{id:guid}/shares/{personId:guid}` | Shares/ShareEndpoints.cs | M7 | asks for a proof today (AUTH-15): `StepUp:` on the service, decision 10 |
| DELETE | `/api/accounts/{id:guid}/shares/{personId:guid}` | Shares/ShareEndpoints.cs | M7 |  |
| GET | `/api/shares` | Shares/ShareEndpoints.cs | M7 |  |
| GET | `/api/shares/incoming` | Shares/ShareEndpoints.cs | M7 |  |
| GET | `/api/shares/categories` | Shares/ShareEndpoints.cs | M7 |  |
| GET | `/api/shares/merchants` | Shares/ShareEndpoints.cs | M7 |  |
| POST | `/api/shares/{accountId:guid}/accept` | Shares/ShareEndpoints.cs | M7 |  |
| DELETE | `/api/shares/{accountId:guid}/mine` | Shares/ShareEndpoints.cs | M7 |  |
| GET | `/api/start` | Start/StartEndpoints.cs | M7 | the start page (M7) |
| GET | `/api/tax/settings` | Tax/TaxEndpoints.cs | M6 |  |
| PUT | `/api/tax/settings` | Tax/TaxEndpoints.cs | M6 |  |
| GET | `/api/tax/catalog` | Tax/TaxEndpoints.cs | M6 |  |
| GET | `/api/tax/years/{year:int}` | Tax/TaxEndpoints.cs | M6 |  |
| GET | `/api/tax/candidates` | Tax/TaxEndpoints.cs | M6 |  |
| POST | `/api/tax/years/{year:int}/analyse` | Tax/TaxEndpoints.cs | M6 |  |
| PUT | `/api/tax/candidates/{id:guid}` | Tax/TaxEndpoints.cs | M6 |  |
| POST | `/api/tax/candidates` | Tax/TaxEndpoints.cs | M6 |  |
| POST | `/api/tax/candidates/bulk` | Tax/TaxEndpoints.cs | M6 |  |
| GET | `/api/tax/mappings` | Tax/TaxEndpoints.cs | M6 |  |
| DELETE | `/api/tax/mappings/{id:guid}` | Tax/TaxEndpoints.cs | M6 |  |
| POST | `/api/tax/years/{year:int}/export` | Tax/TaxEndpoints.cs | M6 | asks for a proof today (AUTH-15): `StepUp:` on the service, decision 10 |
| DELETE | `/api/tax/data` | Tax/TaxEndpoints.cs | M6 | asks for a proof today (AUTH-15): `StepUp:` on the service, decision 10 |
| GET | `/api/transfers/candidates` | Transfers/TransferEndpoints.cs | M4 done | service ReadTransferOffers ; /bookings/transfers |
| POST | `/api/transfers/link` | Transfers/TransferEndpoints.cs | M4 done | service LinkTransfer ; /bookings/transfers |
| POST | `/api/transfers/unlink` | Transfers/TransferEndpoints.cs | M4 done | service UnlinkTransfer |
| POST | `/api/transfers/detect` | Transfers/TransferEndpoints.cs | M4 done | service DetectTransfers (Execute) |
| GET | `/api/transfers/rules` | Transfers/TransferEndpoints.cs | M4 done | service ReadRules / DeleteTransferMemory ; /rules |
| DELETE | `/api/transfers/rules/{id:guid}` | Transfers/TransferEndpoints.cs | M4 done | service ReadRules / DeleteTransferMemory ; /rules |
| GET | `/api/assets` | Wealth/AssetEndpoints.cs | M6 |  |
| GET | `/api/assets/{id:guid}` | Wealth/AssetEndpoints.cs | M6 |  |
| POST | `/api/assets` | Wealth/AssetEndpoints.cs | M6 |  |
| PUT | `/api/assets/{id:guid}` | Wealth/AssetEndpoints.cs | M6 |  |
| DELETE | `/api/assets/{id:guid}` | Wealth/AssetEndpoints.cs | M6 |  |
| POST | `/api/assets/{id:guid}/valuations` | Wealth/AssetEndpoints.cs | M6 |  |
| DELETE | `/api/assets/{id:guid}/valuations/{valuationId:guid}` | Wealth/AssetEndpoints.cs | M6 |  |
| PUT | `/api/assets/{id:guid}/debts` | Wealth/AssetEndpoints.cs | M6 |  |
| GET | `/api/wealth` | Wealth/WealthEndpoints.cs | M6 |  |
| GET | `/api/wealth/history` | Wealth/WealthEndpoints.cs | M6 |  |

Count per step: M1 25, M2 11, M3 20, M4 43, M5 24, M6 49, M7 13 (together 185).

## Pages (32): the step of each

| Address of 0.x | Address of 1.0 (M0: the placeholder, `Pages/Moving/MovingPages.cs`) | Step | What |
|---|---|---|---|
| `/` | `/` | M7 | Start with the editor |
| `/accounts` | `/accounts` | M1 done | Konten (`AccountsPage`; forms `/accounts/new`, `/{id}/edit`, `/{id}/balance`, `/{id}/delete`, `/groups/new`, `/groups/{id}`, `/{id}/refresh` as the entry M3 fills) |
| `/bookings` | `/bookings` | M1 done | the day list (`BookingsPage`, part `/bookings/days`, filter `/bookings/filter`, bulk `/bookings/bulk` and its pages, the booking `/bookings/{id}` with its pages, `/bookings/new`) |
| `/bookings/review` | `/bookings/review` | M4 done | Ordnen: what needs a look (suggestions, uncategorised) |
| `/bookings/transfers` | `/bookings/transfers` | M4 done | transfers and refunds offered, "Keine Umbuchung" |
| `/bookings/f/:filter` | `/bookings/f/{filter}` | M1 done | redirects to the list with the filter as its query and "like in the analysis" |
| `/bookings/:accountId` | `/accounts/{id:guid}` | M1 done | the list of one account is the page of the account (the owner's decision); `/bookings/{id}` is the booking, so the address of 0.x could not stay |
| `/categories` | `/categories` | M4 |  |
| `/rules` | `/rules` | M4 | with reapply and its progress |
| `/merchants` | `/merchants` | M4 |  |
| `/collections` | `/collections` | M4 |  |
| `/collections/:id` | `/collections/{id:guid}` | M4 |  |
| `/contracts` | `/contracts` | M5 |  |
| `/contracts/:id` | `/contracts/{id:guid}` | M5 | a page of its own (DIALOG-01) |
| `/wealth` | `/wealth` | M6 |  |
| `/forecast` | `/forecast` | M5 |  |
| `/forecast/:q` | `/forecast/{q}` | M5 | the query of the forecast is the address' query |
| `/tax` | `/tax` | M6 | Analyse › Steuern |
| `/tax/:year` | `/tax/{year:int}` | M6 |  |
| `/tax/:year/print` | `/tax/{year:int}/print` | M6 | print view |
| `/analysis` | `/analysis` | M6 | Analyse › Auswertung |
| `/analysis/:q` | `/analysis/{q}` | M6 |  |
| `/budgets` | `/budgets` | M5 |  |
| `/budgets/:id` | `/budgets/{id:guid}` | M5 | a page of its own (DIALOG-01) |
| `/settings` | `/settings` | M2 done | the index with Daten and Import and the appearance card of the base; every later step adds its card |
| `/settings/sharing` | `/settings/sharing` | M7 | Teilen |
| `/settings/banks` | `/settings/banks` | M3 done | the connections, the application, the switch, the installation's settings (`SettingsBanksPage`); the way there: `/profile`, `/profile/delete`, `/connect`, `/fints`, `/{id}/renew`, `/{id}/remove`, `/{id}/pin`, `/{id}/tan`, `/{id}/runs`, `/{id}/refresh`, `/read/{job}`; the callback page is `/bank/callback` |
| `/settings/banks/choose/:chooseId` | `/settings/banks/choose/{chooseId:guid}` | M3 done | choice of the accounts |
| `/settings/data` | `/settings/data` | M2 done | export (page, job page, the file at `/settings/data/export/{id}/file`) and restore (`/settings/data/restore`) |
| `/settings/tax` | `/settings/tax` | M6 | Einstellungen › Steuern |
| `/settings/import` | `/settings/import` | M2 done | the file and "Bisher"; the upload is `/settings/import/{id}` (columns, accounts, dry run, apply), the rollback `/settings/import/runs/{id}/rollback` |
| `/settings/import/:accountId` | `/settings/import/{accountId:guid}` | M2 done | `/settings/import?account={id}` (the id of a page of the upload is the upload's) |

## Texts: the renamed keys (the mapping note)

The key of a Texts file is lower case: a key of 0.x in camel case became snake case (`account.currencyHint` is `account.currency_hint`), a dot stays a dot. The old scripts that used the old names are gone with the 0.x frontend (M0), so nothing of the code reads an old name any more; a page of M1 to M7 uses the new name. The list is what the script renamed (a key that was lower case already is not in it).

- `account.currencyHint` -> `account.currency_hint`
- `account.deleteText` -> `account.delete_text`
- `account.deleteTitle` -> `account.delete_title`
- `account.ibanHint` -> `account.iban_hint`
- `account.ibanKept` -> `account.iban_kept`
- `account.inNetWorth` -> `account.in_net_worth`
- `account.inNetWorthHint` -> `account.in_net_worth_hint`
- `accounts.enterBalance` -> `accounts.enter_balance`
- `accounts.groupMore` -> `accounts.group_more`
- `analysis.accountsFilter` -> `analysis.accounts_filter`
- `analysis.byCategory` -> `analysis.by_category`
- `analysis.byMerchant` -> `analysis.by_merchant`
- `analysis.byMonth` -> `analysis.by_month`
- `analysis.noCategory` -> `analysis.no_category`
- `analysis.noMerchant` -> `analysis.no_merchant`
- `analysis.otherMerchants` -> `analysis.other_merchants`
- `analysis.periodLabel` -> `analysis.period_label`
- `analysis.sameDays` -> `analysis.same_days`
- `analysis.setAside` -> `analysis.set_aside`
- `analysis.untilToday` -> `analysis.until_today`
- `asset.addValue` -> `asset.add_value`
- `asset.deleteText` -> `asset.delete_text`
- `asset.deleteTitle` -> `asset.delete_title`
- `asset.fact.areaM2` -> `asset.fact.area_m2`
- `asset.fact.builtYear` -> `asset.fact.built_year`
- `asset.fact.dueOn` -> `asset.fact.due_on`
- `asset.fact.payoutOn` -> `asset.fact.payout_on`
- `asset.fact.weightGrams` -> `asset.fact.weight_grams`
- `asset.firstValue` -> `asset.first_value`
- `asset.firstValueHint` -> `asset.first_value_hint`
- `asset.historyLabel` -> `asset.history_label`
- `asset.inNetWorth` -> `asset.in_net_worth`
- `asset.loansHint` -> `asset.loans_hint`
- `asset.newValue` -> `asset.new_value`
- `asset.noValue` -> `asset.no_value`
- `asset.noValueShort` -> `asset.no_value_short`
- `asset.shareHint` -> `asset.share_hint`
- `asset.valueDeleteText` -> `asset.value_delete_text`
- `asset.valueDeleteTitle` -> `asset.value_delete_title`
- `asset.valueDeleted` -> `asset.value_deleted`
- `asset.valueSaved` -> `asset.value_saved`
- `asset.valuedAt` -> `asset.valued_at`
- `asset.valuedOn` -> `asset.valued_on`
- `asset.valuedOnHint` -> `asset.valued_on_hint`
- `balance.amountHint` -> `balance.amount_hint`
- `bank.callback.failedTitle` -> `bank.callback.failed_title`
- `bank.callback.noAccounts` -> `bank.callback.no_accounts`
- `bank.callback.signIn` -> `bank.callback.sign_in`
- `banks.action.newTan` -> `banks.action.new_tan`
- `banks.app.keyFile` -> `banks.app.key_file`
- `banks.app.keyHint` -> `banks.app.key_hint`
- `banks.app.redirectMissing` -> `banks.app.redirect_missing`
- `banks.app.removeText` -> `banks.app.remove_text`
- `banks.app.removeTitle` -> `banks.app.remove_title`
- `banks.app.stepsTitle` -> `banks.app.steps_title`
- `banks.empty.noApp` -> `banks.empty.no_app`
- `banks.endsIn.one` -> `banks.ends_in.one`
- `banks.endsIn.other` -> `banks.ends_in.other`
- `banks.endsToday` -> `banks.ends_today`
- `banks.fints.mediumHint` -> `banks.fints.medium_hint`
- `banks.fints.pinSaved` -> `banks.fints.pin_saved`
- `banks.fints.pinText` -> `banks.fints.pin_text`
- `banks.fints.pinTitle` -> `banks.fints.pin_title`
- `banks.fintsShort` -> `banks.fints_short`
- `banks.lastRead` -> `banks.last_read`
- `banks.neverRead` -> `banks.never_read`
- `banks.refreshAccount` -> `banks.refresh_account`
- `banks.refreshOf` -> `banks.refresh_of`
- `banks.refreshedNone` -> `banks.refreshed_none`
- `banks.refreshedPartial` -> `banks.refreshed_partial`
- `banks.removeText` -> `banks.remove_text`
- `banks.removeTitle` -> `banks.remove_title`
- `banks.validUntil` -> `banks.valid_until`
- `booking.addToCollection` -> `booking.add_to_collection`
- `booking.amountHint` -> `booking.amount_hint`
- `booking.budgetMark` -> `booking.budget_mark`
- `booking.budgetOf` -> `booking.budget_of`
- `booking.byHand` -> `booking.by_hand`
- `booking.confirmCategory` -> `booking.confirm_category`
- `booking.contractAuto` -> `booking.contract_auto`
- `booking.contractAutoNone` -> `booking.contract_auto_none`
- `booking.contractLabel` -> `booking.contract_label`
- `booking.contractMark` -> `booking.contract_mark`
- `booking.contractNone` -> `booking.contract_none`
- `booking.countsToward` -> `booking.counts_toward`
- `booking.deleteGoneText` -> `booking.delete_gone_text`
- `booking.deleteText` -> `booking.delete_text`
- `booking.deleteTitle` -> `booking.delete_title`
- `booking.fromBank` -> `booking.from_bank`
- `booking.fromFile` -> `booking.from_file`
- `booking.goneHint` -> `booking.gone_hint`
- `booking.guessHint` -> `booking.guess_hint`
- `booking.ignoreHint` -> `booking.ignore_hint`
- `booking.inCollection` -> `booking.in_collection`
- `booking.inCollections.one` -> `booking.in_collections.one`
- `booking.inCollections.other` -> `booking.in_collections.other`
- `booking.incomeMark` -> `booking.income_mark`
- `booking.learnMore.one` -> `booking.learn_more.one`
- `booking.learnMore.other` -> `booking.learn_more.other`
- `booking.learnNone` -> `booking.learn_none`
- `booking.noCollections` -> `booking.no_collections`
- `booking.noName` -> `booking.no_name`
- `booking.refundLabel` -> `booking.refund_label`
- `booking.refundLinked` -> `booking.refund_linked`
- `booking.refundNo` -> `booking.refund_no`
- `booking.refundOf` -> `booking.refund_of`
- `booking.refundOffer` -> `booking.refund_offer`
- `booking.refundPick` -> `booking.refund_pick`
- `booking.refundUnlink` -> `booking.refund_unlink`
- `booking.refundedBy` -> `booking.refunded_by`
- `booking.splitAdd` -> `booking.split_add`
- `booking.splitAmount` -> `booking.split_amount`
- `booking.splitEdit` -> `booking.split_edit`
- `booking.splitLabel` -> `booking.split_label`
- `booking.splitNote` -> `booking.split_note`
- `booking.splitRemove` -> `booking.split_remove`
- `booking.splitRemoved` -> `booking.split_removed`
- `booking.splitRest` -> `booking.split_rest`
- `booking.splitSave` -> `booking.split_save`
- `booking.splitSaved` -> `booking.split_saved`
- `booking.splitStart` -> `booking.split_start`
- `booking.transferLabel` -> `booking.transfer_label`
- `booking.valueDay` -> `booking.value_day`
- `bookings.expectedBalance` -> `bookings.expected_balance`
- `bookings.expectedWord` -> `bookings.expected_word`
- `bookings.noDay` -> `bookings.no_day`
- `budget.anchorHint` -> `budget.anchor_hint`
- `budget.carryFrom` -> `budget.carry_from`
- `budget.carryIn` -> `budget.carry_in`
- `budget.carryStart` -> `budget.carry_start`
- `budget.carryStart.first` -> `budget.carry_start.first`
- `budget.carryStart.from_date` -> `budget.carry_start.from_date`
- `budget.carryStart.this_period` -> `budget.carry_start.this_period`
- `budget.deleteText` -> `budget.delete_text`
- `budget.deleteTitle` -> `budget.delete_title`
- `budget.endsOn` -> `budget.ends_on`
- `budget.firstDay` -> `budget.first_day`
- `budget.newShort` -> `budget.new_short`
- `budget.payDay` -> `budget.pay_day`
- `budget.sparkLabel` -> `budget.spark_label`
- `budget.startsOn` -> `budget.starts_on`
- `budget.suggestFailed` -> `budget.suggest_failed`
- `budget.suggestNone` -> `budget.suggest_none`
- `budget.suggestUsed` -> `budget.suggest_used`
- `budgets.noneHere` -> `budgets.none_here`
- `bulk.noCollections` -> `bulk.no_collections`
- `bulk.toCollection` -> `bulk.to_collection`
- `categories.hideArchived` -> `categories.hide_archived`
- `categories.noChildren` -> `categories.no_children`
- `categories.showArchived` -> `categories.show_archived`
- `category.addChild` -> `category.add_child`
- `category.archivedDone` -> `category.archived_done`
- `category.archivedMark` -> `category.archived_mark`
- `category.colorHint` -> `category.color_hint`
- `category.deleteText` -> `category.delete_text`
- `category.deleteTitle` -> `category.delete_title`
- `category.inUse` -> `category.in_use`
- `category.mergeInto` -> `category.merge_into`
- `category.mergeText` -> `category.merge_text`
- `category.mergeTitle` -> `category.merge_title`
- `category.newShort` -> `category.new_short`
- `choice.colorLabel` -> `choice.color_label`
- `choice.noColor` -> `choice.no_color`
- `choice.noSymbol` -> `choice.no_symbol`
- `choice.symbolLabel` -> `choice.symbol_label`
- `collection.addBookings` -> `collection.add_bookings`
- `collection.addPicked` -> `collection.add_picked`
- `collection.deleteText` -> `collection.delete_text`
- `collection.deleteTitle` -> `collection.delete_title`
- `collection.inReport` -> `collection.in_report`
- `collection.newShort` -> `collection.new_short`
- `collection.nothingToAdd` -> `collection.nothing_to_add`
- `collection.removeFrom` -> `collection.remove_from`
- `contract.absorbThis` -> `contract.absorb_this`
- `contract.anchorHint` -> `contract.anchor_hint`
- `contract.autoRenews` -> `contract.auto_renews`
- `contract.cancelBy` -> `contract.cancel_by`
- `contract.cancelByLine` -> `contract.cancel_by_line`
- `contract.cancelState` -> `contract.cancel_state`
- `contract.confirmedOn` -> `contract.confirmed_on`
- `contract.deleteText` -> `contract.delete_text`
- `contract.deleteTitle` -> `contract.delete_title`
- `contract.endsOn` -> `contract.ends_on`
- `contract.fixedHint` -> `contract.fixed_hint`
- `contract.keepThis` -> `contract.keep_this`
- `contract.matchText` -> `contract.match_text`
- `contract.matchTextHint` -> `contract.match_text_hint`
- `contract.mergeDo` -> `contract.merge_do`
- `contract.mergeHint` -> `contract.merge_hint`
- `contract.mergeMoves.one` -> `contract.merge_moves.one`
- `contract.mergeMoves.other` -> `contract.merge_moves.other`
- `contract.mergeText` -> `contract.merge_text`
- `contract.minTerm` -> `contract.min_term`
- `contract.newShort` -> `contract.new_short`
- `contract.noAccount` -> `contract.no_account`
- `contract.noneHere` -> `contract.none_here`
- `contract.notFixed` -> `contract.not_fixed`
- `contract.noticeUnit` -> `contract.notice_unit`
- `contract.perMonth` -> `contract.per_month`
- `contract.perYear` -> `contract.per_year`
- `contract.priceChange` -> `contract.price_change`
- `contract.priceChanges` -> `contract.price_changes`
- `contract.priceConfirmed` -> `contract.price_confirmed`
- `contract.priceIgnored` -> `contract.price_ignored`
- `contract.priceNo` -> `contract.price_no`
- `contract.priceYes` -> `contract.price_yes`
- `contract.proposalCount.one` -> `contract.proposal_count.one`
- `contract.proposalCount.other` -> `contract.proposal_count.other`
- `contract.proposalDismissed` -> `contract.proposal_dismissed`
- `contract.proposalNo` -> `contract.proposal_no`
- `contract.proposalPayments.one` -> `contract.proposal_payments.one`
- `contract.proposalPayments.other` -> `contract.proposal_payments.other`
- `contract.proposalYes` -> `contract.proposal_yes`
- `contract.sentOn` -> `contract.sent_on`
- `contract.sparkLabel` -> `contract.spark_label`
- `data.comingMore` -> `data.coming_more`
- `data.differsLine` -> `data.differs_line`
- `data.doneBanks` -> `data.done_banks`
- `data.doneTitle` -> `data.done_title`
- `data.exportConfirm` -> `data.export_confirm`
- `data.exportText` -> `data.export_text`
- `data.exportTitle` -> `data.export_title`
- `data.fileOf` -> `data.file_of`
- `data.importConfirm` -> `data.import_confirm`
- `data.lastExport` -> `data.last_export`
- `data.needsLine` -> `data.needs_line`
- `data.notIncluded` -> `data.not_included`
- `data.nothingNew` -> `data.nothing_new`
- `data.refusedLine` -> `data.refused_line`
- `data.restoreText` -> `data.restore_text`
- `data.restoreTitle` -> `data.restore_title`
- `data.toRules` -> `data.to_rules`
- `depot.acceptConfident` -> `depot.accept_confident`
- `depot.byHand` -> `depot.by_hand`
- `depot.enterPrice` -> `depot.enter_price`
- `depot.fromBooking` -> `depot.from_booking`
- `depot.noPositions` -> `depot.no_positions`
- `depot.noPrice` -> `depot.no_price`
- `depot.noTrades` -> `depot.no_trades`
- `depot.proposalCount.one` -> `depot.proposal_count.one`
- `depot.proposalCount.other` -> `depot.proposal_count.other`
- `depot.quantityNeeded` -> `depot.quantity_needed`
- `filter.allAccounts` -> `filter.all_accounts`
- `filter.anyCollection` -> `filter.any_collection`
- `filter.anyContract` -> `filter.any_contract`
- `filter.anyDirection` -> `filter.any_direction`
- `filter.anyMerchant` -> `filter.any_merchant`
- `filter.noFuture` -> `filter.no_future`
- `filter.noFutureHint` -> `filter.no_future_hint`
- `filter.pickCategories` -> `filter.pick_categories`
- `filter.reviewHint` -> `filter.review_hint`
- `forecast.accountsHint` -> `forecast.accounts_hint`
- `forecast.budgetShare` -> `forecast.budget_share`
- `forecast.edgeHigh` -> `forecast.edge_high`
- `forecast.edgeLow` -> `forecast.edge_low`
- `forecast.expectedNote` -> `forecast.expected_note`
- `forecast.noContracts` -> `forecast.no_contracts`
- `forecast.noMoves` -> `forecast.no_moves`
- `forecast.oncePayment` -> `forecast.once_payment`
- `forecast.onlyUpper` -> `forecast.only_upper`
- `forecast.plusYear` -> `forecast.plus_year`
- `forecast.skipContract` -> `forecast.skip_contract`
- `forecast.whatIf` -> `forecast.what_if`
- `forecast.whatIfHint` -> `forecast.what_if_hint`
- `forecast.whatMoves` -> `forecast.what_moves`
- `group.deleteText` -> `group.delete_text`
- `group.deleteTitle` -> `group.delete_title`
- `import.chooseAccount` -> `import.choose_account`
- `import.count.probablySame` -> `import.count.probably_same`
- `import.csvAccount` -> `import.csv_account`
- `import.csvAccountHint` -> `import.csv_account_hint`
- `import.csvNoAccount` -> `import.csv_no_account`
- `import.csvRecognised` -> `import.csv_recognised`
- `import.forAccount` -> `import.for_account`
- `import.newAccount` -> `import.new_account`
- `import.noneComing.text` -> `import.none_coming.text`
- `import.noneComing.title` -> `import.none_coming.title`
- `import.probablySame` -> `import.probably_same`
- `import.probablySameHint` -> `import.probably_same_hint`
- `import.rollbackText` -> `import.rollback_text`
- `import.rollbackTitle` -> `import.rollback_title`
- `import.rolledBack` -> `import.rolled_back`
- `import.rolledBackDone` -> `import.rolled_back_done`
- `import.runCounts` -> `import.run_counts`
- `import.runMore` -> `import.run_more`
- `import.seeDry` -> `import.see_dry`
- `import.whichAccount` -> `import.which_account`
- `loan.accountHint` -> `loan.account_hint`
- `loan.contractMade` -> `loan.contract_made`
- `loan.debtHint` -> `loan.debt_hint`
- `loan.debtOn` -> `loan.debt_on`
- `loan.deleteText` -> `loan.delete_text`
- `loan.deleteTitle` -> `loan.delete_title`
- `loan.endsHint` -> `loan.ends_hint`
- `loan.endsOn` -> `loan.ends_on`
- `loan.figureHint` -> `loan.figure_hint`
- `loan.figureNote` -> `loan.figure_note`
- `loan.figureSaved` -> `loan.figure_saved`
- `loan.firstPayment` -> `loan.first_payment`
- `loan.inNetWorth` -> `loan.in_net_worth`
- `loan.interestLeft` -> `loan.interest_left`
- `loan.makeContract` -> `loan.make_contract`
- `loan.newFigure` -> `loan.new_figure`
- `loan.noAccount` -> `loan.no_account`
- `loan.noDebt` -> `loan.no_debt`
- `loan.openContract` -> `loan.open_contract`
- `loan.paymentOf` -> `loan.payment_of`
- `loan.planHint` -> `loan.plan_hint`
- `loan.yearLine` -> `loan.year_line`
- `memory.deleteText` -> `memory.delete_text`
- `memory.deleteTitle` -> `memory.delete_title`
- `merchant.addSpelling` -> `merchant.add_spelling`
- `merchant.categoryHint` -> `merchant.category_hint`
- `merchant.changePicture` -> `merchant.change_picture`
- `merchant.deleteText` -> `merchant.delete_text`
- `merchant.deleteTitle` -> `merchant.delete_title`
- `merchant.editRecipient` -> `merchant.edit_recipient`
- `merchant.fetchGo` -> `merchant.fetch_go`
- `merchant.fetchHint` -> `merchant.fetch_hint`
- `merchant.fetchLogo` -> `merchant.fetch_logo`
- `merchant.fetchReplaces` -> `merchant.fetch_replaces`
- `merchant.firstSpelling` -> `merchant.first_spelling`
- `merchant.logoSaved` -> `merchant.logo_saved`
- `merchant.makeRecipient` -> `merchant.make_recipient`
- `merchant.mergeText` -> `merchant.merge_text`
- `merchant.mergeTitle` -> `merchant.merge_title`
- `merchant.noOther` -> `merchant.no_other`
- `merchant.pictureRemoved` -> `merchant.picture_removed`
- `merchant.pictureSaved` -> `merchant.picture_saved`
- `merchant.removePicture` -> `merchant.remove_picture`
- `merchant.symbolColor` -> `merchant.symbol_color`
- `merchant.websitePlaceholder` -> `merchant.website_placeholder`
- `merchants.commonCount.one` -> `merchants.common_count.one`
- `merchants.commonCount.other` -> `merchants.common_count.other`
- `merchants.newShort` -> `merchants.new_short`
- `rates.noneUsed` -> `rates.none_used`
- `rule.appliesTo` -> `rule.applies_to`
- `rule.deleteText` -> `rule.delete_text`
- `rule.deleteTitle` -> `rule.delete_title`
- `rule.ibanHint` -> `rule.iban_hint`
- `rule.ibanKept` -> `rule.iban_kept`
- `rule.ifAny` -> `rule.if_any`
- `rule.ifIban` -> `rule.if_iban`
- `rule.ifMerchant` -> `rule.if_merchant`
- `rule.markTransfer` -> `rule.mark_transfer`
- `rule.maxAmount` -> `rule.max_amount`
- `rule.minAmount` -> `rule.min_amount`
- `rule.moreRules` -> `rule.more_rules`
- `rule.newShort` -> `rule.new_short`
- `rule.noCategory` -> `rule.no_category`
- `rule.pickMerchant` -> `rule.pick_merchant`
- `rule.textHint` -> `rule.text_hint`
- `rule.thenMore` -> `rule.then_more`
- `rules.hideOff` -> `rules.hide_off`
- `rules.showOff` -> `rules.show_off`
- `settings.banksSub` -> `settings.banks_sub`
- `settings.categoriesSub` -> `settings.categories_sub`
- `settings.collectionsSub` -> `settings.collections_sub`
- `settings.dataSub` -> `settings.data_sub`
- `settings.importSub` -> `settings.import_sub`
- `settings.merchantsSub` -> `settings.merchants_sub`
- `settings.rulesSub` -> `settings.rules_sub`
- `settings.sharingSub` -> `settings.sharing_sub`
- `settings.taxSub` -> `settings.tax_sub`
- `share.byOwner` -> `share.by_owner`
- `share.byYou` -> `share.by_you`
- `share.editNote` -> `share.edit_note`
- `share.givenNone` -> `share.given_none`
- `share.howTo` -> `share.how_to`
- `share.invitedState` -> `share.invited_state`
- `share.invitesYou` -> `share.invites_you`
- `share.leaveText` -> `share.leave_text`
- `share.leaveTitle` -> `share.leave_title`
- `share.notCounted` -> `share.not_counted`
- `share.personHint` -> `share.person_hint`
- `share.readOnlyNote` -> `share.read_only_note`
- `share.receivedNone` -> `share.received_none`
- `share.removeOf` -> `share.remove_of`
- `share.removeText` -> `share.remove_text`
- `share.removeTitle` -> `share.remove_title`
- `share.sharedBy` -> `share.shared_by`
- `share.withMe` -> `share.with_me`
- `start.allHints` -> `start.all_hints`
- `start.budgetsFine` -> `start.budgets_fine`
- `start.cancelBy` -> `start.cancel_by`
- `start.checkSub` -> `start.check_sub`
- `start.hintDismissed` -> `start.hint_dismissed`
- `start.hintsIncomplete` -> `start.hints_incomplete`
- `start.partsIncomplete` -> `start.parts_incomplete`
- `start.sameDays` -> `start.same_days`
- `start.untilMonthEnd` -> `start.until_month_end`
- `tax.addManual` -> `tax.add_manual`
- `tax.allCodes` -> `tax.all_codes`
- `tax.byCode` -> `tax.by_code`
- `tax.confirmedCount` -> `tax.confirmed_count`
- `tax.dialog.learnHint` -> `tax.dialog.learn_hint`
- `tax.dialog.learnInclude` -> `tax.dialog.learn_include`
- `tax.dialog.openBooking` -> `tax.dialog.open_booking`
- `tax.dialog.percentHint` -> `tax.dialog.percent_hint`
- `tax.emptyList.text` -> `tax.empty_list.text`
- `tax.emptyList.title` -> `tax.empty_list.title`
- `tax.export.withSuggestions` -> `tax.export.with_suggestions`
- `tax.export.withSuggestionsHint` -> `tax.export.with_suggestions_hint`
- `tax.manual.searchHint` -> `tax.manual.search_hint`
- `tax.noName` -> `tax.no_name`
- `tax.onlyCode` -> `tax.only_code`
- `tax.settings.autoHint` -> `tax.settings.auto_hint`
- `tax.settings.deleteConfirm` -> `tax.settings.delete_confirm`
- `tax.settings.deleteText` -> `tax.settings.delete_text`
- `tax.settings.deleteTitle` -> `tax.settings.delete_title`
- `tax.settings.enabledHint` -> `tax.settings.enabled_hint`
- `tax.settings.isNot` -> `tax.settings.is_not`
- `tax.settings.isNotText` -> `tax.settings.is_not_text`
- `tax.settings.isText` -> `tax.settings.is_text`
- `tax.strongOf` -> `tax.strong_of`
- `tax.suggestedCount` -> `tax.suggested_count`
- `tax.toCheck` -> `tax.to_check`
- `trade.amountHint` -> `trade.amount_hint`
- `trade.deleteText` -> `trade.delete_text`
- `trade.deleteTitle` -> `trade.delete_title`
- `trade.isinHint` -> `trade.isin_hint`
- `trade.newSecurity` -> `trade.new_security`
- `trade.splitHint` -> `trade.split_hint`
- `wealth.addLoan` -> `wealth.add_loan`
- `wealth.addValue` -> `wealth.add_value`
- `wealth.assetsEmpty` -> `wealth.assets_empty`
- `wealth.chartEmpty` -> `wealth.chart_empty`
- `wealth.chartSummary` -> `wealth.chart_summary`
- `wealth.gapDay` -> `wealth.gap_day`
- `wealth.noBalance` -> `wealth.no_balance`
- `wealth.rangeLabel` -> `wealth.range_label`
- `wealth.startsOn` -> `wealth.starts_on`

(432 keys renamed.)

## Own colours, inline sizes and script tricks

| The script said | Place |
|---|---|
| Own colours: none | M0: nothing to do (COLOR-01: one variable) |
| Inline sizes and styles (9 hits) | each hit below is a file of the 0.x frontend that M0 removed; the decision for the page that replaces it is in the column |
| Script tricks (9 hits) | the same: removed with the file, rebuilt without script first (PAGE-01), script only where the page is live by nature |

Inline sizes and styles:

| File of 0.x | Line | Where it is decided |
|---|---|---|
| `feedback.js` | 104 | M2 done: the progress of a job is the base's `LiveRegion` and `Meter` (`Components/JobPanel.cs`); the one script of ours (`Pages/JobPanel.js`) reads the page again when the job is done and asks the part every three seconds, so a lost stream costs nothing |
| `lib.js` | 159 | M1: the account row's button for "refresh" is a link on the page (PAGE-01) |
| `wealth-chart.js` | 29 | M6: the wealth chart is the base's `Chart` (a gap, a band and a dashed future are checked there; if it lacks them the chart is a marked component of Finanzen, decision 12); the percentages of the tooltip are a class, never a style |
| `wealth-chart.js` | 52 | M6: the wealth chart is the base's `Chart` (a gap, a band and a dashed future are checked there; if it lacks them the chart is a marked component of Finanzen, decision 12); the percentages of the tooltip are a class, never a style |
| `wealth-chart.js` | 94 | M6: the wealth chart is the base's `Chart` (a gap, a band and a dashed future are checked there; if it lacks them the chart is a marked component of Finanzen, decision 12); the percentages of the tooltip are a class, never a style |
| `wealth-chart.js` | 98 | M6: the wealth chart is the base's `Chart` (a gap, a band and a dashed future are checked there; if it lacks them the chart is a marked component of Finanzen, decision 12); the percentages of the tooltip are a class, never a style |
| `wealth-chart.js` | 103 | M6: the wealth chart is the base's `Chart` (a gap, a band and a dashed future are checked there; if it lacks them the chart is a marked component of Finanzen, decision 12); the percentages of the tooltip are a class, never a style |
| `wealth-chart.js` | 110 | M6: the wealth chart is the base's `Chart` (a gap, a band and a dashed future are checked there; if it lacks them the chart is a marked component of Finanzen, decision 12); the percentages of the tooltip are a class, never a style |
| `wealth-chart.js` | 111 | M6: the wealth chart is the base's `Chart` (a gap, a band and a dashed future are checked there; if it lacks them the chart is a marked component of Finanzen, decision 12); the percentages of the tooltip are a class, never a style |

Script tricks:

| File of 0.x | Line | Where it is decided |
|---|---|---|
| `bank/dialogs.js` | 235 | M3 done: the poll of a bank approval is a live part (`LiveRegion`) with a plain refresh link |
| `feedback.js` | 126 | M2 done: the progress of a job is the base's `LiveRegion` and `Meter` (`Components/JobPanel.cs`); the one script of ours (`Pages/JobPanel.js`) reads the page again when the job is done and asks the part every three seconds, so a lost stream costs nothing |
| `pages/banks.js` | 17 | M3 done: a dialog after a dialog is a page after a page (DIALOG-01) |
| `pages/bookings.js` | 263 | M1/M4: the offers of transfers are a page of their own (`/bookings/transfers`) |
| `pages/budgets.js` | 155 | M5: a budget opens on its own address (`/budgets/{id}`) |
| `pages/collections.js` | 125 | M4: the search of the picker is the base's `CategoryPicker`/`Dropdown` with a form behind it |
| `pages/contracts.js` | 173 | M5: a contract opens on its own address |
| `pages/tax.js` | 122 | M6: the search of the tax list is a form (GET) with a debounce in the base's small script, if any |
| `rule-dialog.js` | 49 | M4: the preview of a rule while typing is a plain preview button first, a live part when it is quick enough |

## Tests that ask a 0.x address

| The script said | Place |
|---|---|
| `IsolationTests.cs`: 30 lines ask `/api/...` | M0: the tests stay as they are: the 0.x JSON endpoints are still mapped (decision 4), so all 1 286 tests are meaningful and green. Each step points its area's calls at services (a test host calls the service as a person) or pages and deletes the JSON it replaced; `ShareIsolationTests` is rebuilt around services in M7 (decision 9). |

What changed in the test host in M0 (the guard was not weakened): the first person is made with the store (a real password hash) instead of the 0.x `/api/setup/*` JSON; the 0.x JSON addresses of the settings (`/api/settings`, `/api/instance-settings`) are answered by the test host through the base's services of 1.0 (`SaveSettings`, `SaveInstallationSettings`), so the rules of the settings are still tested; `scripts/test.sh` sets `BASE_TEST_DB` as well as `FINANCE_TEST_DB`. Removed with the 0.x frontend: `FrontendTests`, `FeedbackGuardTests`, the callback page test of `BankFlowTests` (M3 writes the page's own), the page-list assertion of `TaxRulesTests` (M6 reads the catalogue directly); `ErrorTextTests` and `TaxRulesTests` read the `.txt` files now.

## What `check-app.sh` said

| Finding of the script | Place |
|---|---|
| OPS-02 docker-compose.yml is not minimal (the `command:` of the database) | M0: `-c jit=off` is `Options=-c jit=off` on the app's own connection (`FinanzenHost.Build`); the Compose file is the template's |
| CODE-07 `wwwroot/app.js`, `wwwroot/i18n`, `wwwroot/index.html` are leftovers of 0.x | M0: `wwwroot` is gone |
| hint DOC-04 README has no screenshot yet | M8 (the pictures come with the release, `dev/screenshots.sh`) |

## M5 (2026-12-03)

The 24 lines marked M5 above are services (`Service/PlanServices.cs`); their pages are `Pages/Plan/`. `/api/bookings/ahead` is `ReadAhead`, the future of Buchungen reads the same generator in the list's own two trips.
