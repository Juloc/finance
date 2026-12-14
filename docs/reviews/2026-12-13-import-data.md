# Review 2026-12-13: import, export, restore

Scope (read, nothing run): `src/Finance/Imports/` (all, with `Readers/`), `src/Finance/Export/` (all), `src/Finance/Service/ImportServices.cs`, `src/Finance/Service/DataServices.cs`, `src/Finance/Pages/Data/DataPages.cs`, `src/Finance/Pages/Import/ImportUploadPage.cs` (post and column step), `src/Finance/Money/ImportNumber.cs` and `ImportDate.cs` (the parsers the readers use), `docs/EXPORT-FORMAT.md`, ARCHITECTURE section 5. Not read: `src/Finance/Data/AccountData.cs`, `BookingData.cs`, `Pages/Import/ImportPages.cs` beyond its upload limits, the rest of `ImportUploadPage.cs` (markup of the dry run).

Result in short: no high finding. The owner is named in every statement I read (export, restore, import runs, rollback); a restore gives a row whose id belongs to another person a new id and checks every declared pointer against the person's own rows; the ZIP guards (end record first, entry count, unpacked size, ratio, declared size cap, names, hash of every part before reading) hold for both the export and the XLSX; XML is read with DTD prohibited. Export and restore both ask for the proof (`StepUp`), the download is bound to the person's own job. What is left are two medium findings and a list of low ones.

Nothing was started or run; every finding is from reading the code.

## Medium

### IMP-1: a restore brings back one leg of a transfer without its partner
- Where: `src/Finance/Export/ExportKinds.cs` (kind `bookings`, column `U("transfer_id")` has no parent and no check), `src/Finance/Export/ExportRestore.cs:450-453` (the value goes straight into `RestoredBooking`).
- Input or state: an export in which a booking is one leg of a transfer, restored into data where the other leg is not added by the same restore and does not carry that `transfer_id` any more: the person unlinked or deleted one leg since the export, or the partner row is refused (`missing_parent`) or counted as "differs" (same account and key under another id).
- Wrong result: the new booking is written with `is_transfer = true` and a `transfer_id` nobody else has. `ImportStore.cs:377-380` describes exactly this state as a fault (a leg "with no leg left" falls out of the counted rows). The restore says "new" and nothing warns.
- Also: the value is taken from the file as it is, so a crafted file can name any id. Every reader of `transfer_id` I saw in this area names the owner; readers outside this area were not checked.
- Severity: medium. Sure of the missing check: likely for the wrong result (I did not check whether a later job repairs a lone leg).

### IMP-2: the column step of a CSV has no limit on columns or cell length
- Where: `src/Finance/Imports/Readers/CsvReader.cs:44` (`Cells(records[0], separator)`), `src/Finance/Imports/ImportFlow.cs:64-68` (headers and ten whole records into `ColumnsDto`, kept in `ImportPending` for 15 minutes), `src/Finance/Pages/Import/ImportUploadPage.cs:176-181` (one select with seven choices per header).
- Input: a file of up to 20 MB that is not XLSX, CAMT or MT940 and whose first line is mostly separators (millions of empty header cells), or whose first records are megabytes long without a line break.
- Wrong result: the job builds a list of millions of strings and the page writes a select per column: with the heap ceiling of the image (192 MB, named in the code's own comments) the app runs out of memory, for every person. Only the row count (100 000) is limited; the other readers limit cells per row (200) and characters per cell.
- Severity: medium (any signed-in person with write permission; also an accident with a wrong file type, since everything unknown is read as CSV). Sure.

## Low

### IMP-3: a null in an id column ends the restore as "job failed" instead of a refused line
- Where: `src/Finance/Export/ExportRows.cs:131` (every column may be `null`), then `ExportRestore.cs:286` (`Guid.Parse(r[0]!)`), `:326` (rides-with pointer), `:416` (account and key of a booking), `:450-453` (`Number(...)!.Value`, `T(r, "first_seen_at")!.Value`, `V(r, "status")!`).
- Input: a damaged or hand-edited file with `"id": null`, or a booking with `"amount": null`, `"account_id": null`, `"first_seen_at": null`.
- Wrong result: an `ArgumentNullException` or `InvalidOperationException` that `RunAsync` does not catch; the job registry answers only "The job failed", without the kind, where the spec promises `line_invalid`. Nothing is written (the transaction rolls back). Sure.
- Same class: `ImportFlow.cs:146` `run.Keep.ToHashSet()` fails the same way when `ImportApplyIn` comes without `keep` (the page always sends it).

### IMP-4: amounts of a restore are read more loosely than the format says
- Where: `ExportRows.cs` `Number` (uses `ImportNumber.TryParse`), `ExportRestore.cs:250-256` (`Invalid`), `ExportKinds.cs` (`booking_lines.amount` is `N`, not `M`).
- Input: a file with `"amount": "1.234,56"`, `"12,30"`, `"12.30-"`, `"€ 5"`.
- Wrong result: the line passes the check ("nothing is guessed" in the doc comment is not true here). For a booking the parsed number is written (1234.56); for every other kind the text goes to the database's own cast, which fails and refuses the whole restore as `row_invalid`. The two paths disagree. And amounts that are not marked as money (lines of a split, loan balances, valuations) are never checked against the decimals of their currency: lines with half cents come in as long as they add up.
- Severity: low (only a file changed by hand). Sure.

### IMP-5: `docs/EXPORT-FORMAT.md` does not match the code (C-11)
- The list of kinds lacks `transfer_dismissals` (`ExportKinds.cs:90`) and `tax_settings` (`ExportKinds.cs:117`).
- The doc says the tax assistant's two switches are **not** exported (`view_setting`); the code exports and restores them as `tax_settings`, and `ExcludedTables` lists only `hint_dismissals` under that code. The manifest's `notExported` is therefore right and the doc wrong.
- Severity: low. Sure.

### IMP-6: MT940: a `:86:` after the closing balance is attached to the last booking
- Where: `src/Finance/Imports/Readers/Mt940Reader.cs:65`.
- Input: a statement whose last `:61:` has no `:86:` of its own, followed by `:62F:` and a `:86:` with information for the account owner.
- Wrong result: that text becomes purpose and counterparty of the last booking. Its content key then differs from the same booking in another statement, so it can come in a second time as "new".
- Severity: low (rare layout). Sure of the code path.

### IMP-7: slash dates are read day-first or month-first per row, silently
- Where: `src/Finance/Money/ImportDate.cs:21-24` (formats `dd/MM/yyyy` then `MM/dd/yyyy`), `:64` (`IsAmbiguousSlashDate` is called by nobody but its test).
- Input: a CSV with US dates. `04/03/2026` is read as 4 March, `04/13/2026` in the same file as 13 April.
- Wrong result: bookings on wrong days without any hint in the dry run; the helper that was written to say so is dead code.
- Severity: low (European product), sure.

### IMP-8: `0,123` as money is read as 123
- Where: `src/Finance/Money/ImportNumber.cs:92` (`leadingLooksGrouped` accepts a leading group `0`), used with `Grouping` by the CSV reader and Finanzguru's text cells.
- Input: an amount cell `0,500` or `0.250`.
- Wrong result: 500 or 250 instead of a refusal (or 0.5): a leading group of a number never is `0`. Wrong by a factor of 1000, shown as a normal row.
- Severity: low (three decimals are rare for money). Sure.

### IMP-9: CAMT dates with a zone are refused
- Where: `ImportDate.cs:40` (only `T` or a space cuts the day off), used by `CamtReader.Day`.
- Input: `<Dt>2026-01-02+01:00</Dt>` or `2026-01-02Z` (both valid `xs:date`).
- Wrong result: every entry is refused as `date_unreadable`, and a balance with such a date is no balance. Visible, nothing wrong is written.
- Severity: low. Sure of the code; how many banks write it: unsure.

### IMP-10: number cells of a workbook in float form are refused
- Where: `src/Finance/Imports/Readers/FinanzguruReader.cs:281` with `ImportFile.Money`.
- Input: a number cell stored as `19.989999999999998` or `1E-3` (both normal for OOXML).
- Wrong result: `amount_too_precise` or `amount_unreadable` for that row. Visible, nothing wrong is written.
- Severity: low. Unsure (depends on how the exporting app writes its number cells).

### IMP-11: "today" is the server's day, not the person's
- Where: `ImportFlow.cs:22`, `ImportStore.cs:66`, `DataPages.cs:132`, `ImportUploadPage.cs:42` (`time.GetLocalNow()`), against the doc comment of `Ingest.Plan` ("the day of the person").
- State: the server's zone differs from the person's, around midnight.
- Wrong result: a balance dated today is refused as `balance_future`, Finanzguru's `Kontostand` of today's rows is dropped; and a dry run made before midnight can be answered "changed" after it.
- Severity: low. Unsure (sure only if the container's zone is not the person's).

### IMP-12: counts of a restore that are not what was written
- `ExportRestore.cs:343`: two rows with the same id in one batch (not bookings) are both counted "new", one is written.
- `ExportRestore.cs:388-394`: a rule on an IBAN is counted as `needs_action` before it is known whether the row is new; a second restore of the same file says "needs action" again for rules that are already there, and a new one is counted twice (needs action and new).
- Severity: low (numbers only; the first needs a crafted file). Sure.

### IMP-13: temporary files
- `DataServices.cs:91`: the finished export (all of a person's finances, not encrypted) is created in the temp folder with the default file mode and waits there up to ten minutes; no `UnixCreateMode` restricts it to the app's user.
- `ExportFile.cs:45` with `DataServices.cs:34`: `SweepOld` clears `finanzen-export-*.zip` only. A restore upload (`finanzen-import-*.zip`, up to 256 MB) that survives a hard stop of the process is never removed.
- A restore upload stands twice on the disk while it is read (the form's own buffer, then the copy of `ExportFile`), so 512 MB per running restore.
- Severity: low. Sure.

### IMP-14: a split check in the Finanzguru reader that is quadratic
- Where: `FinanzguruReader.cs:181` (`refused.Any(...)` for every original).
- Input: a workbook with tens of thousands of `Original` rows and as many refused rows.
- Wrong result: billions of string comparisons in one job; a core is busy for minutes. Severity: low (crafted file, own job slot). Sure.

### IMP-15: dead code and duplicates
- `ExportLimits.FreshProof` (nobody reads it; the comment in `StartExport` says why it cannot be used).
- `ExportFile._path` (set, never read).
- `ExportRestore.cs:340-347`: `stayed` is counted and thrown away (`_ = stayed`).
- `ExportRows.Batch(..., onlyDeferred)`: no caller passes it.
- `ImportStore.ListAsync` has no caller; `ReadImportRuns` holds the same statement a second time (and `ReadImportRun` a third variant).
- `ImportDate.IsAmbiguousSlashDate` (see IMP-7).
- Misplaced doc comments: the summary of `ApplyAsync` stands above `UploadOfAsync` (`ImportStore.cs`), and `ExportRows.Number`'s summary stands above `WellFormed`.
- Severity: low. Sure.

## Looked at and found in order
- Export: every `select` carries `user_id = $1`, the CSV joins repeat the owner, the audit history drops the other person's fields, CSV cells are guarded against formulas, the manifest is written last.
- Restore: ids of other people are remapped without telling (no oracle), parents and deferred pointers are checked with the owner, caps per kind are checked after each kind, one transaction under the person's and the accounts' locks, statement and run timeouts, digest needed for an apply.
- ZIP: end record before directory, ZIP64 falls out through the limits, entry names and duplicates refused, every part read through a cap of its declared size, line length capped, pictures re-checked like an upload.
- Import: account of another person is refused by the composite key, plans are sealed per run and piece, apply plans again inside the lock and compares the digest, rollback reads only its own effects.
- Two-digit years in CSV dates are refused on purpose (ARCHITECTURE section 2 table): not reported.

## Verification

Read only, nothing run. Verdicts: CONFIRMED (traced from input to result), REFUTED, UNSURE.

- IMP-1: CONFIRMED. A booking that is not there by id and not by (account, key) goes to `InsertBookingsAsync`, which hands `transfer_id` and `is_transfer` of the file unchanged to `BookingWriter` (written as they are); `transfer_id` has no parent in `ExportKinds`, and no statement in `Export/` or `DataServices.cs` looks for a leg without a partner afterwards. Test: link two bookings on two accounts as a transfer, export, unlink, remove one leg (roll back its import run, `ImportStore.cs:383-392`, or delete it), restore the file, then `select transfer_id from bookings where user_id = $1 and transfer_id is not null group by 1 having count(*) = 1` must be empty; it returns the restored leg. Not traced: readers of `transfer_id` outside this area.
- IMP-2: CONFIRMED for the missing limit, UNSURE for "for every person". `CsvReader.Table` caps only the records (`MaxRows`); `Cells(records[0], separator)` has no cap on cells or length, `ImportPending` keeps the result, the page writes a select per header. Correction: the heap ceiling of this image is 240 MB (`Dockerfile:28`), not 192; 20 million separators still need a list of more than that. Whether the out-of-memory error ends only the job or the process cannot be settled by reading. Test: `CsvReader.Table` with the bytes of `"a" + new string(';', 1_000_000) + "\n1\n"` must be an error; it is Ok with 1 000 001 headers.
- IMP-3: CONFIRMED. `ExportRows.Value` returns true for JSON null in every column, `Invalid` skips nulls, then `Guid.Parse(r[0]!)` (ids at `ExportRestore.cs:286`) throws `ArgumentNullException`; `RunAsync` catches only `PostgresException` and its own timeout. Test: a `categories` line with `"id": null` in an otherwise valid export, dry run, expect one `refused`/`line_invalid`; the job throws. Same for `ApplyRun.Keep`: `ImportApply`'s check looks only at `Digest`, so a post of `runs` without `keep` throws at `ImportFlow.cs:146`.
- IMP-4: CONFIRMED for the loose reading. `ExportRows.Number` is `ImportNumber.TryParse`, which drops `€`, spaces and a trailing sign and reads `1.234,56` as 1234.56; `Value` keeps the original text, so a booking is written from the parsed number and every other kind sends the text to the database's cast (class 22, `export.row_invalid`). Test: `ExportRows.Parse(Bookings, line with "amount": "1.234,56")` must be null; it is a row. Not traced: the half-cent claim for `N` columns (whether a database check refuses them).
- IMP-5: CONFIRMED. `docs/EXPORT-FORMAT.md` line 14 names neither `transfer_dismissals` nor `tax_settings`; line 16 puts "the tax assistant's two switches" under `view_setting`, while `ExportKinds.cs:117` exports `tax_settings` and `ExcludedTables` has only `hint_dismissals` under that code.
- IMP-6: CONFIRMED for the path. `Mt940Reader.cs:65` takes any `:86:` while the last entry has no info, also after `:62F:`. Test: a statement `:61:` (no `:86:`), `:62F:`, `:86:ACCOUNT INFO`; the candidate's purpose must be empty, it is "ACCOUNT INFO". The second import "as new" follows only if the key uses the purpose (not traced).
- IMP-7: CONFIRMED. `04/03/2026` matches `dd/MM/yyyy` (4 March), `04/13/2026` fails both day-first formats and matches `MM/dd/yyyy` (13 April); `IsAmbiguousSlashDate` has no caller outside `ImportDateTests`. Test: a CSV with both rows must refuse or flag; both come as candidates without a hint.
- IMP-8: CONFIRMED. `0,500` with `Grouping`: two parts, tail of three, leading part of length 1, so the parts are joined to `0500` = 500. Test: `ImportNumber.Parse("0,500", ThreeDigitTail.Grouping)` must throw or be 0.5; it is 500.
- IMP-9: CONFIRMED. `2026-01-02+01:00` has neither `T` nor a space at place 10 and fits no format; `CamtReader.Day` goes through `ImportFile.Day`, so the row is `date_unreadable`. Test: `ImportDate.TryParse("2026-01-02Z")` must be 2 January; it is null.
- IMP-10: CONFIRMED for the code path, UNSURE whether real files hold such cells. A number cell is read with the `Decimal` tail: `19.989999999999998` reaches `Money.Of` with 15 decimals (`amount_too_precise`), `1E-3` fails `decimal.TryParse` with `AllowDecimalPoint` (`amount_unreadable`).
- IMP-11: CONFIRMED as a code fact, the effect depends on the installation. All four places use `time.GetLocalNow()`; base has a zone per person (`base/src/Base.Service/Zones.cs`, `Zones.For(caller)`) that these places do not use; `Ingest.cs:193` refuses a balance after `today`. Test: server zone UTC at 23:30, person in Europe/Berlin, a statement with a closing balance dated the person's day; expected accepted, it is `balance_future`.
- IMP-12: CONFIRMED, both. `on conflict do nothing ... returning id` gives a doubled id once, and the loop at `:343` counts every row whose id is in the answer as "new"; nothing removes doubles inside a batch for kinds other than bookings. `Adjust` counts `needs_action` in the parse loop, before `existing` is read. Test: restore a file with an IBAN rule twice; the second dry run must show 0 `needs_action`, it shows 1.
- IMP-13: CONFIRMED for the file mode (`DataServices.cs:91` sets no `UnixCreateMode`; base does in `FileDisk.cs:29`) and for the sweep (`SweepOld` matches `finanzen-export-*.zip` only; the upload is `finanzen-import-*.zip`, deleted only on close). UNSURE for "twice on the disk": the form's own buffer in base was not traced.
- IMP-14: CONFIRMED by reading. `refused.Any(r => r.OriginalId == b.Id)` runs once per `Original` row over the whole list of refused rows; both are bounded only by `MaxRows`.
- IMP-15: CONFIRMED for the points checked: `FreshProof` (declared, no reader), `ExportFile._path` (set only), `_ = stayed`, `Batch(..., onlyDeferred)` (two callers, neither passes it), `ImportStore.ListAsync` (no caller found), `IsAmbiguousSlashDate` (test only), `Number`'s summary above `WellFormed`. Not checked: the summary above `UploadOfAsync`.

Counts: 15 confirmed (IMP-2, IMP-10, IMP-11 and IMP-13 each with one part unsure), 0 refuted, 0 new.
