# The export format (version 10)

Written by `POST /api/export`, read by `POST /api/export/import/plan` and `/apply` (ARCHITECTURE 18). One ZIP, never kept by the server. It is meant to be readable by a person with a ZIP tool and a text editor.

| Entry | What |
|---|---|
| `manifest.json` | `format` (`finanzen-export`), `version` (10), `app`, `appVersion`, `baseVersion`, `createdAt`, `reportCurrency`, `language`, `files` (`name`, `kind`, `rows`, `sha256` of the bytes in the file), `notExported` (codes with what they cover). Written **last**: a ZIP without it was cut short. |
| `data/<kind>.ndjson` | One JSON object per line, one file per kind, sorted by key, keys in a fixed order. Amounts are strings with the scale the database holds (`"-12.30"`): an optional minus, digits, a point and digits, nothing else (no currency sign, no grouping, no decimal comma, no trailing minus; a restore refuses such a line as `line_invalid`), days `YYYY-MM-DD`, times UTC `YYYY-MM-DDTHH:MM:SS.ffffffZ`, booleans and whole numbers as JSON, `null` for none. |
| `history/import_runs.ndjson`, `history/audit.ndjson` | What happened. A record: a restore does not read it back. |
| `pictures/<merchant id>.<png|jpg|webp>` | The merchants' pictures, as they were kept; the row in `data/merchant_pictures.ndjson` names their SHA-256. |
| `csv/bookings.csv`, `csv/balances.csv` | For a spreadsheet: `;`, UTF-8 with a mark, a header in the person's language. Text cells that could be read as a formula start with `'`. Nothing reads these back. |
| `README.txt` | What is in it, in the person's language. |

**Kinds, in the order a restore needs them:** `settings`, `account_groups`, `accounts`, `balances`, `category_seeds`, `categories`, `merchants`, `merchant_spellings`, `merchant_dismissals`, `merchant_pictures`, `category_rules`, `transfer_rules`, `collections`, `contracts`, `bookings`, `booking_lines`, `booking_collections`, `booking_successors`, `refund_dismissals`, `contract_price_changes`, `contract_aliases`, `contract_changes`, `contract_changes_ahead`, `planned_payments`, `transfer_plans`, `transfer_plan_parts`, `card_statements`, `card_statement_rows`, `contract_dismissals`, `hint_answers`, `budget_proposal_dismissals`, `savings_goals`, `budgets`, `budget_rests`, `budget_categories`, `budget_accounts`, `budget_merchants`, `budget_collections`, `loans`, `loan_balances`, `assets`, `asset_valuations`, `asset_debts`, `asset_contracts`, `securities`, `security_prices`, `depot_trades`, `depot_snapshots`, `depot_snapshot_positions`, `depot_snapshot_unassigned`, `depot_booking_dismissals`, `tax_candidates`, `tax_mappings`, `tax_settings`, `savings_goal_steps`, `net_worth_parts`. `transfer_dismissals` follows `refund_dismissals`. The columns of each are the list `ExportKinds` in `src/Finance/Export/`; a column is the table's column of the same name. An alias is restored by contract and provider (one provider can belong to two contracts).

**Not in the file, by code** (`notExported` in the manifest, with the tables and columns): `bank` (connections, bank accounts, callbacks, sync runs), `secret` (the bank profile's key), `raw` (the bank's raw rows and reports), `iban_token` (a whole IBAN that is kept, sealed: type it again or let the bank bring it; and the HMAC tokens, bound to the installation's key; the last four characters stay), `runs` (what an import's rollback needs), `undo` (what takes a merge of contracts back), `view_setting` (hidden hints), `shares`, `person` (who booked on a shared account), `account` (password, sessions, devices), `derived` (exchange rates, the generated day).

**Versions.** Version 2 added the kind `savings_goals`, version 3 `savings_goal_steps` (the course of a goal: what was saved from when), version 4 `hint_answers` (hints the person set to done or ignored), version 5 `contract_changes_ahead` and `planned_payments` (what a person knows of tomorrow: a contract's change on a day to come, a single payment), version 6 `card_statements` and `card_statement_rows` (what the statements of a credit card say beside their bookings; the instalment purchases, `card_plans`, are made from them again and are not in the file), version 7 `budget_rests` (which closed periods of a budget gave their rest to a savings goal), version 9 `asset_contracts` (the contracts of a property; 8 belongs to a branch that is not merged yet), version 10 `transfer_plans` and `transfer_plan_parts` (planned transfers; the targets come back with a plan that is new in the restore). An older file is read as it is (the steps to 10 change no line); a file of a newer version than this build reads is refused (`export.too_new`).

**Savings goals.** The steps of a goal come back only with a goal that is new in the restore. A new goal of a file without steps (version 1 or 2) gets one step: its saved figure at its `updated_at`.

**The sign of a goal.** `icon` is the symbol of a savings goal, or `null` for the piggy bank. A file from before it has no such field; it is read as `null`.

**Budgets.** `carry_cap` is the most a budget collects, `rest_goal_id` the savings goal its rest goes to and `rest_since` since when, each or `null`. A file from before them has no such fields; they are read as `null`.

**Proposed contracts.** `contract_dismissals.answer` says whether the proposal was `done` or `ignored`. A file from before it has no such field; every one is then `ignored`.

**Accounts.** `in_sum` says whether the account counts in the sum on top of Konten. A file from before it has no such field; the restore then takes the start value of the kind (true for `current`, `credit_card`, `cash` and `wallet`, else false). `in_free` (or `null` for the rule), `in_forecast`, `in_spending` and `kind_set` (the person set the kind) came later; without them a restore takes `null`, true, true and false.

**Contracts.** `renew_months` is by how many months a contract's term renews, or `null` for its payment rhythm. A file from before it has no such field; it is read as `null`.

**Lines that cannot be rows.** A line with a null in a column the table does not take empty, a number that is not in the form above, or a wrong shape is refused with `line_invalid` (counted, the rest is read). The lines of a split are amounts of their booking's currency (`money_invalid` for half cents).

**Transfers.** Two bookings of two accounts, one currency, amounts that cancel, share a `transfer_id`. A restore never leaves a lone leg: at the end of the bookings, every restored booking whose transfer is not exactly such a pair in the database (the partner is not in the file, was refused, is the same booking under another id, or the file names the transfer of other rows) loses the link; its transfer mark stays only where a person or a rule made it. It is counted as `needs_action: transfer_unlinked`, not as new, and bookings the person already had are never touched.

**Reading it back:** a restore adds what is missing and never changes what exists; ids are kept; the file must be of this format and not a newer version; every file's hash must be the manifest's; a dry run comes first and an apply names its digest. See ARCHITECTURE 18.4 and 18.9.
