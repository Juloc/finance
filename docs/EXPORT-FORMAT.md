# The export format (version 1)

Written by `POST /api/export`, read by `POST /api/export/import/plan` and `/apply` (ARCHITECTURE 18). One ZIP, never kept by the server. It is meant to be readable by a person with a ZIP tool and a text editor.

| Entry | What |
|---|---|
| `manifest.json` | `format` (`finanzen-export`), `version` (1), `app`, `appVersion`, `baseVersion`, `createdAt`, `reportCurrency`, `language`, `files` (`name`, `kind`, `rows`, `sha256` of the bytes in the file), `notExported` (codes with what they cover). Written **last**: a ZIP without it was cut short. |
| `data/<kind>.ndjson` | One JSON object per line, one file per kind, sorted by key, keys in a fixed order. Amounts are strings with the scale the database holds (`"-12.30"`), days `YYYY-MM-DD`, times UTC `YYYY-MM-DDTHH:MM:SS.ffffffZ`, booleans and whole numbers as JSON, `null` for none. |
| `history/import_runs.ndjson`, `history/audit.ndjson` | What happened. A record: a restore does not read it back. |
| `pictures/<merchant id>.<png|jpg|webp>` | The merchants' pictures, as they were kept; the row in `data/merchant_pictures.ndjson` names their SHA-256. |
| `csv/bookings.csv`, `csv/balances.csv` | For a spreadsheet: `;`, UTF-8 with a mark, a header in the person's language. Text cells that could be read as a formula start with `'`. Nothing reads these back. |
| `README.txt` | What is in it, in the person's language. |

**Kinds, in the order a restore needs them:** `settings`, `account_groups`, `accounts`, `balances`, `category_seeds`, `categories`, `merchants`, `merchant_spellings`, `merchant_dismissals`, `merchant_pictures`, `category_rules`, `transfer_rules`, `collections`, `contracts`, `bookings`, `booking_lines`, `booking_collections`, `booking_successors`, `refund_dismissals`, `contract_price_changes`, `contract_dismissals`, `budgets`, `budget_categories`, `budget_accounts`, `budget_merchants`, `budget_collections`, `loans`, `loan_balances`, `assets`, `asset_valuations`, `asset_debts`, `securities`, `security_prices`, `depot_trades`, `depot_snapshots`, `depot_snapshot_positions`, `depot_booking_dismissals`, `tax_candidates`, `tax_mappings`, `net_worth_parts`. The columns of each are the list `ExportKinds` in `src/Finance/Export/`; a column is the table's column of the same name.

**Not in the file, by code** (`notExported` in the manifest, with the tables and columns): `bank` (connections, bank accounts, callbacks, sync runs), `secret` (the bank profile's key), `raw` (the bank's raw rows and reports), `iban_token` (the HMAC tokens, bound to the installation's key; the last four characters stay), `runs` (what an import's rollback needs), `view_setting` (hidden hints, the tax assistant's two switches), `shares`, `person` (who booked on a shared account), `account` (password, sessions, devices), `derived` (exchange rates, the generated day).

**Reading it back:** a restore adds what is missing and never changes what exists; ids are kept; the file must be of this format and not a newer version; every file's hash must be the manifest's; a dry run comes first and an apply names its digest. See ARCHITECTURE 18.4 and 18.9.
