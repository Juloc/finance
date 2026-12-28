using System.Net;
using Base.Data;
using Finance.Accounts;
using Finance.Cards;
using Finance.Expected;
using Finance.Forecast;
using Finance.Owed;
using Finance.Rates;
using Finance.Transfers;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>"Das Konto reicht nicht" (ARCHITECTURE 16.4) and "Raten und später bezahlen" (14.16): the rules without a database, then the page with one. Invented data only.</summary>
public class OwedMoneyTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static DateOnly D(string s) => DateOnly.Parse(s);
    private static readonly DateOnly Today = D("2026-12-10");
    private static readonly Guid Daily = Guid.NewGuid(), Other = Guid.NewGuid(), Card = Guid.NewGuid();
    private static readonly RateBook Rates = new([(Today, "USD", 2m)]);

    private static Account Acc(Guid id, string kind, string name = "Alltag") => new(id, null, kind, name, "", "EUR", null, "manual", true, true, null, default, default);
    private static Move Goes(string day, decimal amount, Guid? account = null, bool late = false, string source = "contract", string currency = "EUR", string? from = null) =>
        new(source, Guid.NewGuid(), D(day), "x", amount, currency, late, !(late && amount > 0), true, from is null ? null : D(from), account);

    private static List<ShortAccount> Short(decimal has, params Move[] moves) => Short(Acc(Daily, "current"), has, moves);
    private static List<ShortAccount> Short(Account a, decimal has, params Move[] moves) =>
        ShortAccounts.Of(new ForecastPlan("EUR", Today, Today.AddDays(90), [new(Daily, has, "EUR", false)], moves, Rates, [], [a], [], false));

    [Fact]
    public void An_account_that_will_not_hold_is_named_with_its_first_day_and_the_most_that_is_missing()
    {
        var s = Assert.Single(Short(100m, Goes("2026-12-12", -150m, Daily), Goes("2026-12-14", -30m, Daily), Goes("2026-12-15", 500m, Daily)));
        Assert.Equal((D("2026-12-12"), 80m, "EUR"), (s.Day, s.Missing, s.Currency));
        Assert.Empty(Short(100m, Goes("2026-12-12", -100m, Daily)));                                               // to the last cent is enough
        Assert.Empty(Short(100m, Goes("2026-12-12", -150m, Daily), Goes("2026-12-12", 60m, Daily)));               // one day counts as a whole
        Assert.Empty(Short(100m, Goes("2026-12-25", -150m, Daily)));                                               // more than two weeks away
    }

    [Fact]
    public void It_looks_as_far_as_the_next_salary_when_that_is_more_than_two_weeks_away()
    {
        var pay = Goes("2027-01-08", 2000m, Other);                                                                 // whatever account it goes to
        Assert.Equal(D("2027-01-07"), Short(100m, pay, Goes("2027-01-07", -150m, Daily)).Single().Day);
        Assert.Empty(Short(100m, pay, Goes("2027-01-08", -150m, Daily)));
        Assert.Equal(D("2026-12-24"), Short(100m, Goes("2026-12-15", 2000m, Other), Goes("2026-12-24", -150m, Daily)).Single().Day);      // never less than two weeks
    }

    [Fact]
    public void It_never_warns_on_a_guess_and_never_counts_on_a_late_income()
    {
        Assert.Empty(Short(100m, Goes("2026-12-12", -150m)));                                                       // no account named
        Assert.Empty(Short(100m, Goes("2026-12-12", -150m, Other)));
        Assert.Empty(Short(100m, Goes("2026-12-12", -150m, Daily, source: "budget", from: "2026-12-11")));
        Assert.Empty(Short(100m, Goes("2026-12-12", -150m, Daily, currency: "XTS")));                               // no rate: nothing is known
        Assert.Empty(Short(-20m, Goes("2026-12-12", -150m, Daily)));                                                // overdrawn already
        Assert.Empty(Short(Acc(Daily, "savings"), 100m, Goes("2026-12-12", -150m, Daily)));
        Assert.Empty(Short(Acc(Daily, "current", "PayPal"), 100m, Goes("2026-12-12", -150m, Daily)));
        // a balance that is a week old still counts, an older one says nothing
        List<ShortAccount> From(DateOnly asOf) => ShortAccounts.Of(new ForecastPlan("EUR", Today, Today.AddDays(90), [new(Daily, 100m, "EUR", false, asOf)], [Goes("2026-12-12", -150m, Daily)], Rates, [], [Acc(Daily, "current")], [], false));
        Assert.Single(From(Today.AddDays(-7)));
        Assert.Empty(From(Today.AddDays(-8)));
        Assert.Single(Short(100m, Goes("2026-12-11", 500m, Daily, late: true), Goes("2026-12-12", -150m, Daily)));
        Assert.Equal(25m, Short(50m, Goes("2026-12-12", -150m, Daily, currency: "USD")).Single().Missing);          // 150 dollars at 2 are 75
    }

    private static CardPlan Plan(int paid, int months, decimal rate = 50m, decimal? total = 600m, bool open = true) => new("MOEBELHAUS BEISPIEL", rate, paid, months, 0m, total, D("2026-01-20"), D("2026-11-20"), open, null);
    private static CardOutlook Outlook(string debit, params CardPlan[] plans) => new(Card, "Karte", "", "EUR", D("2026-11-20"), D(debit), 50m, Daily, plans);
    private static OwedMoney? Owed(CardOutlook[] cards, OpenPurchase[]? later = null, ExpectedItem[]? debits = null, ShortAccount[]? shorts = null) => OwedMoney.Of(cards, debits ?? [], later ?? [], shorts ?? [], Rates, "EUR", Today);

    [Fact]
    public void The_months_add_up_to_what_is_still_to_be_paid()
    {
        var o = Owed([Outlook("2026-12-15", Plan(9, 12), Plan(12, 12, open: false))], [new(Guid.NewGuid(), "Buchladen Beispiel", 40m, "EUR", D("2026-12-01"))])!;
        Assert.Equal(190m, o.Total);                                                                                // three rates of 50 and the book
        Assert.Equal([(D("2026-12-01"), 40m), (D("2027-01-01"), 50m), (D("2027-02-01"), 50m), (D("2027-03-01"), 50m)], Owed([Outlook("2026-12-15", Plan(9, 12))], [new(Guid.NewGuid(), "B", 40m, "EUR", D("2026-11-20"))])!.Months.Select(m => (m.Month, m.Amount)));
        Assert.Equal(o.Total, o.Months.Sum(m => m.Amount));
        Assert.All(o.Months, m => Assert.Equal(m.Amount, m.Parts.Sum(p => p.Amount)));                              // every month names its single debits
        Assert.Equal(0m, o.Months[^1].Left);
        Assert.Equal(o.Months.Select(m => m.Amount), Enumerable.Range(0, o.Months.Count).Select(i => o.Lines.Sum(l => l.Pays[i])));       // the picture shows the same sums
        Assert.Equal([10, 11, 12], o.Months.SelectMany(m => m.Parts).Where(p => p.Number > 0).Select(p => p.Number));
        Assert.Equal(2, o.Items.Count);
        Assert.Null(Owed([Outlook("2026-12-15", Plan(12, 12, open: false))]));
        // the picture draws each payment on its own, also what is paid later at once
        Assert.Equal(o.Months.Select(m => (m.Month, m.Amount)), o.Pays.GroupBy(p => new DateOnly(p.Day.Year, p.Day.Month, 1)).OrderBy(g => g.Key).Select(g => (g.Key, g.Sum(p => p.Amount))));
        Assert.Equal(o.Items.Select(i => (i.RefId, i.Rest)).Order(), o.Pays.GroupBy(p => p.Item.RefId).Select(g => (g.Key, g.Sum(p => p.Amount))).Order());
    }

    [Fact]
    public void Months_an_old_statement_leaves_behind_are_not_shown_as_coming_and_a_missing_rate_is_named()
    {
        var o = Owed([Outlook("2026-10-15", Plan(9, 12))])!;                                                        // November has passed: December and January are left to come
        Assert.Equal((D("2026-12-15"), D("2027-01-15")), (o.Items.Single().Next, o.Items.Single().Last));
        Assert.Equal([D("2026-12-01"), D("2027-01-01")], o.Months.Select(m => m.Month));
        var odd = Owed([], [new(Guid.NewGuid(), "B", 40m, "XTS", D("2026-12-01"))])!;
        Assert.Equal((0m, "XTS"), (odd.Total, odd.Missing.Single()));
    }

    [Fact]
    public void The_warning_is_only_that_of_the_account_the_card_is_paid_from()
    {
        ShortAccount mine = new(Daily, "Alltag", "EUR", D("2026-12-15"), 10m), other = new(Other, "Zweites", "EUR", D("2026-12-12"), 10m);
        Assert.Equal(mine, Owed([Outlook("2026-12-15", Plan(9, 12))], shorts: [other, mine])!.Short);
        Assert.Null(Owed([Outlook("2026-12-15", Plan(9, 12))], shorts: [other])!.Short);
    }

    [Fact]
    public void A_purchase_is_open_until_a_debit_paid_it()
    {
        PayLater.Purchase Buy(int day, decimal amount = 30m) => new(Guid.NewGuid(), amount, "EUR", D("2026-11-01").AddDays(day));
        PayLater.Debit Debit(int day) => new(Guid.NewGuid(), 30m, "EUR", D("2026-11-01").AddDays(day), false);
        var (first, second, dear) = (Buy(0), Buy(5), Buy(0, 99m));
        Assert.Equal([dear, second], PayLater.Open([first, second, dear], [], [Debit(30)]).OrderByDescending(p => p.Amount));
        Assert.Empty(PayLater.Open([first, second], [], [Debit(1), Debit(6)]));                                     // paid at once
    }

    [Fact]
    public async Task The_page_and_Start_show_an_open_purchase_only_to_a_person_who_has_paid_later_before()
    {
        FinanceApp.SkipIfMissing();
        static string Day(int ago) => DateTime.Today.AddDays(-ago).ToString("yyyy-MM-dd");
        async Task<string> HtmlAsync(Person p, string url) => WebUtility.HtmlDecode(await (await p.RawGetAsync(url, withCookie: true)).Content.ReadAsStringAsync(CancellationToken.None));
        async Task<Person> NewAsync(bool before)
        {
            var p = await app.NewPersonAsync("ow" + Guid.NewGuid().ToString("N")[..8]);
            var (bank, paypal) = (await p.AccountAsync("Girokonto"), await p.AccountAsync("PayPal"));
            if (before)
            {
                await p.BookingAsync(paypal, Day(70), -25m, "Alter Beispielladen");
                await p.BookingAsync(bank, Day(40), -25m, "PayPal Europe S.a.r.l. et Cie S.C.A.");
                await app.Services.GetRequiredService<TransferService>().PayLaterAsync(p.Id, CancellationToken.None);
            }
            var bought = await p.BookingAsync(paypal, Day(12), -64.90m, "Buchladen Beispiel");
            // the same purchase from a file, under another name, and PayPal settling an earlier one: neither is owed
            var twin = await p.BookingAsync(paypal, Day(12), -64.90m, "BUCHLADEN");
            await p.BookingAsync(paypal, Day(10), -31m, "PayPal (Europe) S.a r.l. et Cie, S.C.A.");
            await app.Db.ExecAsync("update bookings set key = case when id = $1 then 'er:' else 'finanzguru:' end || id where id in ($1, $2)", CancellationToken.None, bought, twin);
            return p;
        }
        var (used, never) = (await NewAsync(true), await NewAsync(false));
        var owed = await HtmlAsync(used, "/owed");
        Assert.Contains("Buchladen Beispiel", owed);
        Assert.DoesNotContain("BUCHLADEN", owed);
        Assert.DoesNotContain("PayPal (Europe)", owed);
        Assert.Contains("href=\"/owed\"", await HtmlAsync(used, "/"));
        Assert.DoesNotContain("Buchladen Beispiel", await HtmlAsync(never, "/owed"));
        Assert.DoesNotContain("href=\"/owed\"", await HtmlAsync(never, "/"));
    }
}
