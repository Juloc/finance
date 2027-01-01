using Finance.Transfers;

namespace Finance.Tests;

/// <summary>The hard cases of linking by itself, in one table: each is linked, asked or left alone (ARCHITECTURE 13.2). Invented data only (SEC-06).</summary>
public class TransferHardCasesTests
{
    public const string Linked = "linked", Asked = "asked", Alone = "alone";
    private static readonly DateOnly Day = new(2026, 9, 1);
    private static readonly Guid Giro = Guid.NewGuid(), SaveA = Guid.NewGuid(), SaveB = Guid.NewGuid(), Card = Guid.NewGuid(), PayPal = Guid.NewGuid();
    private static readonly byte[] SaveToken = [1], Foreign = [9];

    private static readonly TransferFacts Facts = new(OwnNames.From(["Erika Muster"]),
        [new(Giro, "current", "Giro", "Nordbank"), new(SaveA, "savings", "Urlaub", "Südbank"), new(SaveB, "savings", "Notgroschen", "Westbank"), new(Card, "credit_card", "Karte", "Kartenwerk"), new(PayPal, "wallet", "PayPal", "")], [SaveToken]);

    private static TransferCandidate Leg(Guid account, decimal amount, string who = "", int day = 0, byte[]? counter = null) =>
        new(Guid.NewGuid(), account, amount, "EUR", Day.AddDays(day), who, counter, account == SaveA ? SaveToken : null, ProviderAccount: account == PayPal, Alone: true);

    private static TransferCandidate Out(string who, decimal amount = 200m, byte[]? counter = null) => Leg(Giro, -amount, who, 0, counter);
    private static TransferCandidate In(Guid account, string who, decimal amount = 200m, int day = 0) => Leg(account, amount, who, day);

    private static string Verdict(IReadOnlyList<TransferCandidate> legs, Dictionary<(Guid, string, bool), Guid?>? rules = null, IReadOnlyCollection<(Guid, Guid)>? refused = null)
    {
        var pairs = Facts.Pairs(legs, rules ?? [], refused ?? []);
        return pairs.Count == 0 ? Alone : pairs.All(p => p.Confidence == TransferPair.Auto) ? Linked : pairs.All(p => p.Confidence != TransferPair.Auto) ? Asked : "mixed";
    }

    public static TheoryData<string, string> Cases => new()
    {
        { "reference of the own account, nothing against it", Linked },
        { "own name out, nothing on the other leg", Linked },
        { "own name at an unknown depot, a friend pays the same", Asked },
        { "own name out with a stranger's reference", Asked },
        { "no evidence, next day, both empty", Asked },
        { "two savings accounts, the same monthly amount, each named", Linked },
        { "two savings accounts, the same monthly amount, not named", Asked },
        { "a partner with the same surname", Asked },
        { "a joint account's holder line", Asked },
        { "a purchase by card scheme and a refund on the card", Asked },
        { "a card settlement", Linked },
        { "a card settlement, the card's leg names a shop", Asked },
        { "a PayPal purchase paid by debit", Linked },
        { "the same amount twice on a day, both named", Linked },
        { "the same amount twice on a day, one partner", Asked },
        { "a pair declined earlier", Alone },
        { "a split booking", Asked },
        { "own name out to a depot not kept here, a tax refund called Gutschrift", Asked },
        { "a booking's kind whose purpose names only the own account and a date", Linked },
        { "own name out, only a booking's kind on the other leg", Linked },
        { "a booking's kind out, own account name on the other leg", Linked },
        { "a booking's kind on both legs", Asked },
        { "a booking's kind beside a real name", Asked },
        { "a friend's money into the provider account and a pay-later debit", Asked },
        { "a funding row with the shop's name and the purchase it paid", Linked },
        { "a funding row with the shop's name and no purchase", Asked },
        { "a funding row the provider names itself", Linked },
        { "a cash withdrawal and a refund taught as incoming", Asked },
        { "a purchase through the provider and a refund taught as incoming", Asked },
        { "a bank's name alone, an own account at that bank", Asked },
        { "a pair the person linked by hand before", Linked },
        { "taught one side, a stranger on the other", Asked },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_case_is_linked_asked_or_left_alone(string name, string expected)
    {
        TransferCandidate[] legs;
        Dictionary<(Guid, string, bool), Guid?>? rules = null;
        List<(Guid, Guid)>? refused = null;
        switch (name)
        {
            case "reference of the own account, nothing against it": legs = [Out("DAUERAUFTRAG", counter: SaveToken), In(SaveA, "")]; break;
            case "own name out, nothing on the other leg": legs = [Out("ERIKA MUSTER"), In(SaveA, "")]; break;
            case "own name at an unknown depot, a friend pays the same": legs = [Out("ERIKA MUSTER"), In(SaveA, "TOM BEISPIEL")]; break;
            case "own name out with a stranger's reference": legs = [Out("ERIKA MUSTER", counter: Foreign), In(SaveB, "")]; break;
            case "no evidence, next day, both empty": legs = [Out(""), In(SaveA, "", day: 1)]; break;
            case "two savings accounts, the same monthly amount, each named": legs = [Out("URLAUB"), Out("NOTGROSCHEN"), In(SaveA, ""), In(SaveB, "")]; break;
            case "two savings accounts, the same monthly amount, not named": legs = [Out(""), Out(""), In(SaveA, ""), In(SaveB, "")]; break;
            case "a partner with the same surname": legs = [Out("MAX MUSTER"), In(SaveA, "")]; break;
            case "a joint account's holder line": legs = [Out("ERIKA MUSTER UND MAX MUSTER"), In(SaveA, "")]; break;
            case "a purchase by card scheme and a refund on the card": legs = [Out("SCHUHHAUS VISA", 49.99m), In(Card, "SCHUHHAUS VISA", 49.99m)]; break;
            case "a card settlement": legs = [Out("KARTENWERK KREDITKARTENABRECHNUNG"), In(Card, "EINZUG")]; break;
            case "a card settlement, the card's leg names a shop": legs = [Out("KREDITKARTENABRECHNUNG"), In(Card, "SCHUHHAUS")]; break;
            case "a PayPal purchase paid by debit": legs = [Out("PAYPAL EUROPE"), In(PayPal, "SPIELESHOP"), Leg(PayPal, -200m, "SPIELESHOP")]; break;
            case "the same amount twice on a day, both named": legs = [Out("URLAUB"), Out("URLAUB"), In(SaveA, ""), In(SaveA, "")]; break;
            case "the same amount twice on a day, one partner": legs = [Out("URLAUB"), Out("URLAUB"), In(SaveA, "")]; break;
            case "own name out, only a booking's kind on the other leg": legs = [Out("ERIKA MUSTER"), In(SaveA, "GUTSCHRIFT 03 2026")]; break;
            case "a booking's kind out, own account name on the other leg": legs = [Out("URLAUB"), In(SaveA, "GUTSCHRIFT")]; break;
            case "a booking's kind on both legs": legs = [Out("DAUERAUFTRAG"), In(SaveA, "EINGANG")]; break;
            case "a booking's kind beside a real name": legs = [Out("ERIKA MUSTER"), In(SaveA, "GUTSCHRIFT ERIKA BEISPIEL")]; break;
            case "a friend's money into the provider account and a pay-later debit": legs = [Out("PAYPAL EUROPE", 50m), In(PayPal, "TOM BEISPIEL", 50m)]; break;
            case "a funding row with the shop's name and the purchase it paid": legs = [Out("PAYPAL EUROPE", 23m), In(PayPal, "SKINPORT", 23m), Leg(PayPal, -23m, "SKINPORT", -1)]; break;
            case "a funding row with the shop's name and no purchase": legs = [Out("PAYPAL EUROPE", 23m), In(PayPal, "SKINPORT", 23m)]; break;
            case "a funding row the provider names itself": legs = [Out("PAYPAL EUROPE", 23m), In(PayPal, "PAYPAL", 23m)]; break;
            case "a cash withdrawal and a refund taught as incoming":
                legs = [Out("", 40m) with { Purpose = "Bargeldauszahlung Geldautomat" }, In(PayPal, "ZALANDO", 40m)];
                rules = new() { [(PayPal, "ZALANDO", true)] = Giro };
                break;
            case "a purchase through the provider and a refund taught as incoming":
                legs = [Out("PAYPAL EUROPE", 40m), In(PayPal, "ZALANDO", 40m)];
                rules = new() { [(PayPal, "ZALANDO", true)] = Giro };
                break;
            case "a bank's name alone, an own account at that bank": legs = [Out("SÜDBANK"), In(SaveA, "")]; break;
            case "own name out to a depot not kept here, a tax refund called Gutschrift": legs = [Out("ERIKA MUSTER", 500m), In(SaveA, "GUTSCHRIFT", 500m) with { Purpose = "Erstattung Finanzamt" }]; break;
            case "a booking's kind whose purpose names only the own account and a date": legs = [Out("URLAUB"), In(SaveA, "GUTSCHRIFT") with { Purpose = "Dauerauftrag Urlaub Erika Muster 01.09.2026" }]; break;
            case "a split booking": legs = [Out("ERIKA MUSTER") with { Split = true }, In(SaveA, "")]; break;
            case "a pair declined earlier":
                legs = [Out("ERIKA MUSTER"), In(SaveA, "")];
                refused = [(legs[1].Id, legs[0].Id)];
                break;
            case "a pair the person linked by hand before":
                legs = [Out("DAUERAUFTRAG"), In(SaveA, "EINGANG", day: 6)];
                rules = new() { [(Giro, "DAUERAUFTRAG", false)] = SaveA, [(SaveA, "EINGANG", true)] = Giro };
                break;
            default:
                legs = [Out("DAUERAUFTRAG"), In(SaveA, "TOM BEISPIEL")];
                rules = new() { [(Giro, "DAUERAUFTRAG", false)] = SaveA };
                break;
        }
        Assert.Equal(expected, Verdict(legs, rules, refused));
    }
}
