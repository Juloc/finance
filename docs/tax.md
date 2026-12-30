# Tax

Part of [ARCHITECTURE.md](ARCHITECTURE.md) (old section 20). Code: `src/Finance/Tax`. German rules by year; guidance, never advice, and nothing confirms by itself.

- A candidate is a booked, outgoing, not ignored, not transfer row (a split's lines each), found by: the person's own mappings (an "exclude" ends it), the category key, keywords on merchant, payee and purpose. Agreement of two, a receipt or a contract payment raises the score, capped at 0.95; below 0.40 nothing is shown.
- What a person confirmed or rejected is never changed by a later run; a mapping never changes it either. "Always like this" and "do not suggest again" are the person's choice.
- Eligible amount: amount times percent, rounded once per candidate; sums of rounded parts are not rounded again. Confirmed and suggested are never added together. Foreign amounts are converted at their booking's day.
- Made when the person asks for a year, and daily for the current and the previous year while the person has tax on. Switched off means gone from the menu and the job; the data stays until the person deletes it.
- Capital income of a year is read from what is recorded (dividends, interest, gains, taxes kept), each leading to its bookings or trades.
- Shared accounts: the candidates are the owner's; a guest has no tax page for them. Taxes read accounts that the spending views leave out, too.
- Export: a ZIP or CSV of the year; a text cell that starts with `=`, `+`, `-`, `@` is written with a `'` (`CsvCell.Safe`).
