# Plan: Buchungen open at today, the future folded, dense on a PC

The owner's order of 2026-12-11 (form): "Buchungen besser: öffnet bei heute, Zukunft eingeklappt; dichte Tabelle am PC". His remark of 2026-12-12 on a first drawing: use the newest base, no odd "+" button, proper padding; and "ich mag diese side details nicht" (relayed by the coordinator), so a booking opens on its own page, never in a side panel. Built on base 2.0.0-dev.71. The real pages are shown to the owner (375 and 1440 px, light and dark) before the branch goes into `dev`.

## 1. The future is one folded card above today

- On the first page (no `after`/`before` in the address) the future rows (`Ahead` and `Plan` of `BookingsView`) are no longer day cards above today. They go into ONE fold above the list: a `<details class="bk-future">`, closed when the page comes, so the page starts at today without script.
- **Summary (closed):** a chevron, "Kommt noch · {n} Buchungen" and under it the next two rows in one line ("Mo Streaming −11,99 € · Mi Fitness −29,90 €", cut with an ellipsis); at the right "bis {Monat Jahr}" of the last future day and, under it, "voraussichtlich {Betrag}" (the expected balance of the last future day; nothing when there is none). Dashed border, no fill, as the future looked before.
- **Open:** the future days as day cards (the same `BookingRows` look), the **nearest day first**, so it reads like a list of what comes. The "Later" link (`Newer`) stays at its end.
- Pages behind a cursor are unchanged (they have no future fold).
- `BookingsPage.js` no longer needs to scroll to today; remove the scroll. Keep the anchor `#today` for links.
- With no future rows there is no fold.
- Texts: `bookings.future.title` ("Kommt noch · {count} Buchungen" with plural), `bookings.future.until` ("bis {month}"), `bookings.future.expected` ("voraussichtlich {amount}"), de and en.

## 2. Dense on a PC (CSS only, no second markup)

- From 1100 px wide the day list is a table to the eye: **one white card for all days** (no gaps between day cards), the day head a thin band of 30 px (date at the left, the end-of-day balance at the right; today's band dark as now), each booking ONE line of about 40 px in fixed columns with CSS grid: check box (when choosing), mark 28 px, Empfänger (bold, ellipsis), Zweck (quiet, ellipsis), Kategorie chip, Konto (when the list shows accounts), Betrag (right, tabular numbers).
- The sub line of a row (purpose · account · marks) becomes the Zweck column; marks like "vorgemerkt" stay as quiet words after the purpose.
- Below 1100 px nothing changes (the day cards with two lines).
- The row's link stays `/bookings/{id}`, the booking's own page (no side panel).
- The CSS goes into the app's own stylesheet where the booking rows are styled now; no class of the base is renamed, only the app's look of its rows.

## 3. The "+" and the head on a PC

- Use what base dev.71 gives: `ActionBar.InHeadWide` for "+ Buchung", so on a PC it stands in the page head and there is no floating round button; on a phone the base's place above the pill.

## Tests and checks

- `BookingsPageTests` (or the existing tests of the list): the first page has the fold with the right count, the fold is closed, today's head is the first day card; a page with `after=` has no fold; a person without future rows has no fold.
- `[Budget]` of `/bookings` measured again (the fold may cost nothing extra: the same read).
- The walkthrough: `/bookings` and an account's list at 375 and 1440, light and dark, script on and off, 0 faults.

## Docs

- PAGES.md: the section "One timeline" now says the future is folded above today (the owner's order of 2026-12-11, replacing "the future is part of the list, not something to fold away") and the dense PC look.
- DECISIONS.md one line, CHANGELOG.
