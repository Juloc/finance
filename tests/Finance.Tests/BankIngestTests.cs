using System.Text.Json;
using Finance.Banks;
using Finance.Banks.EnableBanking;
using Finance.Imports;

namespace Finance.Tests;

/// <summary>
/// What a transaction of the bank becomes, and what a read does to the stored rows, with no database (ARCHITECTURE 6.5.2, 6.5.3): the sign and the
/// currency of an amount, the days, the status, the keys and their numbering, and the plan that decides insert, update, re-key, merge, skip.
/// </summary>
public class BankIngestTests
{
    private static readonly Guid Account = Guid.Parse("00000000-0000-0000-0000-0000000000a1");

    private static BankRow Row(string json) => EbRows.ParsePage(JsonDocument.Parse($$"""{"transactions": [{{json}}]}""").RootElement, "src", "EUR", Rows.Tokens)!.Rows.Single();

    private static IReadOnlyDictionary<string, int> Refused(string json) => EbRows.ParsePage(JsonDocument.Parse($$"""{"transactions": [{{json}}]}""").RootElement, "src", "EUR", Rows.Tokens)!.Refused;

    private const string Debit = """{"transaction_amount": {"amount": "12.50", "currency": "EUR"}, "credit_debit_indicator": "DBIT", "status": "BOOK", "booking_date": "2026-11-20", "creditor": {"name": "Kiosk Beispiel"}, "debtor": {"name": "Ich"}, "remittance_information": ["EREF+1 SVWZ+Zeitung"]}""";

    // ---- the row

    [Fact]
    public void The_sign_comes_from_the_indicator_and_the_name_from_the_other_side()
    {
        var debit = Row(Debit).Row;
        var credit = Row(Debit.Replace("DBIT", "CRDT")).Row;

        Assert.Equal((-12.50m, "Kiosk Beispiel", "Zeitung", Candidate.Booked), (debit.Money.Amount, debit.Counterparty, debit.Purpose, debit.Status));
        Assert.Equal((12.50m, "Ich"), (credit.Money.Amount, credit.Counterparty));
        // the sign of the number is ignored when there is an indicator, and a number that is no text is read as it was written
        Assert.Equal(-3m, Row(Debit.Replace("\"12.50\"", "-3")).Row.Money.Amount);
    }

    [Fact]
    public void A_bank_amount_is_read_with_the_decimal_mark_only_and_never_rounded()
    {
        // "1.234" is one euro and some cents, not a thousand: a third digit is refused, it is never read as a group
        Assert.Equal(1, Refused(Debit.Replace("12.50", "1.234"))["amount_too_precise"]);
        Assert.Equal(1, Refused(Debit.Replace("12.50", "kein Betrag"))["amount_unreadable"]);
        Assert.Equal(1, Refused(Debit.Replace("\"amount\": \"12.50\", ", "")).Values.Sum());
    }

    [Fact]
    public void The_currency_is_the_amounts_own_else_the_accounts_and_never_a_guess()
    {
        Assert.Equal("USD", Row(Debit.Replace("\"EUR\"", "\"USD\"")).Row.Money.Currency);
        Assert.Equal("EUR", Row(Debit.Replace(", \"currency\": \"EUR\"", "")).Row.Money.Currency);
        Assert.Equal(1, EbRows.ParsePage(JsonDocument.Parse($$"""{"transactions": [{{Debit.Replace(", \"currency\": \"EUR\"", "")}}]}""").RootElement, "src", "", Rows.Tokens)!.Refused["currency_missing"]);
    }

    [Fact]
    public void The_booking_day_is_the_booking_date_else_the_transaction_date_else_the_value_date_and_a_row_without_any_stays_dateless()
    {
        var withTimes = Row(Debit.Replace("2026-11-20\"", "2026-11-20T08:30:00Z\"")).Row;
        var pending = Row(Debit.Replace("\"BOOK\", \"booking_date\": \"2026-11-20\"", "\"PDNG\", \"transaction_date\": \"2026-11-21\", \"value_date\": \"2026-11-22\"")).Row;
        var none = Row(Debit.Replace(", \"booking_date\": \"2026-11-20\"", "")).Row;

        Assert.Equal(new DateOnly(2026, 11, 20), withTimes.BookingDay);
        Assert.Equal((new DateOnly(2026, 11, 21), new DateOnly(2026, 11, 22), Candidate.Pending), (pending.BookingDay, pending.ValueDay, pending.Status));
        Assert.Null(none.BookingDay);                                                      // never the day of the import (O-1)
        Assert.Equal(1, Refused(Debit.Replace("2026-11-20", "20 Nov 2026"))["date_unreadable"]);      // no other format is guessed
    }

    [Theory]
    [InlineData("PDNG", "pending")]
    [InlineData("HOLD", "pending")]
    [InlineData("SCHD", "pending")]
    [InlineData("BOOK", "booked")]
    public void The_statuses_the_bank_uses_are_booked_or_pending(string status, string expected) => Assert.Equal(expected, Row(Debit.Replace("\"BOOK\"", $"\"{status}\"")).Row.Status);

    [Fact]
    public void A_cancelled_or_rejected_payment_is_no_booking_and_an_unknown_status_is_refused()
    {
        Assert.Equal(1, Refused(Debit.Replace("\"BOOK\"", "\"CNCL\""))[EbRows.StatusRefused]);
        Assert.Equal(1, Refused(Debit.Replace("\"BOOK\"", "\"RJCT\""))[EbRows.StatusRefused]);
        Assert.Equal(1, Refused(Debit.Replace("\"BOOK\"", "\"WHAT\""))[EbRows.StatusUnreadable]);
    }

    [Fact]
    public void The_counterpartys_iban_is_a_token_and_the_raw_row_is_kept_for_sealing()
    {
        var row = Row(Debit.Replace("\"debtor\"", "\"creditor_account\": {\"iban\": \"DE89 3704 0044 0532 0130 00\"}, \"debtor\""));

        Assert.Equal(Convert.FromHexString(Rows.Tokens.Of("DE89370400440532013000")), row.CounterIbanToken);
        Assert.Contains("Kiosk Beispiel", System.Text.Encoding.UTF8.GetString(row.Row.Raw));
        Assert.Null(Row(Debit).CounterIbanToken);
    }

    [Fact]
    public void Balances_keep_the_banks_type_and_a_figure_that_cannot_be_read_is_counted_never_zero()
    {
        var today = new DateOnly(2026, 11, 28);
        var body = JsonDocument.Parse("""
            {"balances": [
              {"balance_type": "CLBD", "balance_amount": {"amount": "100.10", "currency": "EUR"}, "reference_date": "2026-11-27"},
              {"balance_type": "ITAV", "balance_amount": {"amount": "90.00"}, "reference_date": "2027-01-01"},
              {"balance_type": "XPCD", "balance_amount": {"amount": "x", "currency": "EUR"}},
              {"balance_amount": {"amount": "5.00", "currency": "EUR"}}
            ]}
            """).RootElement;

        var parsed = EbRows.ParseBalances(body, "EUR", today);

        Assert.Equal(1, parsed.Unreadable);
        Assert.Equal([("CLBD", 100.10m, new DateOnly(2026, 11, 27)), ("ITAV", 90.00m, today), ("OTHR", 5.00m, today)], parsed.Balances.Select(b => (b.Type, b.Money.Amount, b.AsOf!.Value)));
    }

    // ---- the keys

    private static BankRow Plain(string? reference, string day, decimal amount, string counterparty = "Kiosk Beispiel", string status = Candidate.Booked, string purpose = "Zeitung")
    {
        var date = DateOnly.ParseExact(day, "yyyy-MM-dd");
        return new(new("src", null, date, null, Money.Of(amount, "EUR").Value, counterparty, purpose, status, null, null, []), reference, null, null);
    }

    [Fact]
    public void A_row_without_a_reference_is_keyed_by_its_meaning_and_identical_rows_of_a_day_are_numbered()
    {
        var keys = BankIngest.Keys(Account, [Plain(null, "2026-11-20", -2.5m), Plain(null, "2026-11-20", -2.5m), Plain(null, "2026-11-21", -2.5m)], new());

        Assert.All(keys, k => Assert.Null(k.AltKey));
        Assert.Equal(3, keys.Select(k => k.Key).Distinct().Count());
        Assert.EndsWith("#1", keys[0].Key);
        Assert.EndsWith("#2", keys[1].Key);
        Assert.EndsWith("#1", keys[2].Key);                                              // another day starts again
        Assert.StartsWith("fp:", keys[0].Key);
    }

    [Fact]
    public void Neither_the_status_nor_the_purpose_is_in_the_key_so_a_payment_keeps_it_from_pending_to_booked()
    {
        var pending = BankIngest.Keys(Account, [Plain(null, "2026-11-20", -2.5m, status: Candidate.Pending, purpose: "Kartenzahlung")], new())[0];
        var booked = BankIngest.Keys(Account, [Plain(null, "2026-11-20", -2.5m, purpose: "Zeitung Beispiel 2026")], new())[0];

        Assert.Equal(pending.Key, booked.Key);
        // the amount is written without trailing zeros and the counterparty normalised: the same payment, however it is spelt
        Assert.Equal(booked.Key, BankIngest.Keys(Account, [Plain(null, "2026-11-20", -2.50m, "KIOSK  beispiel!")], new())[0].Key);
        Assert.NotEqual(booked.Key, BankIngest.Keys(Guid.NewGuid(), [Plain(null, "2026-11-20", -2.5m)], new())[0].Key);       // the account is in it
    }

    [Fact]
    public void The_numbers_run_across_the_pages_of_a_read_and_booked_rows_come_before_pending_ones_of_a_page()
    {
        var counter = new BankIngest.ReadState();
        var first = BankIngest.Keys(Account, [Plain(null, "2026-11-20", -2.5m, status: Candidate.Pending), Plain(null, "2026-11-20", -2.5m)], counter);
        var second = BankIngest.Keys(Account, [Plain(null, "2026-11-20", -2.5m)], counter);

        Assert.EndsWith("#2", first[0].Key);            // the pending one of the page, after the booked one
        Assert.EndsWith("#1", first[1].Key);
        Assert.EndsWith("#3", second[0].Key);
    }

    [Fact]
    public void A_row_with_a_reference_is_keyed_by_it_and_carries_the_key_it_had_without()
    {
        var (without, with) = (BankIngest.Keys(Account, [Plain(null, "2026-11-20", -2.5m)], new())[0], BankIngest.Keys(Account, [Plain("ER-1", "2026-11-20", -2.5m)], new())[0]);

        Assert.Equal(("er:ER-1", without.Key), (with.Key, with.AltKey));
    }

    // ---- the plan

    private static StoredBankRow Stored(KeyedRow k, int n = 1, bool lines = false, bool untouched = true, DateTimeOffset? ended = null, Guid? endedBy = null)
    {
        var c = k.Row.Row;
        return new(Guid.Parse($"00000000-0000-0000-0000-{n:D12}"), k.Key, c.Status, c.BookingDay, c.ValueDay, c.Money.Amount, c.Money.Currency, c.Counterparty, c.Purpose, k.Row.Mcc, k.Row.CounterIbanToken, lines, untouched, ended, endedBy);
    }

    private static IReadOnlyList<BankPlanItem> Plan(IReadOnlyList<KeyedRow> rows, IEnumerable<StoredBankRow> stored, params string[] remembered) =>
        BankIngest.Plan(rows, stored.ToDictionary(s => s.Key), remembered.ToHashSet(), new());

    [Fact]
    public void A_new_row_is_inserted_and_a_row_nothing_differs_in_is_the_same_so_nothing_is_written()
    {
        var rows = BankIngest.Keys(Account, [Plain("ER-1", "2026-11-20", -2.5m)], new());

        Assert.Equal(BankIngest.Insert, Plan(rows, []).Single().Outcome);
        Assert.Equal(BankIngest.Same, Plan(rows, [Stored(rows[0])]).Single().Outcome);
    }

    [Theory]
    [InlineData("amount")]
    [InlineData("purpose")]
    [InlineData("counterparty")]
    [InlineData("status")]
    [InlineData("day")]
    public void A_row_whose_bank_fields_differ_is_updated(string field)
    {
        var rows = BankIngest.Keys(Account, [Plain("ER-1", "2026-11-20", -2.5m)], new());
        var s = Stored(rows[0]);
        s = field switch
        {
            "amount" => s with { Amount = -3m }, "purpose" => s with { Purpose = "other" }, "counterparty" => s with { Counterparty = "other" },
            "status" => s with { Status = Candidate.Pending }, _ => s with { BookingDay = new DateOnly(2026, 11, 19) },
        };

        Assert.Equal(BankIngest.Update, Plan(rows, [s]).Single().Outcome);
    }

    [Fact]
    public void A_booking_a_person_split_keeps_its_amount_and_is_counted_but_not_written_again()
    {
        var rows = BankIngest.Keys(Account, [Plain("ER-1", "2026-11-20", -2.5m)], new());
        var split = Stored(rows[0], lines: true) with { Amount = -3m };

        var item = Plan(rows, [split]).Single();

        Assert.Equal((BankIngest.Same, true), (item.Outcome, item.HeldBack));            // the bank says -2.50, the lines add up to -3: left alone, every sync, without a write
        Assert.Equal(BankIngest.Update, Plan(rows, [split with { Purpose = "other" }]).Single().Outcome);        // the rest of the row is the bank's
    }

    [Fact]
    public void A_row_whose_reference_appears_is_re_keyed_in_place_and_a_second_copy_is_merged()
    {
        var withRef = BankIngest.Keys(Account, [Plain("ER-1", "2026-11-20", -2.5m)], new());
        var old = Stored(new KeyedRow(withRef[0].Row, withRef[0].AltKey!, null), n: 7);

        var upgrade = Plan(withRef, [old]).Single();
        Assert.Equal((BankIngest.Upgrade, old.Id), (upgrade.Outcome, upgrade.Stored!.Id));

        var kept = Stored(withRef[0], n: 8);
        var merged = Plan(withRef, [kept, old]).Single();
        Assert.Equal((BankIngest.Update, kept.Id, old.Id), (merged.Outcome, merged.Stored!.Id, merged.Copy!.Id));
        // a touched copy that is ended by the kept row already is left alone: nothing is written every sync
        Assert.Equal(BankIngest.Same, Plan(withRef, [kept, old with { Untouched = false, EndedAt = DateTimeOffset.UnixEpoch, EndedById = kept.Id }]).Single().Outcome);
    }

    [Fact]
    public void A_pending_key_a_booking_replaced_is_skipped_but_a_booked_row_of_that_key_is_not_and_a_key_twice_is_refused()
    {
        var pending = BankIngest.Keys(Account, [Plain("ER-P", "2026-11-20", -2.5m, status: Candidate.Pending)], new());
        var booked = BankIngest.Keys(Account, [Plain("ER-P", "2026-11-20", -2.5m)], new());

        Assert.Equal(BankIngest.Skip, Plan(pending, [], "er:ER-P").Single().Outcome);
        Assert.Equal(BankIngest.Insert, Plan(booked, [], "er:ER-P").Single().Outcome);
        Assert.Equal([BankIngest.Insert, BankIngest.Duplicate], Plan([.. pending, .. pending], []).Select(i => i.Outcome));
    }

    [Fact]
    public void A_pending_row_that_comes_back_after_the_bank_dropped_it_differs_but_one_a_booking_ended_does_not()
    {
        var rows = BankIngest.Keys(Account, [Plain("ER-P", "2026-11-20", -2.5m, status: Candidate.Pending)], new());

        Assert.Equal(BankIngest.Update, Plan(rows, [Stored(rows[0], ended: DateTimeOffset.UnixEpoch)]).Single().Outcome);
        Assert.Equal(BankIngest.Same, Plan(rows, [Stored(rows[0], ended: DateTimeOffset.UnixEpoch, endedBy: Guid.NewGuid())]).Single().Outcome);
    }

    // ---- the read across its pages (review of phase B, findings 4 and 5)

    [Fact]
    public void A_key_twice_in_one_read_is_a_duplicate_also_when_the_two_rows_are_on_different_pages()
    {
        var read = new BankIngest.ReadState();
        var first = BankIngest.Keys(Account, [Plain("ER-1", "2026-11-20", -2.5m)], read);
        var second = BankIngest.Keys(Account, [Plain("ER-1", "2026-11-20", -2.5m, purpose: "again")], read);

        Assert.Equal(BankIngest.Insert, BankIngest.Plan(first, new Dictionary<string, StoredBankRow>(), new HashSet<string>(), read).Single().Outcome);
        Assert.Equal(BankIngest.Duplicate, BankIngest.Plan(second, new Dictionary<string, StoredBankRow>(), new HashSet<string>(), read).Single().Outcome);
    }

    [Fact]
    public void A_stored_copy_is_not_merged_when_another_row_of_the_read_without_a_reference_has_the_same_material_whichever_comes_first()
    {
        // two payments of the same day, amount and name: A has a reference, B has none. An earlier read stored A as er:ER-A and B as the second of the two fp keys.
        var a = Plain("ER-A", "2026-11-20", -2.5m);
        var b = Plain(null, "2026-11-20", -2.5m);
        var earlier = BankIngest.Keys(Account, [a, b], new());                              // A is counted first: A's old key is #1, B is #2
        var keptA = Stored(earlier[0], n: 1);
        var storedB = Stored(earlier[1], n: 2);

        // the same two rows, now in the other order: B takes #1 and A's old key reads #2, which is B's stored row
        var read = new BankIngest.ReadState();
        var swapped = BankIngest.Keys(Account, [b, a], read);
        Assert.Equal(earlier[1].Key, swapped[1].AltKey);
        var plan = BankIngest.Plan(swapped, new Dictionary<string, StoredBankRow> { [keptA.Key] = keptA, [storedB.Key] = storedB }, new HashSet<string>(), read);
        Assert.All(plan, item => Assert.Null(item.Copy));                                   // nothing is merged away: it could be B's payment

        // with B not in the read the same stored row is a real second copy of A and is merged
        var alone = new BankIngest.ReadState();
        var rowsOfA = BankIngest.Keys(Account, [a], alone);
        var copy = Stored(new KeyedRow(a, rowsOfA[0].AltKey!, null), n: 3);
        Assert.NotNull(BankIngest.Plan(rowsOfA, new Dictionary<string, StoredBankRow> { [keptA.Key] = keptA, [copy.Key] = copy }, new HashSet<string>(), alone).Single().Copy);
    }
}
