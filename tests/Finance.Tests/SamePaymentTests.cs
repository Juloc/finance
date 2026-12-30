using Finance.Hints;

namespace Finance.Tests;

/// <summary>When two bookings are asked about as one payment, every case (ARCHITECTURE 16.4). Invented figures.</summary>
public class SamePaymentTests
{
    private static readonly DateOnly Today = new(2026, 12, 20);
    private static readonly Guid Account = Guid.CreateVersion7();
    private static readonly HashSet<string> Nothing = [];
    private static int _made;

    private static PaymentRow Row(string key, int day = 3, string counterparty = "MARKT BEISPIEL", params string[] seen)
    {
        var id = Guid.CreateVersion7();
        var at = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(++_made);
        return new(id, Account, key, "booked", new DateOnly(2026, 12, day), -12.99m, "EUR", counterparty, counterparty, "", false, false, null, null, at, false, false, false, seen);
    }

    private static PaymentRow Manual(int day = 3) => Row("manual:x", day, seen: "manual:");
    private static PaymentRow Bank(int day = 4) => Row("er:x", day, seen: "bank:");
    private static PaymentRow File(string run, int day = 3) => Row("file:x#1", day, seen: "file:" + run);

    private static int Count(params PaymentRow[] rows) => SamePayment.Pairs(rows, Nothing, Today).Count;

    [Fact]
    public void Two_sources_with_one_amount_and_an_alike_name_are_asked_about()
    {
        Assert.Equal(1, Count(Manual(), Bank()));
        Assert.Equal(1, Count(Manual(), File("r1")));
        Assert.Equal(1, Count(File("r1"), Bank()));
        Assert.Equal(1, Count(File("r1"), File("r2")));
        Assert.Equal(1, Count(Manual(), Bank() with { CounterpartyNorm = "MARKT BEISPIEL MUSTERSTADT" }));      // contains
        Assert.Equal(1, Count(Manual() with { CounterpartyNorm = "PENNY" }, Bank() with { CounterpartyNorm = "PENNY 4711" }));
        Assert.Equal(1, Count(Manual() with { CounterpartyNorm = "A", PurposeNorm = "rechnung12345" }, Bank() with { CounterpartyNorm = "B", PurposeNorm = "rechnung12345" }));      // the purpose says it
    }

    private static PaymentRow Other(int day) => Bank(day) with { Counterparty = "BUCHLADEN", CounterpartyNorm = "BUCHLADEN" };

    [Fact]
    public void A_booking_of_files_only_and_one_of_the_bank_only_are_asked_about_whatever_the_names_say()
    {
        Assert.Equal(1, Count(File("r1", 3), Other(4)));
        Assert.Equal(1, Count(File("r1", 3), Other(7)));
        Assert.Equal(1, Count(File("r1", 7), Other(3)));
        Assert.Equal(0, Count(File("r1", 3), Other(8)));
        // one that a file and the bank both listed stands for its payment already
        Assert.Equal(0, Count(Row("er:x", 4, "BUCHLADEN", "bank:", "file:r2"), File("r1")));
        Assert.Equal(0, Count(Manual(), Other(4)));
    }

    [Fact]
    public void There_are_no_more_questions_than_unmatched_bookings_on_the_smaller_side_and_a_no_stays()
    {
        var (first, second, bank) = (File("r1", 3), File("r1", 5), Other(6));
        var asked = Assert.Single(SamePayment.Pairs([first, second, bank], Nothing, Today));
        Assert.Equal((second.Id, bank.Id), (asked.Older.Id, asked.Younger.Id));      // the nearest day first
        Assert.Equal(2, Count(File("r1", 3), File("r1", 3), File("r1", 3), Other(4), Other(5)));
        // alike names are taken before others of the same distance
        var (alike, named) = (Bank(4), File("r1", 3));
        Assert.Equal(alike.Id, Assert.Single(SamePayment.Pairs([Other(4), alike, named], Nothing, Today)).Older.Id);
        Assert.Empty(SamePayment.Pairs([first, bank], new HashSet<string> { SamePayment.Key(first.Id, bank.Id) }, Today));
    }

    [Fact]
    public void Two_rows_of_one_bank_or_one_file_or_two_by_hand_are_never_asked_about()
    {
        Assert.Equal(0, Count(Bank(), Bank()));
        Assert.Equal(0, Count(File("r1"), File("r1")));
        Assert.Equal(0, Count(Manual(), Manual()));
        // a file listed a booking of the bank and made the other one: it lists both
        Assert.Equal(0, Count(Row("er:x", 4, seen: ["bank:", "file:r1"]), File("r1")));
        // a booking of a file whose run is gone may be of any file
        Assert.Equal(0, Count(Row("file:y#1", seen: "file:"), File("r2")));
        Assert.Equal(0, Count(Row("finanzguru:y"), File("r2")));
        Assert.Equal(1, Count(Row("finanzguru:y"), Bank()));      // but not of the bank
        // the bank reads a row again under a new key: still the bank
        Assert.Equal(0, Count(Bank(), Row("fints:abc", 3, seen: "replay:")));
        // a key nobody knows says nothing
        Assert.Equal(0, Count(Row("odd:1"), Bank()));
    }

    [Fact]
    public void Another_account_amount_currency_name_or_a_day_too_far_is_no_pair()
    {
        Assert.Equal(1, Count(Manual(3), Bank(7)));      // four days
        Assert.Equal(0, Count(Manual(3), Bank(8)));
        Assert.Equal(0, Count(Manual(), Bank() with { AccountId = Guid.CreateVersion7() }));
        Assert.Equal(0, Count(Manual(), Bank() with { Amount = -12.98m }));
        Assert.Equal(0, Count(Manual(), Bank() with { Amount = 12.99m }));      // the sign counts
        Assert.Equal(0, Count(Manual(), Bank() with { Currency = "CHF" }));
        Assert.Equal(0, Count(Manual(), Bank() with { CounterpartyNorm = "BUCHLADEN" }));
        Assert.Equal(0, Count(Manual() with { CounterpartyNorm = "" }, Bank() with { CounterpartyNorm = "" }));
    }

    [Fact]
    public void Transfers_hidden_refunds_two_contracts_pending_and_old_bookings_are_never_asked_about()
    {
        var (a, b) = (Manual(), Bank());
        Assert.Equal(0, Count(a with { Transfer = true }, b));
        Assert.Equal(0, Count(a with { Ignored = true }, b));
        Assert.Equal(0, Count(a, b with { RefundOfId = a.Id }));
        Assert.Equal(0, Count(a with { RefundOfId = b.Id }, b));
        Assert.Equal(0, Count(a with { ContractId = Guid.NewGuid() }, b with { ContractId = Guid.NewGuid() }));
        var one = Guid.NewGuid();
        Assert.Equal(1, Count(a with { ContractId = one }, b with { ContractId = one }));
        Assert.Equal(1, Count(a with { ContractId = one }, b));
        Assert.Equal(0, Count(a, b with { Status = "pending" }));
        Assert.Single(SamePayment.Pairs([a, b], Nothing, new DateOnly(2028, 1, 3)));      // 13 months to the day
        Assert.Empty(SamePayment.Pairs([a, b], Nothing, new DateOnly(2028, 1, 4)));
    }

    [Fact]
    public void An_answered_pair_stays_away_and_does_not_block_a_third_booking()
    {
        var (a, b) = (Manual(3), Bank(3));
        var pair = Assert.Single(SamePayment.Pairs([b, a], Nothing, Today));
        Assert.Equal((a.Id, b.Id), (pair.Older.Id, pair.Younger.Id));      // the older one first, whatever the order of the rows
        var key = SamePayment.Key(a.Id, b.Id);
        Assert.Empty(SamePayment.Pairs([a, b], new HashSet<string> { key }, Today));
        var c = File("r1", 4);
        var next = Assert.Single(SamePayment.Pairs([a, b, c], new HashSet<string> { key }, Today));
        Assert.Contains(c.Id, new[] { next.Older.Id, next.Younger.Id });
        // the answered one is still listed, so the answer can be found
        Assert.Equal(key, Assert.Single(SamePayment.Hints([a, b], new HashSet<string> { key }, Today)).Key);
    }

    [Fact]
    public void A_booking_is_in_one_pair_the_nearest_first_and_at_most_20_are_asked()
    {
        var (far, hand, near) = (Bank(6), Manual(3), File("r1", 3));
        var pair = Assert.Single(SamePayment.Pairs([far, hand, near], Nothing, Today));
        Assert.DoesNotContain(far.Id, new[] { pair.Older.Id, pair.Younger.Id });

        var many = Enumerable.Range(1, 25).SelectMany(i => new[] { Manual() with { Amount = -i }, Bank() with { Amount = -i } }).ToArray();
        Assert.Equal(20, SamePayment.Pairs(many, Nothing, Today).Count);
        Assert.True(SamePayment.Pairs(many, Nothing, Today, SamePayment.MostListed).Count > 20);
    }

    [Fact]
    public void Kept_is_the_banks_else_the_one_with_more_of_the_persons_own_else_the_older()
    {
        var (hand, bank) = (Manual(3) with { HasNote = true, CategoryByHand = true }, Bank());
        Assert.Equal(bank.Id, SamePayment.Keep(new(hand, bank)).Keep.Id);
        Assert.Equal(OwnData.Note | OwnData.Category, SamePayment.Own(hand) & ~SamePayment.Own(bank));
        var (older, younger) = (Manual(), File("r1"));
        Assert.Equal(older.Id, SamePayment.Keep(new(older, younger)).Keep.Id);
        Assert.Equal(younger.Id, SamePayment.Keep(new(older, younger with { Split = true })).Keep.Id);
        Assert.Equal(older.Id, SamePayment.Keep(new(older with { HasNote = true }, younger with { Split = true })).Keep.Id);
    }

    [Fact]
    public void The_key_names_both_ids_and_the_hint_both_days()
    {
        var (a, b) = (Manual(4), Bank(3));
        Assert.True(SamePayment.TryKey(SamePayment.Key(a.Id, b.Id), out var x, out var y));
        Assert.Equal((a.Id, b.Id), (x, y));
        foreach (var no in new[] { null, "", "double:x:y", "price:" + a.Id.ToString("N"), SamePayment.Key(a.Id, a.Id), SamePayment.HiddenKey(a.Id) })
            Assert.False(SamePayment.TryKey(no, out _, out _));
        var hint = SamePayment.HintOf(new(a, b));
        Assert.Equal(("12.99", "2026-12-03", "2026-12-04", HintRules.Transfers), (hint.Args["amount"], hint.Args["day"], hint.Args["day2"], hint.Rank));
    }
}
