# Plan: savings goals, a spending summary, and the AI switch (phase I, first part)

The owner's choices of 2026-12-12: the coach lives in the AI app; savings goals come to Finanzen; he wants Finanzen "mit MCP und allem" fast. The AI app (JulOS) calls Finanzen's services through the base's tool door (`POST /api/mcp/v1`, TOOL-01 to TOOL-06); every `[Tool]` service is already a tool. This slice adds what the AI app asked for. Money and access: high care. Every statement names the person (DATA-03); nothing of another person, no IBAN, no account number in any answer.

## 1. Savings goals

- **Table** `savings_goals` (next migration number): `id uuid`, `user_id` (the person, `on delete cascade`), `name text` (1 to 80 characters), `target numeric(18,2)` (> 0), `currency text` (the person's currency by default), `saved numeric(18,2)` (>= 0, typed by the person; no link to an account in this slice), `due date null`, `created_at`, `updated_at`. Index on `user_id`.
- **Services** (real `Op.Read` / `Op.Write`, permission Read/Write of the app, each statement with `user_id`):
  - `ReadSavingsGoals` `[Tool(Main = true)]`: the person's goals, newest first: id, name, target, saved, currency, due, percent (saved / target, rounded, capped at 100 for the bar but given exactly), and "per month needed" when `due` is set and in the future ((target − saved) / months left, at least 1 month).
  - `AddSavingsGoal` `[Tool]` (write: through the tool door it runs only behind the hub's approval, TOOL-03): name, target, optional due, optional saved. Never moves money.
  - `UpdateSavingsGoal` `[Tool]`: name, target, saved, due.
  - `DeleteSavingsGoal` `[NoTool]`: the person deletes on the page only. Use the base's bin with Undo (dev.71: `Bin` and `AddBinPurge`) if it fits a row of the app in one step; otherwise a plain confirmation page.
- **Pages** under Planung (next to Verträge, Budgets, Prognose, in the same capsule or sub navigation they use): `/goals` (a card per goal: name, `Meter` of saved/target, "1.240 € von 3.000 €", "bis März 2027 · 147 € im Monat" when due; an empty state with "+ Sparziel"), `/goals/new`, `/goals/{id}` (the form: name, target, saved, due; Delete). Forms are plain POST pages (no script needed). The page action "+ Sparziel" with `ActionBar.InHeadWide`.
- **Start page:** nothing in this slice.

## 2. Spending summary

- `ReadSpendingSummary` `[Tool(Main = true)]`, `Op.Read`, ONE statement: input `from`, `to` (at most 3 years apart; default the last 90 days), `group` = `category` | `weekday` | `month`, `direction` = `out` | `in` | `both` (default `out`). Counts only the person's counted bookings (the same rule as the `counted` filter of `ReadBookings`: no transfers, no ignored rows, no pending), of the person's own accounts only (no shared account of another person). Answer: groups `{key, label, sum, currency, count}` ordered by sum, at most 60 groups; sums per currency (never added across currencies).
- Weekday labels in the person's language; category label the category's name (an uncategorised group "Ohne Kategorie").

> **Moved to the base (2026-12-13):** the switch is the base's part since base 2.0.1-dev.4 (`AiToolsOffByDefault`, `/settings/ai-tools`, refusal `tools_off`). Finanzen's own gate (`AiService`, `ai_access`, `/settings/ai-access`) was removed; section 3 below is history.

## 3. The AI switch (off until the person turns it on)

- A per-person setting "KI darf meine Finanzen lesen" (default off), on a page under Einstellungen (`/settings/ai` or the settings group the app uses), one switch, a sentence what it means ("Die KI-App liest Buchungen, Budgets, Sparziele und Summen. Sie ändert nur nach deiner Bestätigung.").
- **When a call came through the tool door** (the request's caller has the tool door's way in; find how `RequestScope` / the caller tells it) **and the switch is off**, every `[Tool]` service answers the error code `ai_off` (the code the base will use, so the switch to the base part changes nothing for the AI) with the text "KI-Zugriff ist in Finanzen aus. Einschalten unter Einstellungen › KI." Not empty rows.
- **Where the check sits:** ONE place, not in each service. The base has no hook for an app to gate its tools (looked at: `ToolDoorOptions` has only limits). Build it as a stopgap in the app, marked `// stopgap (base: per-app tool switch, asked of the base chief 2026-12-12)`: the narrowest place that every `[Tool]` call of the app passes (for example a base `IServiceFilter` or the app's own wrapper if one exists; if there is truly no single place, check it in the base class or helper the app's services share and list every service that does not pass it). Calls from the person's own pages (session cookie) are never touched.
- Tests: with the switch off a tool call answers `ai_off` (the code the base will use, so the switch to the base part changes nothing for the AI); on, it answers; a page of the person works either way; another person's switch does not count.

## 4. "Not kept"

- When the base has a `Transient` mark for tool answers, mark the read tools of this slice with it. Until then nothing (note it in STATE.md).

## Checks and docs

- `scripts/test.sh` green; the new pages at 375 and 1440, light and dark (walkthrough with `scripts/walkthrough-pages.txt` extended by `/goals` and `/settings/ai`); `[Budget]` measured on the new pages.
- `Texts/tools.en.txt` describes the new tools for the model (what each returns, the limits).
- DECISIONS.md, CHANGELOG.md, PAGES.md (Sparziele under Planung), ARCHITECTURE.md (the tools and the switch).
