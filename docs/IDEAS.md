# Ideas

New ideas land here, not in code. One line each, with the date. The owner decides what moves into [SCOPE.md](SCOPE.md).

- 2026-11-27: Company fuel card, things bought for others and money paid back: how such bookings count (FullWorth chat "Beleg-Konzept"; the answer may belong to Belege, Finanzen or both).
- 2026-11-27: Paperless scans without a document type are not picked up by FullWorth's presets (they filter by type). Belege should not depend on the type alone.
- 2026-11-30: Real estate manager (FullWorth's rental units, leases, rental cashflows, improvements, energy certificates, documents, housing costs, the external valuation estimate), a wealth emergency fund, benchmarks and a watchlist, broker CSV and PDF imports, a Sankey and saved analyses, a pace line and reserve in the forecast, splitting a loan payment into interest and principal by the plan, a setting to hide start-page tiles (left out of milestones 5 and 6, ARCHITECTURE 15.8 and 16.7).
- 2026-11-30: A shared account in the guest's own analysis, net worth and forecast, with a switch per share (the owner's rules of "what counts" would have to be shown to the guest first; ARCHITECTURE 17.2).
- 2026-11-30: Copy an export into another person's account with new ids (ARCHITECTURE 18.4); an export as a spreadsheet with all kinds.
- 2026-11-30: "Mit Beleg" and "Ohne Beleg" filters in Buchungen, which need the link to be kept here (ARCHITECTURE 19.3).
- 2026-11-30: The tax assistant: AI refinement of unresolved candidates, a tax calculation of the capital income (Anlage KAP; the figures as recorded are on `/tax/{year}/capital`), a ZIP of receipts from Belege, earlier tax years (ARCHITECTURE 20).

- 2026-11-30 (the owner, after 1.0): Price history for valuables such as watches (market prices from a marketplace like Chrono24 by model and reference, e.g. a Rolex) and other assets, so a manual asset gets a value history instead of only typed valuations. Needs a source that allows it (an API or a partner feed, not scraping against the site's terms) and the same outbound rules as prices (ARCHITECTURE 15).
- 2026-12-04 (the owner): after 1.0 come FullWorth's real-estate extras, the depot extras (benchmark, watchlist, broker import) and the analysis extras (saved views, chart builder; the Sankey is built: Geldfluss).
- 2026-12-16: Advance notice of debits: a month, half a month, a week and a day before, including irregular ones (yearly, quarterly, uneven amounts). A warning when the account will not cover a coming debit, checked again whenever a booking or a pending booking arrives, so a debit that no longer fits is flagged at once. Delivered through the base notifications.
