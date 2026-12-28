using System.Net;
using System.Text.RegularExpressions;
using Finance.Analysis;
using Finance.Pages;
using Finance.Rates;

namespace Finance.Tests;

/// <summary>"Geldfluss" (ARCHITECTURE 16.1): both sides of the picture hold the same sum in every case, the small parts stay in it, and the areas are as large as the amounts. Invented figures only.</summary>
public class MoneyFlowTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly PeriodDto Month = new("month", new(2026, 11, 1), new(2026, 11, 30), new(2026, 11, 30), false);

    private static Total T(decimal amount) => new Sum("EUR").Add(new RateBook([]).Convert(amount, "EUR", "EUR", new(2026, 11, 30))).Total();

    private static LookCategory Cat(decimal total, IReadOnlyList<LookMerchant>? merchants = null, params decimal[] children)
    {
        var id = Guid.NewGuid();
        return new(id, total, null, null, merchants ?? [], [], [.. children.Select(c => new CategoryNode(Guid.NewGuid(), id, TotalDto.From(T(c)), null, 1, []))], [id]);
    }

    private static AnalysisLookData Look(decimal[] income, decimal spending, LookCategory[] categories, decimal aside = 0, decimal? debt = null)
    {
        var sum = income.Sum();
        var figures = new Finance.Analysis.Figures(T(sum), T(spending), T(sum - spending), T(aside), null, debt is { } d ? T(d) : null);
        return new(Month, null, "EUR", figures, null, [], Month.From, categories, [], [], [], 0, [], [.. income.Select(i => new LookIncome(Guid.NewGuid(), null, i))]);
    }

    private static decimal Of(IReadOnlyList<FlowPart> parts, string kind) => parts.Where(p => p.Kind == kind).Sum(p => p.Amount);

    private static void Balanced(MoneyFlow f) => Assert.Equal(f.From.Sum(p => p.Amount), f.To.Sum(p => p.Amount));

    [Fact]
    public void What_is_left_what_was_set_aside_and_the_debt_stand_beside_the_categories()
    {
        var f = MoneyFlow.Of(Look([2000m, 500m], 1200.50m, [Cat(900m), Cat(300.50m)], aside: 400m, debt: 150m));
        Balanced(f);
        Assert.Equal((2500m, 749.50m, 400m, 150m), (f.Total, Of(f.To, FlowPart.Left), Of(f.To, FlowPart.SetAside), Of(f.To, FlowPart.Debt)));
        Assert.DoesNotContain(f.From, p => p.Kind is FlowPart.Balance or FlowPart.Refund);
    }

    [Fact]
    public void More_spent_than_came_in_is_taken_from_the_balance_also_without_any_income()
    {
        var over = MoneyFlow.Of(Look([1000m], 1300m, [Cat(1300m)], aside: 100m));
        Balanced(over);
        Assert.Equal((400m, 0m), (Of(over.From, FlowPart.Balance), Of(over.To, FlowPart.Left)));
        var none = MoneyFlow.Of(Look([], 80m, [Cat(80m)]));
        Balanced(none);
        Assert.Equal(FlowPart.Balance, Assert.Single(none.From).Kind);
        Assert.Equal(0m, MoneyFlow.Of(Look([], 0m, [])).Total);
    }

    [Fact]
    public void Refunds_beyond_what_a_category_spent_are_a_part_of_their_own()
    {
        // 100 and 40 spent, a third category got 30 back and shows 0: the figure is 110, the categories add up to 140
        var f = MoneyFlow.Of(Look([500m], 110m, [Cat(100m), Cat(40m), Cat(0m)]));
        Balanced(f);
        Assert.Equal((30m, 390m), (Of(f.From, FlowPart.Refund), Of(f.To, FlowPart.Left)));
        Assert.Equal(2, f.To.Count(p => p.Kind == FlowPart.Category));      // nothing with 0
    }

    [Fact]
    public void Many_small_parts_are_one_and_can_be_looked_into()
    {
        var categories = Enumerable.Range(1, 14).Select(i => Cat(i * 10m)).ToArray();
        var look = Look([.. Enumerable.Range(1, 8).Select(i => i * 200m)], 1050m, categories);
        var f = MoneyFlow.Of(look);
        Balanced(f);
        Assert.Equal((MoneyFlow.MostFrom, MoneyFlow.MostTo + 1), (f.From.Count, f.To.Count));
        Assert.Equal(1050m, f.To.Where(p => p.Kind != FlowPart.Left).Sum(p => p.Amount));
        var rest = MoneyFlow.Rest(look);
        Assert.Equal(Of(f.To, FlowPart.Rest), rest.Sum(c => c.Total));
        Balanced(MoneyFlow.Of(rest));
        Assert.Empty(MoneyFlow.Rest(Look([100m], 90m, [Cat(50m), Cat(40m)])));
    }

    [Fact]
    public void A_category_is_its_subcategories_and_what_it_holds_itself_or_its_merchants()
    {
        var tree = MoneyFlow.Inside(Cat(100m, null, 60m, 25m));
        Balanced(tree);
        Assert.Equal((85m, 15m), (Of(tree.To, FlowPart.Category), Of(tree.To, FlowPart.Own)));
        var refunded = MoneyFlow.Inside(Cat(50m, null, 70m));       // the category itself got 20 back
        Balanced(refunded);
        Assert.Equal(20m, Of(refunded.From, FlowPart.Refund));
        var day = new DateOnly(2026, 11, 5);
        var merchants = MoneyFlow.Inside(Cat(30m, [new(Guid.NewGuid(), 1, day, 35m), new(null, 1, day, 5m), new(Guid.NewGuid(), 1, day, -10m)]));
        Balanced(merchants);
        Assert.Equal((35m, 5m, 10m), (Of(merchants.To, FlowPart.Merchant), Of(merchants.To, FlowPart.NoMerchant), Of(merchants.From, FlowPart.Refund)));
    }

    [Theory]
    [InlineData(700, 440)]
    [InlineData(300, 540)]
    public void The_areas_are_as_large_as_the_shares_and_do_not_overlap(double width, double height)
    {
        double[] shares = [0.02, 0.4, 0.25, 0.13, 0.1, 0.06, 0.04];
        var places = FlowAreas.Cut(shares, width, height);
        for (var i = 0; i < places.Length; i++)
        {
            var p = places[i];
            Assert.True(p.X >= 0 && p.Y >= 0 && p.X + p.W <= width + 0.01 && p.Y + p.H <= height + 0.01);
            Assert.InRange(p.W * p.H, shares[i] * width * height - (p.W + p.H + 8) * 4, shares[i] * width * height + 0.01);       // less the gap beside it
            for (var j = 0; j < i; j++)
                Assert.True(p.X + p.W <= places[j].X + 0.01 || places[j].X + places[j].W <= p.X + 0.01 || p.Y + p.H <= places[j].Y + 0.01 || places[j].Y + places[j].H <= p.Y + 0.01);
        }
        Assert.Single(FlowAreas.Cut([1], width, height));
    }

    [Fact]
    public async Task The_page_shows_the_figures_of_the_analysis_and_never_another_persons()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("a" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync("Giro");
        var tree = (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().ToDictionary(c => c.GetProperty("key").GetString()!, c => c.GetProperty("id").GetGuid());
        foreach (var (day, amount, category) in new[] { ("2026-11-03", -130m, tree["food"]), ("2026-11-04", -45m, tree["food.groceries"]), ("2026-11-05", -60m, tree["leisure"]) })
        {
            var id = await p.BookingAsync(account, day, amount, "Posten Beispiel");
            await p.OkAsync(p.Put($"/api/bookings/{id}/category", new { categoryId = category }));
        }
        await p.BookingAsync(account, "2026-11-15", 1000m, "Gehalt Beispiel");
        const string address = "/analysis/flow/p%3Dcustom%26from%3D2026-11-01%26to%3D2026-11-30";

        var whole = await PageAsync(p, address);
        foreach (var amount in new[] { "1.000 €", "235 €", "765 €", "175 €", "60 €" }) Assert.Contains(amount, whole);
        Assert.Contains("?in=" + tree["food"].ToString("D"), whole);
        Assert.DoesNotContain("name=\"look\"", whole.Replace("&quot;", "\""));       // the looks are an administrator's

        var inside = await PageAsync(p, address + "?in=" + tree["food"].ToString("D"));
        Assert.Contains("45 €", inside);        // the subcategory
        Assert.Contains("130 €", inside);       // what the category holds itself
        Assert.DoesNotContain("1.000 €", inside);

        // a category the period does not hold, nonsense, and the small ones when there are none: the whole picture
        foreach (var what in new[] { Guid.NewGuid().ToString("D"), "none", "rest", "x\"><b>" }) Assert.Contains("1.000 €", await PageAsync(p, address + "?in=" + Uri.EscapeDataString(what)));

        var stranger = await app.NewPersonAsync("b" + Guid.NewGuid().ToString("N")[..8]);
        Assert.DoesNotContain("235 €", await PageAsync(stranger, address + "?in=" + tree["food"].ToString("D")));

        // the window "Zeitraum" leads back to this page
        Assert.Matches(new Regex("/analysis/choose/period\\?q=[^\"]*page=flow"), WebUtility.HtmlDecode(whole));
    }

    private static async Task<string> PageAsync(Person p, string path)
    {
        var r = await p.RawGetAsync(path, withCookie: true);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return (await r.Content.ReadAsStringAsync(CancellationToken.None)).Replace("\u202f", " ").Replace("\u00a0", " ").Replace("&#160;", " ").Replace("&nbsp;", " ");
    }
}
