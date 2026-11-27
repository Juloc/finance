# FullWorth finance inventory (as of main @ 070db14e, 0.90.0)

Method: NavigationCatalog.cs, Pages/*/Index.cshtml, wwwroot/pages/*, features/, components/, app/, locales/de.json, backend Map* routes. Read only. Behaviour is inferred from code + German strings; nothing was run. "Endpoints" are path stems as called from JS (/api/<stem>/...). No personal data.

## 1. Menu as it is

Sidebar (server-rendered from NavigationCatalog, mirrored in app/menu.js for "Mehr" sheet/harness). Bottom bar quick targets: dashboard, accounts, transactions, analytics.

| Group | Entry (label key) | Address | Scope |
|---|---|---|---|
| Overview | Start | `/` | finance |
| Overview | Insights ("Wichtig fuer dich") | `/insights` | finance |
| Overview | Coach | `/coach` | finance (AI) |
| Finances | Accounts | `/accounts` | finance |
| Finances | Transactions | `/transactions` | finance |
| Finances | Purchases | `/purchases` | goes elsewhere (Belege) |
| Finances | Receipts | `/receipts` | goes elsewhere (Belege) |
| Finances | Merchants | `/merchants` | finance |
| Finances | Collections | `/collections` | finance |
| Planning | Budgets | `/budgets` | finance |
| Planning | Contracts | `/contracts` | finance (incl. income schedules) |
| Planning | Compensation (Gehalt) | `/compensation` | goes elsewhere (Gehalt app) |
| Planning | Pension | `/pension` | goes elsewhere (Gehalt/other app) |
| Planning | Tax | `/tax` | goes elsewhere |
| Analysis | Analytics | `/analytics` | finance |
| Analysis | Net worth | `/networth` | finance (assets, liabilities, loans, depot, watchlist) |
| Administration | Categories | `/categories` | finance |
| Administration | Rules | `/rules` | finance |
| Administration | Notifications | `/notifications` | finance |
| Administration | Audit log | `/audit` | cross-cutting (read-only activity log) |
| Administration | Settings | `/settings` | mixed (see 2.19) |
| Administration | Admin (AdminOnly) | `/admin` | platform/instance, not Finanzen |

Sub-pages (no own menu entry, mark parent active):

| Address | Parent | Content |
|---|---|---|
| `/accounts/detail` (query-param id) | accounts | single account |
| `/settings/bank-connections` | settings | bank connections list |
| `/settings/import` | settings | generic transaction + investment import hub |
| `/settings/import/finanzguru/xlsx` | settings | Finanzguru XLSX import |
| `/settings/import/broker-pdf` | settings | broker PDF import |
| `/settings/intelligence` | settings | AI/admin console (brands, suggestions, jobs, budgets, credentials) |
| `/settings/security/passkeys` | settings | passkeys (auth, not finance) |
Redirects: `/settings/import/finanzguru` -> `.../xlsx`, `/intelligence` -> `/settings/intelligence`, `/compensation.html` -> `/compensation`. Tabs inside pages (transactions list/forecast, accounts groups mode, networth detail tabs) have no own address.

Shell-level (every page): topbar title, global search button, privacy ("Privatmodus") toggle, space name/currency badge, coach launcher + docked coach panel, action bar (primary action, extra actions, selection actions), toast. Not in the menu catalog: onboarding wizard, space switcher (inside page-context/shell).

## 2. Per page

Legend: Prefs = localStorage / server preference. Shared localStorage across pages: `finance.space`, `finance.language`, `finance.theme`, `finance.privacy.default`, `finance.navCollapsed`, `finance.navClosedGroups`, `finance.sidebar.width[.desktop|.tablet]`, `finance.mascot`.

### 2.1 Dashboard `/`
- Purpose: customizable widget overview.
- Shows: insights strip (top signals, link to /insights); grid of 8 widgets: net-worth (value, change badge, sparkline, assets/liabilities split, FX-incomplete note), available balance, accounts, income-expense (period bars, scrubber), budget-focus, upcoming (contracts/bills), recent-tx (8 wide), pension (to be moved out).
- Actions: edit mode (primary action) -> add widget (catalog), move up/down, remove, configure (title, width, period, chart type, row limit), reset to default, done. Drill-through click on widgets.
- Dialogs: widget catalog, widget config, confirm reset (about 3).
- Endpoints: preferences/dashboard (layout), wealth/history, analytics/overview, analytics/dashboard, analytics/budget-status, accounts, account-groups, transactions, pension/overview, insights.
- Prefs: server pref `dashboard` layout.
- Notes: pension widget carries its own hardcoded copy because locale has no pension keys; goes away with Gehalt split.

### 2.2 Insights `/insights`
- Purpose: list of detected financial signals ("Wichtig fuer dich").
- Shows: tabs Aktuell / Erledigt / Ausgeblendet; signal cards with impact, detected date, affected-area link. Signal types seen: spending shift, budget over/projected over, savings change, cashflow, data quality/incomplete, transfer candidate, contract payment account changed / continuity (with merge preview).
- Actions: mark read, dismiss, snooze (1/7/30 days), feedback (hilfreich / nicht relevant), restore, open affected area, accept merge preview.
- Endpoints: insights (list, {id}/read, /dismiss, /snooze, /feedback), contracts/merge-preview, contracts/merge-execute.
- Prefs: none. Also embedded as a block on dashboard (same feature module `features/insights.js`).

### 2.3 Coach `/coach`  (+ docked coach panel on every page)
- Purpose: AI chat about the user's money plus "Ausgaben-Review" (rate spending).
- Shows: hero/mascot, mode label ("Lokale Auswertung"), starter suggestions, page-context chip (what the page was showing), message thread with copy / edit-and-resend / follow-ups / context actions, model picker, review panel: summary, coverage, worth-it, good/bad, signals, list of recent transactions to rate.
- Actions: ask, stop answer, new chat, pick model (Automatisch or specific), rate a transaction (good/bad/worth-it, details, clear), refresh summary; "Coach fragen" from accounts/transactions/networth rows; dock: pin, resize (drag/swipe), open page, close.
- Endpoints: coach/conversations (+/{id}, /{id}/messages), coach/models, spending-reviews (summary, recent, transactions/{id}), transactions.
- Prefs: `finance.coach.model`, `finance.coach.dockWidth`, coach pinned + quick-access + draft keys, `finance.mascot`; Settings has "Coach-Sprechblase" and quick-access toggles.
- Notes: two UIs for one feature (page + dock, ~1000 lines page.js). Review feature is a separate concept bolted onto chat.

### 2.4 Accounts `/accounts`
- Purpose: all accounts grouped, with balances.
- Shows: search; groups (collapsible, drag-reorder), account rows (bank logo/identity icon, balance, "Manuell" tag, data-gap warning, data-as-of, depot value from holdings, FX-incomplete / balance-missing hints, unread marker), totals.
- Actions: add account (bank connect or manual: name, institute, currency, start balance), group CRUD (create/rename/delete, move account to group), per-account "..." dialog: details, ask coach, icon & look, move to group, rename, update balance (value, as-of, note), link as same account (dedupe, counts once) / unlink, delete. Depot account: depot dialog (value, positions, gain, price history & performance, add purchase/trade dialog with security, date, qty, price, fees).
- Dialogs: ~12 (add choice, manual account, balance, rename, group, move, link, look/icon picker, actions, depot, trade, confirms).
- Endpoints: accounts (+ /{id}/...), account-groups, account-experience, investments/portfolios, investments/securities, transactions/data-gaps, bank-connections, banking (connect).
- Prefs: `finance.groupsCollapsed`.
- Sub-page `/accounts/detail`: header, info rows (own name, original name, bank, IBAN/id, kind, group, connection), edit, back, balance history; data gaps list.
- Notes: presentation.js (account look/icons, group edit mode) is a layered "enhance" over page.js: decoration after render (rule-2 style duplication risk).

### 2.5 Transactions `/transactions`
- Purpose: booking list, search, edit, categorize, forecast.
- Shows: search box, filter button (+badge), day-bar with running account balance per day and "today" jump, infinite scroll list grouped by date (counterparty, purpose, category cell, account, amount, markers: pending / transfer / excluded / receipt linked / refund), transfer-candidate hint banner, forecast mode (future recurring bookings, infinite).
- Filter sheet: account, type (income/expense), category, collection, pending only, transfers only, excluded only, date range, amount.
- Actions: add booking (primary: amount, date, counterparty, category, note, account), quick category edit, detail dialog (status history, bank details, learn "always categorize like this" with scope, exclude from stats, mark as transfer + purpose, refund link to original expense, split into lines, view receipt, delete), transfer detection review + link/unlink, manual counter-account, multi-select bulk edit (category, collection, ...), add to collection, ask coach.
- Dialogs: ~18 (booking, detail, split, refund picker, transfer picker, transfer detect review, filter sheet, bulk edit, collection picker, category picker, learn-category, confirms).
- Endpoints: transactions (+ /{id}, forecast, data-gaps), transaction-bulk/apply, transfers (candidates, detect, rules), accounts, accounts/daily-balances, account-groups, categories, collections, contracts, merchants, category-intelligence/learn.
- Prefs: filter state kept in URL (txReplaceUrl); `finance.space`.
- Notes: largest finance page (1924 lines + 3 helper files). Receipt link/"viewReceipt" crosses into Belege.

### 2.6 Merchants `/merchants`
- Purpose: curated merchant list (names, aliases, logos).
- Shows: "probe" box (type a raw payee string -> normalized name + matched merchant), list of merchants with logo.
- Actions: add (primary), rename, add/remove alias, merge into another, "logo is wrong" (reject brand logo), delete.
- Endpoints: merchants (+/resolve), intelligence/brands/reject. Prefs: none.

### 2.7 Collections `/collections`
- Purpose: ad-hoc groups of bookings (trips, projects).
- Shows: status filter (all/active/completed/archived), search, list, detail pane with transactions.
- Actions: new (primary), edit, delete, add transactions (search + filter by account/category dialog), remove from collection, close detail.
- Endpoints: collections (+/{id}/...), transactions, categories, accounts. Prefs: none.

### 2.8 Budgets `/budgets`
- Purpose: category budgets with periods and rollover.
- Shows: summary (total budgeted / spent / remaining), budget list grouped by user-defined groups, per budget progress, projected end-of-period, carry-in, contributing bookings.
- Actions: new/edit/delete budget (name, category, amount, currency, period, anchor/start, end date, rollover/carry behavior and carry start), scope (multiple categories/subcategories, include children), suggestion from history, budget groups (create/rename/delete/assign).
- Dialogs: ~7. Endpoints: budgets, budget-scopes, budget-suggestions, budget-groups, analytics/budget-status, categories. Prefs: none.

### 2.9 Contracts `/contracts`
- Purpose: subscriptions/contracts plus recurring income.
- Shows: list (status active / cancellation planned / cancelled / archived, next due, amount, cycle), detected-suggestions block, price-changes block, cancellation deadlines, payment history trend, income schedules (detected + manual, in same page).
- Actions: new/edit contract (provider, kind, amount, cycle, account, category, start/end, minimum term, notice period, auto-renew, customer number, contact, notes), accept/ignore detected contract, accept/dismiss price change, manage cancellation (dates, sent/confirmed, letter), archive/reactivate, merge contracts (preview + execute) / unmerge, show archived, income schedules: detect/accept/dismiss/create/edit/stop.
- Dialogs: ~16. Endpoints: contracts (+ detection, detection/accept|dismiss, price-changes, price-changes/detect, cancellations, cancellation-deadlines, merge-preview, merge-execute), income-schedules (+ detection), accounts, categories, transactions, analytics/overview. Prefs: none.
- Notes: 2245-line page.js; contracts and income schedules in one file (two concepts).

### 2.10 Analytics `/analytics`
- Purpose: period report + custom chart builder.
- Shows: period selector (7d, month, quarter, year, 1y, 5y, all), income / expenses / net, monthly income-vs-expense chart, trend (wealth history), spending by category, top merchants, forecast preview (6 points, "estimate"), saved analyses.
- Builder: measure (spend/income/net/count) x dimension (month/category/merchant/none) x chart (bar/line/hbar/donut/sankey) + custom period; run, save, rename, delete saved analyses; Sankey view.
- Endpoints: analytics (overview, chart, categories, merchants, forecast, sankey), saved-analyses, net-worth/history, categories. Prefs: none.
- Notes: wealth trend served from `api/net-worth/history` here but `api/wealth/history` on dashboard/networth: two histories. Wealth-trend card sits on Analytics and Net worth.

### 2.11 Net worth `/networth`
- Purpose: wealth overview: assets, liabilities, investments, loans, projection.
- Shows: hero (net worth, trend chart with window 3/6/12/.../custom, booking-activity markers, FX-rate note), forecast/projection card (assumptions from monthly savings, growth), allocation donut + series, emergency fund card, investments/portfolios cards (positions, gain, price chart, allocation), watchlist, assets by kind (real estate, vehicles, other values), liabilities, loans block (below, same screen).
- Actions: add asset (primary; wizard by kind: real estate, vehicle, precious metal, collectible, receivable, business interest, insurance/pension, other), edit/delete/exclude asset, valuation history, liability CRUD (loan, mortgage, credit card, other), loans CRUD + amortization (payments, interest, principal, balance curve, payoff date), emergency-fund setup, forecast assumptions, watchlist add/edit/remove, depot detail dialogs (positions, trades, dividends, performance, settings, prices, bookings suggestions), security detail, export/backup dialogs (see 3).
- Real-estate detail dialog tabs: overview, property, costs, financing/debts, valuation history, rental (units, leases, cashflows, contracts), renovations/improvements, energy certificates, documents, external valuation estimate. Vehicle/metal/collectible/receivable/business/insurance detail dialogs with valuation, financing, history, activity tabs.
- Endpoints: wealth (overview, history, booking-activity, preview-basis), assets (+ valuations, cashflows, debts, documents, real-estate/*, recurring-contracts), liabilities, loans (+ amortization, payments, write-down), investments (portfolios, securities, watchlists, prices, benchmarks, trades, dividends, performance), market-data/securities, reconciliation/securities-bookings, preferences (wealth.window, wealth.projection, wealth.emergencyFund), accounts, account-groups, contracts, transactions, export (via wealth-portability).
- Prefs: server prefs wealth.window / wealth.projection / wealth.emergencyFund.
- Notes: largest scope (13 JS files, ~4k lines + 1126-line CSS). Specialized assets and real estate are bolted on by DOM injection (`injectTabs`, `enhanceRows`, dialog sniffing in real-estate.js), loans render as a second module on same page. Depot UI lives both on Accounts and Net worth (features/investment-performance.js shared).

### 2.12 Categories `/categories`
- Tree of categories (icon, colour, parent), show archived, grocery offer card (refine grocery categories from receipt items; touches Belege).
- Actions: new (primary), edit, archive/restore, merge into another (optionally delete source), arrange order (drag), category appearances (intelligence), grocery tree.
- Endpoints: categories (+ grocery-tree, language), category-merge, category-order, category-intelligence/category-appearances, purchases/items/refine-grocery-categories.

### 2.13 Rules `/rules`
- Categorization rules: list (priority, enabled, stop-further, mark-as-transfer), live preview "matches X of Y bookings".
- Actions: new/edit/delete, fields: field, comparison mode, pattern, direction, MCC, amount min/max, category, priority, enabled, more conditions; "Erneut anwenden" re-runs all rules on existing bookings (confirm).
- Endpoints: categorization-rules (+ /preview, /reapply), categories.

### 2.14 Notifications `/notifications`
- Push on/off for this device (state checks: unsupported/denied/stale/not configured), test notification, "show amounts in notifications", per-type toggles: new bookings, bank re-auth needed, bank sync error, contract due, budget near limit, budget forecast over limit, backup failed.
- Endpoints: preferences/notifications, push (test, subscribe). Notes: intro text says "fuer den MVP"; "E-Mail folgt spaeter" (email not built).

### 2.15 Audit `/audit`
- Read-only activity log: filters action, entity type, count; "load older". Endpoint: audit. Cross-cutting, arguably platform.

### 2.16 Settings `/settings` (hub)
- Blocks: appearance (language, theme, colour seed + presets + reset, logo mode, live preview), privacy default (start in private mode), coach bubble + quick access, layout reset; security (2FA, passkeys link, PIN lock), bank connections (Enable Banking status + manage), AI access (Codex/ChatGPT login, OpenAI API key, custom endpoint; test/remove), account (delete account with password), data (import hub link, merchants link, audit link, export, backup check), sharing (members, pending invites, invite by e-mail with role + per-account access viewer/owner, claim link copy, revoke, remove).
- Endpoints: fullworth-spaces (members, invites), intelligence/access (+ api-key, custom, test, codex login/model/models), banking (profile/status), export, import, auth (2FA, lock, delete). Prefs: language, theme, appearance seed, privacy default, coach bubble.
- Dialogs: ~6 + access/banking wizards. Mixed finance and platform concerns: only sharing, bank connections, AI access, export/import, merchants, audit are finance; appearance/security/account belong to the app shell/auth.

### 2.17 Bank connections `/settings/bank-connections`
- List of connections with status (provider status severity), sync history (last 10), raw responses viewer, connection report copy.
- Actions: add connection (wizard: institution search DE, auth method; Enable Banking redirect flow or ING FinTS with TAN dialog/pending TAN/selection), sync now, reconnect, disconnect, per-connection actions dialog. Provider profile register/verify/recheck (own Enable Banking key setup wizard).
- Endpoints: bank-connections (+ /{id}/sync-history), banking (connect, institutions, profile, profile/register/start|verify|recheck, provider-status/connect/start|complete, fints/connections, fints/ing/connect, status). Callbacks (Web host): `/connect/enable-banking/{callback,status-callback,setup-callback}`.
- Notes: 1149-line feature module also embedded in Accounts and Settings (3 entry points, same wizards).

### 2.18 Import hub `/settings/import`, `/settings/import/finanzguru/xlsx`, `/settings/import/broker-pdf`
- Hub: auto-detect file, then (a) transaction import (preset, file, detect, column mapping, preview, account mapping, category mapping, duplicate marking, row select, create categories, run rules, commit, history), (b) investment import (preset, portfolio or new, mapping, security mapping, type mapping, create securities, commit, reconciliation), (c) pointers to Finanzguru and broker PDF.
- Finanzguru XLSX: upload with safety notes, result, link imported accounts to target accounts, completeness hints, import history.
- Broker PDF: portfolio choice, detect (OCR fallback), preview, security matching, commit.
- Endpoints: import/detect, import/finanzguru/*, import-jobs (+upload), import-mapping (detect, upload, jobs), investment-import (detect, upload, history, jobs, pdf/detect, pdf/ocr-detect), categories, accounts, investments.
- Notes: three overlapping import flows (generic mapping, Finanzguru-specific, investments) with separate histories.

### 2.19 Intelligence console `/settings/intelligence` (sub-page, admin/AI ops)
- AI status, brand pack import/refresh, brand CDN lookup, metrics (provider, suggestions, failures, cost), AI settings (enabled, provider, credential, text/vision model, daily/monthly budget, allow user credentials, modules), suggestions list (accept/reject) with refresh, jobs list, credential form/list, provider smoke test, digests, runs, audit list.
- Endpoints: intelligence/* (41 backend routes), settings, suggestions/pending, jobs. Largely operator/admin: probably stays with platform, user-facing parts = category suggestions.

### 2.20 Not finance (list only)
| Page | Goes to |
|---|---|
| `/purchases` | Belege |
| `/receipts` | Belege (camera, scan, vision, stitching, imports) |
| `/compensation` (calculator, history, benchmarks, payslips, purchasing power, JobRad, housing, other income, negotiation, paperless finds) | Gehalt |
| `/pension` | Gehalt/other app |
| `/tax` | other app |
| `/admin` (users, providers, instance settings, vault) | platform |
| `/settings/security/passkeys`, login/2FA/PIN, account deletion | auth/shell |

## 3. Cross-page features

| Feature | Where | Notes |
|---|---|---|
| Global search | topbar button, dialog, 2+ chars, debounced 220 ms | searches transactions (server), accounts, categories, contracts, purchases, assets (client-side filter of full lists); purchases hits go to Belege |
| Quick-add | none global; primary action per page (booking, account, budget, contract, rule, collection, merchant, category, asset) | no cross-page quick-add |
| Privacy mode | topbar toggle, `finance.privacy.default`, masks amounts everywhere (`ctx.isPrivate`) | |
| Spaces / sharing | space name+currency in shell; Settings sharing block; budget/account sharing scope (viewer vs owner); `finance.space` | accounts shared per account with access level; "partial scope" hints in budgets |
| Notifications | push per device, 7 types, amounts toggle | no in-app inbox; insights act as in-app signal list |
| Insights | `/insights` + dashboard strip | 6 detector families |
| AI | coach (chat + dock + review), category suggestions via intelligence console, learn-category from transactions, grocery refinement, AI access setup (Codex / API key / custom), brand/logo catalog | |
| Export | Settings + Net worth dialogs: wealth-full JSON, snapshot JSON, CSV-zip, XLSX, wealth backup; backup validation dialog | purchases/tax export are separate |
| Import | see 2.18 | |
| Onboarding | first-login wizard (welcome -> category language -> AI access -> bank connect option), `api/onboarding/status|complete` | |
| Data completeness | FX-incomplete / missing-balance / Finanzguru gap markers on dashboard, analytics, networth, accounts | rule: missing FX never 1:1 |
| Bank connect | Accounts add flow, Settings, `/settings/bank-connections` (Enable Banking + ING FinTS) | |
| Dialog/form system | `components/form-dialog.js`, dialog.js, confirm.js, wizard.js, combobox, category-combobox, selection-list | |
| i18n | de + en locales; `finance.language` | |

## 4. Counts (approximate, from code)

| Metric | Count |
|---|---|
| Menu entries | 22 (16 finance incl. Audit + Settings, 5 goes elsewhere: Purchases, Receipts, Compensation, Pension, Tax; 1 Admin) |
| Finance menu entries | 16: Start, Insights, Coach, Accounts, Transactions, Merchants, Collections, Budgets, Contracts, Analytics, Net worth, Categories, Rules, Notifications, Audit, Settings |
| Finance sub-pages | 7 (account detail, bank connections, import, finanzguru xlsx, broker pdf, intelligence, passkeys*) |
| Razor pages total (cshtml) | 28 (22 menu + 6 sub-pages with own cshtml; Finanzguru/broker/import counted) |
| Dialog call sites (finance pages, ctx.dialog/createDialog/openFormDialog) | ~100 (accounts 12, transactions 18, contracts 16, networth 23+depot/performance 4+portability 2, budgets 7, merchants 5, collections 4, categories 3, rules 2, settings 6, dashboard 2, analytics 2) plus ~21 confirms |
| Distinct API families called by finance frontend | 47 (e.g. accounts, transactions, categories, budgets, contracts, wealth, assets, investments, ...) |
| Distinct endpoint paths (stems with one sub-segment) | ~93 |
| Backend routes in finance modules | Accounts 24, Analytics 24, BankConnections 26, Budgets 16, Categories 22, Coach 12, Collections 10, Contracts 27, FullWorthSpaces 10, Import 21, Intelligence 41, Loans 6, Merchants 8, Portfolio 121 (wealth, investments, assets, real estate), Transactions 20, Export 6, Reconciliation 3, Push 5, Preferences 2, Audit 1 = ~385 of the app's ~640 |
| Frontend size (finance pages) | page.js: networth 1840+~2.7k helpers, contracts 2245, transactions 1924+0.7k, coach 1004, analytics 917+sankey, accounts 692+167, budgets 669+144, dashboard 553 |

## 5. Half-built / duplicated / smells

1. Notifications: intro says "fuer den MVP", e-mail channel announced but absent; no in-app notification inbox (insights fill that role).
2. Two wealth histories: `api/net-worth/history` (analytics) and `api/wealth/history` (dashboard, networth).
3. Depot UI in two places (Accounts depot dialog, Net worth investments) over shared `investment-performance.js`; three bank-connect entry points over one 1149-line module.
4. Import: generic mapping import, Finanzguru-specific, investment import and broker PDF each with own history and status; legacy redirect `/settings/import/finanzguru`.
5. Settings hub mixes platform (appearance, security, account delete) with finance (sharing, bank, AI, import/export, merchants, audit).
6. Net worth: real estate and specialized assets attach via DOM injection into dialogs (rule-violating pattern worth dropping in rebuild); loans share the page with assets.
7. Contracts page also owns income schedules and price-change handling (2245 lines, three concepts).
8. Coach exists as page plus dock; spending-review (rating bookings) is a second feature inside the coach page.
9. Dashboard pension widget hard-coded copy; pension/tax/compensation leak into dashboard and search (purchases in global search).
10. Analytics: "sankey" chart type and endpoint were unreachable until #177; forecast on Analytics shows only 6 points while Net worth has a separate projection model, and Transactions has a third "forecast" mode (recurring future bookings).
11. Categories page contains a Belege-related "grocery offer" card (refines categories from receipt items).
12. Intelligence console is an operator page inside Settings; user-relevant parts (category suggestions, AI access) are split between it and Settings.
