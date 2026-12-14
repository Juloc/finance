# Plan: the small faults (the owner's third priority of 2026-12-11)

What the chief saw on 2026-12-11 and what the walkthrough reports. Fix each in the app's own code and CSS (never in `base/`), one commit per fault, and leave the pages of Buchungen (`Pages/Bookings/`) and the start page (`Pages/Start/`) alone: other builders work there.

1. **Prognose:** the figures overlap (the numbers above or beside the chart run into each other at 375 px and on the tablet). They must wrap or stack, never overlap.
2. **Vermögen on a phone:** the page is wider than the window at 375 px. Find the element (the walkthrough's "wider than the window" column) and make it fit (`min-width: 0` in grids, wrapping, `overflow-wrap`).
3. **Konten:** the head of an account group (chevron, name, "3 Konten", the sum) is misaligned or cramped; it must read as one line on a PC and wrap cleanly on a phone, the sum at the right.
4. **An icon on every button in an action row** (the base's KIT rule; the walkthrough counts about 600 of these faults over all pages). Give each `LinkButton` / `Button` / `MenuItem` in an action row an `IconName` that fits (Ic.Plus for new, Ic.Edit, Ic.Trash, Ic.Check, Ic.Left for back, …); look up which icons exist in `base/` (Ic, Sym). Pages outside Bookings and Start only.
5. **Budgets:** the list moves while it loads (layout shift) and the part with the budget rows costs 4 trips; reserve the space of the part before it arrives, and make the part's read one trip if the service allows it (if it needs a change of a 0.x store, leave the trips and say so).
6. **Every other fault the walkthrough lists** on a page outside Bookings and Start (wider than the window, table scrolls the page, layout shift above 0.05, console errors, failed requests): fix what is small; list what is not small in the report.

Use the walkthrough of the base-71 branch (its pictures folder and `summary.md`, named in its report) as the list to start from, and run the walkthrough again at the end through devq. Done is: 0 overflow, 0 console errors, 0 failed requests, layout shift under 0.05 on the touched pages at 375, 820 and 1440, light and dark, with and without script.
