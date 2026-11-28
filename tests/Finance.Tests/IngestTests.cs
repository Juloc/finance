using Finance.Bookings;
using Finance.Imports;
using static Finance.Tests.Rows;

namespace Finance.Tests;

/// <summary>The keys of files and the plan (ARCHITECTURE 3), pure: no database, the stored bookings are a snapshot written here.</summary>
public class IngestTests
{
    private static readonly Guid Account = Guid.Parse("0190a000-0000-7000-8000-000000000001");

    private static StoredBooking Stored(string key, string day, decimal amount, string counterparty = "Bäckerei Beispiel", bool hasLines = false) =>
        new(Guid.CreateVersion7(), key, DateOnly.Parse(day, System.Globalization.CultureInfo.InvariantCulture), amount, "EUR", Counterparty.Normalise(counterparty), hasLines);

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

    /// <summary>ARCHITECTURE 3.2: a day at a file's edge may be cut off, so its count is not to be trusted against a booking of the same meaning.</summary>
    [Fact]
    public void Rows_on_the_first_and_last_day_are_probably_the_same_when_a_booking_of_that_meaning_exists()
    {
        // the bank wrote the purpose differently in the other file, so the keys differ; the meaning is the same on all three days
        var stored = Snapshot(Stored("file:other#1", "2026-11-01", -3m), Stored("file:other#2", "2026-11-02", -3m), Stored("file:other#3", "2026-11-03", -3m));

        var plan = Csv(stored, Row("2026-11-01", -3m, "BÄCKEREI-BEISPIEL"), Row("2026-11-02", -3m), Row("2026-11-03", -3m), Row("2026-11-03", -8m));

        Assert.Equal(["probably_same:edge_day", "new", "probably_same:edge_day", "new"], Outcomes(plan));
        Assert.Equal([stored.Bookings[0].Id], plan.Rows[0].Matches);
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

        var twoRows = Finanzguru(Snapshot(one), Row("2026-11-03", -5m, id: "1", lines: lines), Row("2026-11-03", -5m, id: "2", lines: lines));
        var twoBookings = Finanzguru(Snapshot(one, two), Row("2026-11-03", -5m, id: "1", lines: lines));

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
}
