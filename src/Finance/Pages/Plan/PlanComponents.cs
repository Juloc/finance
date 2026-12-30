using System.Globalization;
using Base.Core;
using Base.Ui;
using Finance.Contracts;

namespace Finance.Pages;

/// <summary>Planung is one place with four pages: the capsule on top of each says which one this is (PAGES.md).</summary>
public sealed class PlanCapsule(string current) : IComponent
{
    public void Write(ref Html h) =>
        new Capsule("plan.title", new NavLink("/contracts", "plan.contracts", current == "contracts"), new NavLink("/budgets", "plan.budgets", current == "budgets"), new NavLink("/goals", "plan.goals", current == "goals"), new NavLink("/forecast", "plan.forecast", current == "forecast")).Write(ref h);
}

/// <summary>The quiet way from the forecast and from Verträge to the planned transfers.</summary>
internal static class TransferLink
{
    public static IComponent Row => PartRow.Rows([new PartRow(PartRow.Tile(Ic.Repeat, 1), new T("transfer.title"), new T("transfer.row_sub")) { Href = "/transfers" }]);
}

/// <summary>The words and figures the pages of Planung share: a day as the lists write it, a rhythm in words, a mark that sits in the second line of a row.</summary>
public static class PlanText
{
    public static string Day(DateOnly day) => day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

    /// <summary>"monatlich" for every month, "alle 3 Monate" for every third.</summary>
    public static void Cycle(ref Html h, string cycle, int interval)
    {
        if (interval == 1) h.T("cycle." + cycle); else h.T("cycle.every." + cycle, "n", interval.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>The words of <see cref="Cycle"/> as text, for a title.</summary>
    public static string CycleWords(in Html h, string cycle, int interval) =>
        interval == 1 ? h.Plain("cycle." + cycle) : h.Plain("cycle.every." + cycle).Replace("{n}", interval.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    /// <summary>The next part of a second line: a middle dot between the parts.</summary>
    public static void Dot(ref Html h, ref bool first)
    {
        if (!first) h.Text(" · ");
        first = false;
    }

    /// <summary>The round mark of a contract or a budget: its first letter on a colour taken from its id, so the same one always looks the same.</summary>
    public static void Mark(ref Html h, string name, Guid id, string? icon = null, AvatarSize size = AvatarSize.Row) =>
        new Avatar(name) { IconName = icon, Cat = (id.GetHashCode() & 0x7fffffff) % 10, Size = size }.Write(ref h);

    /// <summary>An amount as the server writes it in its answers (<c>MoneyJson.Text</c>: a point, no grouping), read with the one parser of the app.</summary>
    public static decimal Num(string text) => ImportNumber.Parse(text, ImportNumber.ThreeDigitTail.Decimal);

    public static bool TryNum(string? text, out decimal value)
        => ImportNumber.TryParse(text, ImportNumber.ThreeDigitTail.Decimal, out value);

    /// <summary>The amount of a payment with its sign: a payment that comes in with a plus.</summary>
    public static decimal Signed(string direction, string amount) => (direction == "income" ? 1m : -1m) * PlanText.Num(amount);

    private static readonly NumberFormatInfo German = new() { NumberDecimalSeparator = ",", NumberGroupSeparator = "." }, English = NumberFormatInfo.InvariantInfo;

    /// <summary>A number as a sentence says it, the comma in German: the server runs without culture data, so "de-DE" cannot be made and the comma is set by hand.</summary>
    public static string Number(bool german, decimal value, string format) => value.ToString(format, german ? German : English);

    /// <summary>"20,8 % teurer" for a rise, "20,8 % günstiger" for a fall: the word says the direction, so the figure has no sign.</summary>
    public static string PriceChange(in Html h, decimal percent) =>
        h.Plain(percent < 0 ? "contract.price_down" : "contract.price_up").Replace("{percent}", Number(h.Texts.Language == "de", Math.Abs(percent), "0.#"), StringComparison.Ordinal);

    /// <summary>An amount as a sentence says it ("1.234,56 €"): two decimals, the sign of the currency after it, in the language of the request (written by hand: the app may run without globalization data).</summary>
    public static string Money(in Html h, decimal amount, string currency) => MoneyText.Minus(Money(h.Texts.Language == "de", amount, currency));

    /// <summary>The same for a text written outside a request (a reader's purpose): German or English by the flag.</summary>
    public static string Money(bool german, decimal amount, string currency) => amount.ToString("#,##0.00", german ? German : English) + " " + MoneyText.Sign(currency);

    /// <summary>An amount in whole units ("142.350 €"): the headline of a net worth, rounded only here, at the display.</summary>
    public static string Whole(in Html h, decimal amount, string currency) => Whole(h.Texts.Language, amount, currency);

    /// <summary>The same by the language alone, for a closure (a lambda cannot hold the <c>ref</c> writer).</summary>
    public static string Whole(string language, decimal amount, string currency) => decimal.Round(amount, 0, MidpointRounding.AwayFromZero).ToString("#,##0", language == "de" ? German : English).Replace('-', '−') + " " + MoneyText.Sign(currency);

    /// <summary>A line of amounts set side by side ("Zinsen 2.717 € · Tilgung 3.043 €") that breaks after a "·" only: an amount never parts from its sign or its word.</summary>
    public static string Together(string line) => line.Replace(' ', '\u00a0').Replace("·\u00a0", "· ", StringComparison.Ordinal);

    /// <summary>A period of a budget as a line says it: "01.12. – 31.12.2026".</summary>
    public static string Period(DateOnly from, DateOnly to) => from.ToString("dd.MM.", CultureInfo.InvariantCulture) + " – " + to.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

    /// <summary>A day field as the forms of the app post it, or null.</summary>
    public static DateOnly? ReadDay(string? text) => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}
