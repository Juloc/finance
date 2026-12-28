using System.Globalization;
using Base.Ui;
using Finance.Bookings;
using Finance.Cards;

namespace Finance.Pages;

/// <summary>Where the instalment purchases of a card stand, a part of the page of its account (ARCHITECTURE 14.15), and how one is said in words.</summary>
internal static class CardWords
{
    /// <summary>What follows <c>/accounts/{id}</c>.</summary>
    public const string Part = "/details?part=rates";

    public static string Href(Guid account) => "/accounts/" + account.ToString() + Part;

    public static string Number(int n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>"MOEBELHAUS BEISPIEL" as the lists of bookings write it.</summary>
    public static string Merchant(string text) => CounterpartyName.Shown(null, text);

    /// <summary>"160,00 €", with "etwa" when the last rate is not known to the cent.</summary>
    public static string Left(ref Html h, decimal amount, bool about, string currency) => (about ? h.Plain("cards.about") + " " : "") + PlanText.Money(h, amount, currency);

    /// <summary>"In 3 Raten, noch 160,00 €", or that all of them are paid.</summary>
    public static string Of(ref Html h, CardPlan p, string currency) => h.Plain(p.Open ? "cards.in_rates" : "cards.in_rates_done")
        .Replace("{n}", Number(p.Months), StringComparison.Ordinal).Replace("{sum}", Left(ref h, p.Rest, p.About, currency), StringComparison.Ordinal);
}
