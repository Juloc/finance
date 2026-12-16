using Finance.Bookings;
using Finance.Imports;
using static Finance.Tests.Rows;

namespace Finance.Tests;

/// <summary>The keys of files and the plan (ARCHITECTURE 3), pure: no database, the stored bookings are a snapshot written here.</summary>
public class IngestTests
{
    private static readonly Guid Account = Guid.Parse("0190a000-0000-7000-8000-000000000001");

    private static StoredBooking Stored(string key, string day, decimal amount, string counterparty = "Bäckerei Beispiel", bool hasLines = false, string purpose = "", string? valueDay = null) =>
        new(Guid.CreateVersion7(), key, DateOnly.Parse(day, System.Globalization.CultureInfo.InvariantCulture), amount, "EUR", Counterparty.Normalise(counterparty), hasLines, Ingest.PurposeNorm(purpose),
            valueDay is null ? null : DateOnly.Parse(valueDay, System.Globalization.CultureInfo.InvariantCulture));

    private static IngestSnapshot Snapshot(params StoredBooking[] bookings) => new(bookings, []);

    private static Plan Csv(IngestSnapshot stored, params Candidate[] rows) => Ingest.Plan(Account, "csv", Source(rows), stored, Today);

    private static Plan Finanzguru(IngestSnapshot stored, params Candidate[] rows) => Ingest.Plan(Account, Ingest.Finanzguru, Source(rows), stored, Today);

    private static string[] Outcomes(Plan plan) => [.. plan.Rows.Select(r => r.Reason is null ? r.Outcome : $"{r.Outcome}:{r.Reason}")];

    [Fact]
    public void Identical_rows_of_one_day_are_numbered_and_another_day_counts_again()
    {
        var keys = Ingest.Keys(Account, "csv", [Row("2026-11-02", -2.5m), Row("2026-11-02", -2.5m), Row("2026-11-03", -2.5m), Row("2026-11-02", -2.5m, purpose: "Kuchen")]);

        Assert.EndsWith("#1", keys[0]);
        Assert.Equal(keys[0]![..^2] + "#2", keys[1]);
        Assert.EndsWith("#1", keys[2]);
        Assert.NotEqual(keys[0]![..^2], keys[2]![..^2]);
        Assert.EndsWith("#1", keys[3]);
        Assert.Equal(4, keys.Distinct().Count());
    }

    /// <summary>The material of a file key is fixed once (inv. bank 5): a change to it would make every stored booking new again.</summary>
    [Fact]
    public void The_material_of_a_file_key_is_pinned()
    {
        var key = Ingest.Keys(Account, "camt", [Row("2026-11-03", -12.3m, "Bäckerei Beispiel", "Brötchen Filiale 1")])[0];

        // sha256 of "0190a000-0000-7000-8000-000000000001\n2026-11-03\n-12.3\nEUR\nBÄCKEREI BEISPIEL\nBrötchen Filiale 1", computed outside .NET
        Assert.Equal("file:bf141a81d17f423571250e0b1d5eb197f091082c54d109eba7dccdc82dba587e#1", key);
    }

    [Fact]
    public void Spelling_white_space_and_trailing_zeros_do_not_change_a_file_key()
    {
        var keys = Ingest.Keys(Account, "mt940",
        [
            Row("2026-11-03", -12.30m, "Bäckerei-Beispiel  GmbH & Co.", "Brötchen\n  Filiale 1"),
            Row("2026-11-03", -12.3m, "BÄCKEREI BEISPIEL GMBH CO", " Brötchen Filiale 1 "),
        ]);

        // the same material: the second row counts as the second identical row of the day
        Assert.Equal(keys[0]![..^2] + "#2", keys[1]);
    }

    [Fact]
    public void A_Finanzguru_row_is_keyed_by_its_booking_id_and_one_without_is_refused()
    {
        var plan = Finanzguru(Snapshot(), Row("2026-11-03", -1m, id: " 4711 "), Row("2026-11-03", -2m, id: "  "), Row("2026-11-04", -3m, id: "4711"));

        Assert.Equal("finanzguru:4711", plan.Rows[0].Key);
        Assert.Equal(["new", "refused:no_id", "refused:duplicate_id"], Outcomes(plan));
    }

    [Theory]
    [InlineData("Bäckerei Beispiel", "BÄCKEREI BEISPIEL")]
    [InlineData("  bäckerei--beispiel GmbH & Co. KG ", "BÄCKEREI BEISPIEL GMBH CO KG")]
    [InlineData("KIOSK/Beispiel*2", "KIOSK BEISPIEL 2")]
    [InlineData("...", "")]
    public void A_counterparty_is_upper_case_with_every_other_run_as_one_space(string name, string normalised) =>
        Assert.Equal(normalised, Counterparty.Normalise(name));

    [Fact]
    public void A_stored_key_is_the_same_and_an_unknown_one_is_new()
    {
        var known = Row("2026-11-03", -4m);
        var stored = Stored(Ingest.Keys(Account, "csv", [known])[0]!, "2026-11-03", -4m);

        var plan = Csv(Snapshot(stored), known, Row("2026-11-04", -5m));

        Assert.Equal(["same", "new"], Outcomes(plan));
        Assert.Equal([stored.Id], plan.Rows[0].Matches);
    }

    /// <summary>ARCHITECTURE 3.2: a statement of the account is paired one-to-one with what is stored, on every day, not only at its edges.</summary>
    [Fact]
    public void Rows_of_a_statement_are_the_stored_bookings_of_that_meaning_on_every_day_of_the_file()
    {
        // the bank wrote the purpose differently in the other file, so the keys differ; the meaning is the same on all three days
        var stored = Snapshot(Stored("file:other#1", "2026-11-01", -3m), Stored("file:other#2", "2026-11-02", -3m), Stored("file:other#3", "2026-11-03", -3m));

        var plan = Csv(stored, Row("2026-11-01", -3m, "BÄCKEREI-BEISPIEL"), Row("2026-11-02", -3m), Row("2026-11-03", -3m), Row("2026-11-03", -8m));

        Assert.Equal(["same", "same", "same", "new"], Outcomes(plan));
        Assert.Equal([stored.Bookings[0].Id], plan.Rows[0].Matches);
        Assert.Equal([stored.Bookings[1].Id], plan.Rows[1].Matches);
    }

    [Fact]
    public void A_Finanzguru_row_matching_exactly_one_booking_enriches_it_with_its_split_lines()
    {
        var bank = Stored("er:bank-1", "2026-11-03", -12.3m, "Markt Beispiel");
        CandidateLine[] lines = [new(-10m, "Essen"), new(-2.30m, "Pfand")];

        var plan = Finanzguru(Snapshot(bank), Row("2026-11-03", -12.30m, "MARKT-BEISPIEL", id: "1", lines: lines));

        Assert.Equal(["enriches"], Outcomes(plan));
        Assert.Equal([bank.Id], plan.Rows[0].Matches);
    }

    [Fact]
    public void A_one_to_one_match_with_nothing_to_add_is_the_same()
    {
        var plain = Finanzguru(Snapshot(Stored("er:bank-1", "2026-11-03", -5m)), Row("2026-11-03", -5m, id: "1"));
        var split = Finanzguru(Snapshot(Stored("er:bank-1", "2026-11-03", -5m, hasLines: true)), Row("2026-11-03", -5m, id: "1", lines: [new(-5m, "")]));

        Assert.Equal(["same"], Outcomes(plain));
        Assert.Equal(["same"], Outcomes(split));
    }

    /// <summary>inv. data 2.7: when two rows on either side could match, nothing is enriched; all of them are shown unselected.</summary>
    [Fact]
    public void Two_rows_for_one_booking_or_one_row_for_two_bookings_are_all_probably_the_same()
    {
        var one = Stored("er:bank-1", "2026-11-03", -5m);
        var two = Stored("er:bank-2", "2026-11-03", -5m);
        CandidateLine[] lines = [new(-5m, "")];

        var twoRows = Finanzguru(Snapshot(one), Row("2026-11-03", -5m, "Anderer Laden", id: "1", lines: lines), Row("2026-11-03", -5m, "Anderer Laden", id: "2", lines: lines));
        var twoBookings = Finanzguru(Snapshot(one, two), Row("2026-11-03", -5m, "Anderer Laden", id: "1", lines: lines));

        Assert.Equal(["probably_same:ambiguous", "probably_same:ambiguous"], Outcomes(twoRows));
        Assert.All(twoRows.Rows, r => Assert.Equal([one.Id], r.Matches));
        Assert.Equal(["probably_same:ambiguous"], Outcomes(twoBookings));
        Assert.Equal(new[] { one.Id, two.Id }.Order(), twoBookings.Rows[0].Matches.Order());
        Assert.DoesNotContain(twoRows.Rows.Concat(twoBookings.Rows), r => r.Outcome == Ingest.Enriches);
    }

    [Fact]
    public void A_booking_recognised_by_its_key_is_not_matched_again_by_its_meaning()
    {
        var earlier = Stored("finanzguru:1", "2026-11-03", -5m);

        // the same payment twice on one day: the first is known by its id, the second is a new one, not "probably" the first
        var plan = Finanzguru(Snapshot(earlier), Row("2026-11-03", -5m, id: "1"), Row("2026-11-03", -5m, id: "2"));

        Assert.Equal(["same", "new"], Outcomes(plan));
    }

    [Fact]
    public void Split_lines_that_do_not_add_up_are_refused()
    {
        var plan = Finanzguru(Snapshot(), Row("2026-11-03", -12m, id: "1", lines: [new(-10m, ""), new(-1m, "")]), Row("2026-11-03", -12m, id: "2", lines: [new(-10m, ""), new(-2m, "")]));

        Assert.Equal(["refused:split_mismatch", "new"], Outcomes(plan));
        Assert.Equal(new Dictionary<string, int> { ["split_mismatch"] = 1 }, plan.Counts().Refused);
    }

    /// <summary>The bank books days after the purchase and names the shop longer: the second pass pairs them (Same), the day before is the purchase day.</summary>
    [Fact]
    public void A_Finanzguru_row_four_days_before_the_bank_booking_with_a_longer_name_is_the_same()
    {
        var bank = Stored("er:bank-1", "2026-11-10", -7.45m, "Muster Markt Musterstadt");
        var plan = Finanzguru(Snapshot(bank), Row("2026-11-06", -7.45m, "MUSTER MARKT", id: "1"));

        Assert.Equal(["same"], Outcomes(plan));
        Assert.Equal([bank.Id], plan.Rows[0].Matches);
    }

    [Fact]
    public void A_window_match_with_split_lines_enriches_a_booking_without_lines()
    {
        var bank = Stored("er:bank-1", "2026-11-10", -7.45m, "Muster Markt Musterstadt");
        var plan = Finanzguru(Snapshot(bank), Row("2026-11-06", -7.45m, "MUSTER MARKT", id: "1", lines: [new(-5m, "Essen"), new(-2.45m, "Pfand")]));

        Assert.Equal(["enriches"], Outcomes(plan));
    }

    [Fact]
    public void Two_rows_of_one_amount_in_the_window_of_one_booking_are_both_probably_the_same_and_nothing_is_enriched()
    {
        var bank = Stored("er:bank-1", "2026-11-10", -7.45m, "Muster Markt Musterstadt");
        CandidateLine[] lines = [new(-7.45m, "")];
        var plan = Finanzguru(Snapshot(bank), Row("2026-11-06", -7.45m, "Anderer Laden", id: "1", lines: lines), Row("2026-11-08", -7.45m, "Anderer Laden", id: "2", lines: lines));

        Assert.Equal(["probably_same:ambiguous", "probably_same:ambiguous"], Outcomes(plan));
        Assert.All(plan.Rows, r => Assert.Equal([bank.Id], r.Matches));
    }

    [Fact]
    public void One_row_with_two_bookings_in_its_window_is_probably_the_same_with_both()
    {
        var (a, b) = (Stored("er:bank-1", "2026-11-08", -7.45m, "Muster Markt"), Stored("er:bank-2", "2026-11-12", -7.45m, "Muster Markt"));
        var plan = Finanzguru(Snapshot(a, b), Row("2026-11-06", -7.45m, "Anderer Laden", id: "1"));

        Assert.Equal(["probably_same:ambiguous"], Outcomes(plan));
        Assert.Equal([a.Id, b.Id], plan.Rows[0].Matches);
    }

    [Fact]
    public void The_window_runs_from_three_days_before_to_ten_days_after_the_row()
    {
        Assert.Equal(["same"], Outcomes(Finanzguru(Snapshot(Stored("er:1", "2026-11-17", -7.45m, "Muster Markt")), Row("2026-11-07", -7.45m, "MUSTER MARKT", id: "1"))));
        Assert.Equal(["same"], Outcomes(Finanzguru(Snapshot(Stored("er:1", "2026-11-04", -7.45m, "Muster Markt")), Row("2026-11-07", -7.45m, "MUSTER MARKT", id: "1"))));
        Assert.Equal(["new"], Outcomes(Finanzguru(Snapshot(Stored("er:1", "2026-11-18", -7.45m, "Muster Markt")), Row("2026-11-07", -7.45m, "MUSTER MARKT", id: "1"))));
        Assert.Equal(["new"], Outcomes(Finanzguru(Snapshot(Stored("er:1", "2026-11-03", -7.45m, "Muster Markt")), Row("2026-11-07", -7.45m, "MUSTER MARKT", id: "1"))));
    }

    [Fact]
    public void A_row_twenty_days_from_the_booking_or_of_another_amount_is_new()
    {
        var bank = Stored("er:bank-1", "2026-11-26", -7.45m, "Muster Markt");

        Assert.Equal(["new"], Outcomes(Finanzguru(Snapshot(bank), Row("2026-11-06", -7.45m, "MUSTER MARKT", id: "1"))));
        Assert.Equal(["new"], Outcomes(Finanzguru(Snapshot(bank), Row("2026-11-24", -7.46m, "MUSTER MARKT", id: "1"))));
    }

    /// <summary>An equal amount alone in the window is no proof: the person decides (probably the same is not imported unless kept).</summary>
    [Fact]
    public void An_equal_amount_with_another_counterparty_alone_in_the_window_is_only_probably_the_same()
    {
        var bank = Stored("er:bank-1", "2026-11-10", -7.45m, "Beispiel Kiosk");
        var plan = Finanzguru(Snapshot(bank), Row("2026-11-07", -7.45m, "MUSTER MARKT", id: "1"));

        Assert.Equal(["probably_same:near_day"], Outcomes(plan));
        Assert.Equal([bank.Id], plan.Rows[0].Matches);
    }

    [Theory]
    [InlineData("PENNY", "Penny Musterstadt", true)]
    [InlineData("Penny Markt", "PENNY-Filiale 12", true)]
    [InlineData("Muster Markt", "Muster Kiosk", true)]
    [InlineData("Muster Markt", "Beispiel Kiosk", false)]
    [InlineData("AB", "Abc Markt", false)]
    public void Counterparties_are_alike_when_one_contains_the_other_or_the_first_words_are_equal(string file, string bank, bool same)
    {
        var plan = Finanzguru(Snapshot(Stored("er:bank-1", "2026-11-10", -3m, bank)), Row("2026-11-07", -3m, file, id: "1"));

        Assert.Equal([same ? "same" : "probably_same:near_day"], Outcomes(plan));
    }

    [Fact]
    public void A_booking_taken_by_the_exact_pass_or_a_key_is_not_offered_to_the_window()
    {
        var exact = Stored("er:bank-1", "2026-11-07", -7.45m, "Muster Markt");
        var keyed = Stored("finanzguru:9", "2026-11-09", -7.45m, "Muster Markt");
        var plan = Finanzguru(Snapshot(exact, keyed), Row("2026-11-07", -7.45m, "Muster Markt", id: "1"), Row("2026-11-08", -7.45m, "Muster Markt", id: "2"), Row("2026-11-09", -7.45m, "Muster Markt", id: "9"));

        // 1 is the exact match; 2 has no free booking (the other is known by its key and is not a bank booking); 9 is known by its id
        Assert.Equal(["same", "new", "same"], Outcomes(plan));
    }

    /// <summary>ARCHITECTURE 4: the balance of the file becomes an anchor only if it recomputes from its bookings, otherwise it is not believed.</summary>
    [Fact]
    public void The_reported_balance_becomes_an_anchor_only_if_it_recomputes()
    {
        Candidate[] good = [Row("2026-11-01", -4.5m, balance: 95.5m), Row("2026-11-02", -1m), Row("2026-11-02", 10m, balance: 104.5m)];
        Candidate[] bad = [Row("2026-11-01", -4.5m, balance: 95.5m), Row("2026-11-02", 10m, balance: 105m)];

        Assert.Equal(new PlanBalance(2, Ingest.New, null), Csv(Snapshot(), good).Balance);
        Assert.Equal(new PlanBalance(1, Ingest.Refused, Ingest.BalanceMismatch), Csv(Snapshot(), bad).Balance);
        Assert.Equal(new PlanBalance(0, Ingest.Refused, Ingest.BalanceSingle), Csv(Snapshot(), Row("2026-11-01", -4.5m, balance: 95.5m)).Balance);
        Assert.Null(Csv(Snapshot(), Row("2026-11-01", -4.5m)).Balance);
        var stored = new IngestSnapshot([], [new StoredBalance(104.50m, "EUR", new DateOnly(2026, 11, 2))]);
        Assert.Equal(new PlanBalance(2, Ingest.Same, null), Ingest.Plan(Account, "csv", Source(good), stored, Today).Balance);
    }

    [Fact]
    public void The_digest_is_the_same_for_the_same_plan_and_changes_with_an_outcome()
    {
        Candidate[] file = [Row("2026-11-01", -3m), Row("2026-11-02", -4m)];
        var before = Ingest.Digest(Csv(Snapshot(), file));

        Assert.Equal(before, Ingest.Digest(Csv(Snapshot(), file)));
        Assert.NotEqual(before, Ingest.Digest(Csv(Snapshot(Stored("manual:x", "2026-11-01", -3m)), file)));
    }

    [Fact]
    public void A_purpose_equal_except_for_spacing_and_case_is_the_same()
    {
        var bank = Stored("er:bank-1", "2026-11-03", -12.30m, "Kartenzahlung Muster", purpose: "NR XXXX 1111 MUSTERSTADT DE   KAUFUMSATZ   16.09 ABC");
        var plan = Finanzguru(Snapshot(bank), Row("2026-11-03", -12.30m, "Anderer Name", "Nr XXXX 1111 Musterstadt DEKAUFUMSATZ16.09 abc", id: "1"));

        Assert.Equal(["same"], Outcomes(plan));
        Assert.Equal([bank.Id], plan.Rows[0].Matches);
    }

    [Fact]
    public void A_purpose_with_a_prefix_the_other_side_lacks_is_the_same()
    {
        var bank = Stored("er:bank-1", "2026-11-03", -8m, "Kartenzahlung Muster", purpose: "X-Y KAUFUMSATZ 16.09 ORT");
        var plan = Finanzguru(Snapshot(bank), Row("2026-11-04", -8m, "Visa Muster", "VISA X-Y KAUFUMSATZ 16.09 ORT", id: "1"));

        Assert.Equal(["same"], Outcomes(plan));
    }

    [Fact]
    public void Two_equal_amounts_of_one_day_are_paired_by_their_purposes()
    {
        var (a, b) = (Stored("er:bank-1", "2026-11-03", -5m, "Kartenzahlung", purpose: "Brötchen Filiale Nord Nummer 1"), Stored("er:bank-2", "2026-11-03", -5m, "Kartenzahlung", purpose: "Kuchen Filiale Süd Nummer 2"));
        var plan = Finanzguru(Snapshot(a, b),
            Row("2026-11-03", -5m, "Kartenzahlung", "Kuchen Filiale Süd Nummer 2", id: "1"), Row("2026-11-03", -5m, "Kartenzahlung", "Brötchen Filiale Nord Nummer 1", id: "2"));

        Assert.Equal(["same", "same"], Outcomes(plan));
        Assert.Equal([b.Id], plan.Rows[0].Matches);
        Assert.Equal([a.Id], plan.Rows[1].Matches);
    }

    [Fact]
    public void A_transfer_named_like_another_account_of_the_file_is_the_same_as_the_booking_a_day_later()
    {
        var bank = Stored("er:bank-1", "2026-11-04", -50m, "Erika Beispiel", purpose: "Echtzeitüberweisung");
        var row = Row("2026-11-03", -50m, "Extra-Konto Möbel", "", id: "1");
        var source = Source(row) with { FileAccountNames = ["Girokonto", "Extra-Konto Möbel"] };

        var plan = Ingest.Plan(Account, Ingest.Finanzguru, source, Snapshot(bank), Today);

        Assert.Equal(["same"], Outcomes(plan));
        // from an account of the person in Finanzen the same
        var byStored = Ingest.Plan(Account, Ingest.Finanzguru, Source(row), new([bank], [], ["Extra-Konto Möbel"]), Today);
        Assert.Equal(["same"], Outcomes(byStored));
    }

    [Fact]
    public void A_revolut_statement_row_is_the_synced_booking_of_the_same_amount_up_to_two_days_apart_whatever_the_names()
    {
        // the bank sync names a ride by its order id, the statement by the shop; the statement's day may lie a day or two from the sync's
        var (ride, coffee) = (Stored("er:sync-1", "2026-11-03", -40m, "A-0example0000"), Stored("er:sync-2", "2026-11-05", -12m, "Coffee Shop Beispiel"));
        var plan = Ingest.Plan(Account, ImportFile.Revolut, Source(Row("2026-11-03", -40m, "Taxi App", ""), Row("2026-11-03", -12m, "Coffee Shop Beispiel", ""), Row("2026-10-30", -9m, "Kiosk", "")), Snapshot(ride, coffee), Today);

        Assert.Equal(["same", "same", "new"], Outcomes(plan));
        Assert.Equal([ride.Id], plan.Rows[0].Matches);
        Assert.Equal([coffee.Id], plan.Rows[1].Matches);
        // three days apart is no longer the same by amount alone
        var far = Ingest.Plan(Account, ImportFile.Revolut, Source(Row("2026-11-06", -40m, "Taxi App", "")), Snapshot(ride), Today);
        Assert.Equal(["probably_same:near_day"], Outcomes(far));
    }

    private static Candidate Revolut(string started, string completed, decimal amount, string counterparty, string purpose = "Kartenbezahlung")
    {
        var row = Row(started, amount, counterparty, purpose);
        return row with { ValueDay = DateOnly.ParseExact(completed, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) };
    }

    [Fact]
    public void A_revolut_card_payment_booked_on_its_started_day_is_the_same_as_the_row_completed_four_days_later()
    {
        var stored = Stored("er:sync-1", "2026-11-03", -40m, "A-0example0000");
        var plan = Ingest.Plan(Account, ImportFile.Revolut, Source(Revolut("2026-11-03", "2026-11-07", -40m, "Taxi App")), Snapshot(stored), Today);

        Assert.Equal(["same"], Outcomes(plan));
        Assert.Equal([stored.Id], plan.Rows[0].Matches);
    }

    [Fact]
    public void A_revolut_exchange_with_its_fee_is_the_one_stored_net_booking()
    {
        // the bank booked amount minus fee (-100 and fee 16.76 is -116.76); the statement row is that one booking
        var stored = Stored("er:sync-2", "2026-11-04", -116.76m, "Umtausch EUR zu USD");
        var plan = Ingest.Plan(Account, ImportFile.Revolut, Source(Revolut("2026-11-04", "2026-11-04", -116.76m, "Umtausch EUR zu USD", "Umtausch · Gebühr 16,76 €")), Snapshot(stored), Today);

        Assert.Equal(["same"], Outcomes(plan));
    }

    [Fact]
    public void A_revolut_file_imported_with_the_completed_day_as_its_day_is_still_the_same()
    {
        // the old reader gave the completed day as the booking day: its key is the one the new row (started day, completed value day) has
        var old = Row("2026-11-07", -40m, "Taxi App", "Kartenbezahlung");
        var now = Revolut("2026-11-03", "2026-11-07", -40m, "Taxi App");
        var oldKey = Ingest.Keys(Account, ImportFile.Revolut, [old])[0]!;
        Assert.Equal(oldKey, Ingest.Keys(Account, ImportFile.Revolut, [now])[0]);

        var plan = Ingest.Plan(Account, ImportFile.Revolut, Source(now), Snapshot(Stored(oldKey, "2026-11-07", -40m, "Taxi App", purpose: "Kartenbezahlung")), Today);
        Assert.Equal(["same"], Outcomes(plan));
    }

    [Fact]
    public void The_day_distance_is_the_smallest_over_the_booking_and_the_value_day_of_both_sides()
    {
        // a stored booking made four days before the file row, whose value day is the file row's day: out of the window by its booking day, the same by its value day
        var withValueDay = Stored("er:sync-3", "2026-11-03", -40m, "A-0example0000", valueDay: "2026-11-07");
        var plan = Ingest.Plan(Account, ImportFile.Revolut, Source(Row("2026-11-07", -40m, "Taxi App", "")), Snapshot(withValueDay), Today);
        Assert.Equal(["same"], Outcomes(plan));
        Assert.Equal([withValueDay.Id], plan.Rows[0].Matches);

        // without the value day the same booking is too far away
        var without = Ingest.Plan(Account, ImportFile.Revolut, Source(Row("2026-11-07", -40m, "Taxi App", "")), Snapshot(Stored("er:sync-4", "2026-11-03", -40m, "A-0example0000")), Today);
        Assert.Equal(["new"], Outcomes(without));

        // the value day of the file row counts too
        var fileValue = Revolut("2026-11-07", "2026-11-03", -40m, "Taxi App");
        Assert.Equal(["same"], Outcomes(Ingest.Plan(Account, ImportFile.Revolut, Source(fileValue), Snapshot(Stored("er:sync-5", "2026-11-03", -40m, "A-0example0000")), Today)));
    }

    [Fact]
    public void A_different_payment_of_the_same_amount_and_day_with_nothing_in_common_stays_probably_the_same()
    {
        var plan = Finanzguru(Snapshot(Stored("er:bank-1", "2026-11-03", -20m, "Tankstelle Beispiel", purpose: "Kraftstoff")), Row("2026-11-03", -20m, "Buchhandlung Muster", "Roman", id: "1"));

        Assert.Equal(["probably_same:near_day"], Outcomes(plan));
    }

    [Fact]
    public void Of_two_strong_candidates_the_nearest_day_is_taken_one_to_one()
    {
        var (a, b) = (Stored("er:bank-1", "2026-11-08", -7.45m, "Muster Markt"), Stored("er:bank-2", "2026-11-12", -7.45m, "Muster Markt"));
        var plan = Finanzguru(Snapshot(a, b), Row("2026-11-06", -7.45m, "MUSTER MARKT", id: "1"), Row("2026-11-06", -7.45m, "MUSTER MARKT", id: "2"));

        Assert.Equal(["same", "same"], Outcomes(plan));
        Assert.Equal([a.Id, b.Id], plan.Rows.SelectMany(r => r.Matches));
    }
}
