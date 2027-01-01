using Finance.Transfers;

namespace Finance.Tests;

/// <summary>What is certain enough to link by itself, and what must stay a question (ARCHITECTURE 13.2). Invented data only (SEC-06).</summary>
public class TransferEvidenceTests
{
    private static readonly DateOnly Day = new(2026, 9, 1);
    private static readonly Guid Giro = Guid.NewGuid(), Save = Guid.NewGuid(), Card = Guid.NewGuid();
    private static readonly Dictionary<(Guid, string, bool), Guid?> NoRules = [];

    private static readonly TransferFacts Facts = new(OwnNames.From(["Erika Maria Muster"]),
        [new(Giro, "current", "Giro", "Nordbank"), new(Save, "savings", "Tagesgeld", "Südbank"), new(Card, "credit_card", "Karte", "Kartenwerk")], []);

    private static TransferCandidate Leg(Guid account, decimal amount, int day = 0, string norm = "", byte[]? counter = null) =>
        new(Guid.NewGuid(), account, amount, "EUR", Day.AddDays(day), norm, counter, Alone: true);

    private static string? Found(TransferCandidate a, TransferCandidate b) => Facts.Pairs([a, b], NoRules, []).SingleOrDefault()?.Confidence;

    [Theory]
    [InlineData("ERIKA MARIA MUSTER", true)]
    [InlineData("MUSTER ERIKA", true)]
    [InlineData("ERIKA MUSTER", true)]
    [InlineData("FRAU ERIKA MUSTER", true)]
    [InlineData("MUSTER", false)]
    [InlineData("ERIKA", false)]
    [InlineData("ERIKA MARIA", false)]
    [InlineData("MAX MUSTER", false)]
    [InlineData("ERIKA MUSTER UND MAX MUSTER", false)]
    public void The_own_name_in_any_order_and_never_by_a_part(string text, bool own) => Assert.Equal(own, OwnNames.From(["Erika Maria Muster"]).Is(text));

    [Fact]
    public void Evidence_links_over_a_weekend()
    {
        Assert.Equal(TransferPair.Auto, Found(Leg(Giro, -500m, norm: "ERIKA MUSTER"), Leg(Save, 500m, 5)));
        Assert.Equal(TransferPair.Auto, Found(Leg(Giro, -500m, norm: "TAGESGELD"), Leg(Save, 500m, 4)));
        Assert.Equal(TransferPair.Auto, Found(Leg(Giro, -320m, norm: "KARTENWERK KREDITKARTENABRECHNUNG"), Leg(Card, 320m, 2)));
        Assert.Null(Found(Leg(Giro, -500m, norm: "ERIKA MUSTER"), Leg(Save, 500m, 6)));
    }

    [Fact]
    public void Nothing_that_could_be_spending_is_linked_by_itself()
    {
        // the rent to a landlord, and a friend paying the same amount back the same day
        Assert.NotEqual(TransferPair.Auto, Found(Leg(Giro, -800m, norm: "HAUSVERWALTUNG KIEL", counter: [1]), Leg(Save, 800m, norm: "TOM BEISPIEL", counter: [2])));
        Assert.NotEqual(TransferPair.Auto, Found(Leg(Giro, -800m, counter: [1]), Leg(Save, 800m)));
        // a refund to the card beside a purchase of the same amount
        Assert.NotEqual(TransferPair.Auto, Found(Leg(Giro, -49.90m, norm: "BUCHLADEN"), Leg(Card, 49.90m, norm: "SCHUHHAUS")));
        Assert.NotEqual(TransferPair.Auto, Found(Leg(Giro, -49.90m), Leg(Card, 49.90m)));
        // a salary that equals a purchase
        Assert.NotEqual(TransferPair.Auto, Found(Leg(Card, -2100m, norm: "AUTOHAUS"), Leg(Giro, 2100m, norm: "BEISPIEL GMBH", counter: [3])));
        // the same amount twice in the month, no evidence
        Assert.NotEqual(TransferPair.Auto, Found(Leg(Giro, -50m) with { Alone = false }, Leg(Save, 50m)));
    }

    [Fact]
    public void Two_of_one_amount_each_way_are_matched_in_order_of_time_and_an_odd_count_is_a_question()
    {
        var (a, b) = (Leg(Giro, -100m, norm: "ERIKA MUSTER"), Leg(Giro, -100m, norm: "ERIKA MUSTER"));
        var (c, d) = (Leg(Save, 100m, 1), Leg(Save, 100m, 1));
        Assert.Equal(2, Facts.Pairs([a, b, c, d], NoRules, []).Count(p => p.Confidence == TransferPair.Auto));
        Assert.Equal(TransferPair.High, Assert.Single(Facts.Pairs([a, b, c], NoRules, [])).Confidence);
        Assert.Empty(Facts.Pairs([a, c], NoRules, [(c.Id, a.Id)]));
    }

    [Fact]
    public void One_side_alone_is_asked_once()
    {
        var older = Leg(Giro, -200m, norm: "ERIKA MUSTER");
        var newer = Leg(Giro, -250m, 30, "ERIKA MUSTER");
        TransferCandidate[] all = [older, newer, Leg(Giro, -100m, norm: "WELT SPARPLAN"), Leg(Giro, -30m, norm: "BUCHLADEN")];

        var asked = Facts.OneSided(all, new HashSet<(Guid, string, bool)>(), new HashSet<Guid>());

        Assert.Equal([newer.Id, all[2].Id], asked.Select(x => x.Id));
        Assert.Single(Facts.OneSided(all, new HashSet<(Guid, string, bool)> { (Giro, "ERIKA MUSTER", false) }, new HashSet<Guid>()));
    }
}
