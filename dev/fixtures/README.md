# Test data

**All data here is invented.** No name, account, IBAN or amount belongs to a real person or a real booking. The only IBAN is the public sample
`DE89370400440532013000`; `FixtureTests.The_test_data_names_only_public_sample_IBANs` fails on any other IBAN in this folder or in the tests. Names are
placeholders ("Beispiel Arbeitgeber GmbH", "Wochenmarkt Beispielstadt", "Versandhandel Muster"). Development reads only these files (SCOPE: no real
data, ever, in development).

The shapes come from FullWorth's tests (its `BankStatementFileTests` and `FinanzguruWorkbook`); every value was replaced by a new one.

| File | What | For |
|---|---|---|
| `statement.mt940` | One MT940 statement of a current account: opening balance 1500,00, a card payment (`D`, `NONREF//BREF-1`), a salary (`C`), closing balance 3912,20 on 2026-09-05. Structured `:86:` with `?00`, `?20`, `?32` and a `SVWZ+` purpose. | the MT940 reader (slice 1d), `dev/smoke.sh` |
| `statement.camt053.xml` | The same statement as CAMT.053.001.02: `OPBD` and `CLBD` balances, the two entries with `NtryRef`, booking and value date, creditor or debtor and the unstructured purpose. | the CAMT reader (1d), `dev/smoke.sh` |
| `bookings.csv` | A bank CSV in UTF-8 with `;`, German dates and numbers (`2.450,00`, `-1.234,56`), umlauts in the header and the rows, and a quoted cell with `;` and `""` inside. | the CSV reader (1d) |
| `bookings-cp1252.csv` | The same file in Windows-1252, as German banks write it; the umlauts are single bytes. | the CSV reader's cp1252 path (1d) |
| `finanzguru.sheet1.xml` | The sheet of the Finanzguru sample below, as text: `dev/smoke.sh` zips it into the `.xlsx` it uploads, and `FixtureTests` checks that it is the builder's sample cell for cell. | `dev/smoke.sh` |

The Finanzguru export is an .xlsx, so it is not kept as a binary here: `tests/Finance.Tests/Fixtures/FinanzguruWorkbook.cs` builds it
(`FinanzguruWorkbook.Create(FinanzguruWorkbook.Sample)`), and its sheet stands as text in `finanzguru.sheet1.xml`. The sample is one month, newest first: a transfer out, a salary, a split purchase (the
original and its two parts) and a card payment, with balances that add up from 500.00 (`FixtureTests` checks that), so the balance check of 1d has
an anchor.

Still to come, each checked the same way before it is added: the invented statement PDFs (later, bank-specific readers) and MT535 (milestone 2).
