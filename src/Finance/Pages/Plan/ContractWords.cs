using System.Globalization;
using Base.Ui;
using Finance.Contracts;

namespace Finance.Pages;

/// <summary>The words, signs and figures the two pages of Verträge share (the accepted draft "Verträge A").</summary>
internal static class ContractWords
{
    public const string Css = "p/ContractsPage.css";

    public static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    public static string Rhythm(in Html h, string cycle, int interval) => PlanText.CycleWords(h, cycle, interval);

    /// <summary>"25. Dez.", with the year when it is another one and more than three months away or past: a list reads short.</summary>
    public static string Short(in Html h, DateOnly day, DateOnly today)
    {
        var text = BudgetPieces.Day(h, day);
        var far = day.Year != today.Year && (day < today || new DateOnly(day.Year, day.Month, 1) > new DateOnly(today.Year, today.Month, 1).AddMonths(3));
        return far ? text + " " + day.Year.ToString(CultureInfo.InvariantCulture) : text;
    }

    public static string Long(in Html h, DateOnly day) => h.Plain("booking.short_day").Replace("{day}", day.Day.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("{month}", BudgetPieces.Month(h, day), StringComparison.Ordinal) + " " + day.Year.ToString(CultureInfo.InvariantCulture);

    /// <summary>"31. März", with the year only where <see cref="Short"/> would write it.</summary>
    public static string Near(in Html h, DateOnly day, DateOnly today)
    {
        var full = Long(h, day);
        return Short(h, day, today).EndsWith(" " + day.Year.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) || day.Year == today.Year - 1
            ? full : full[..full.LastIndexOf(' ')];
    }

    /// <summary>"Okt. 2026".</summary>
    public static string MonthYear(in Html h, DateOnly day) => BudgetPieces.ShortMonth(h, day) + " " + day.Year.ToString(CultureInfo.InvariantCulture);

    /// <summary>"September", with the year when it is another one.</summary>
    public static string Month(in Html h, DateOnly day, DateOnly today) => BudgetPieces.Month(h, day) + (day.Year == today.Year ? "" : " " + day.Year.ToString(CultureInfo.InvariantCulture));

    public static string Money(in Html h, decimal amount, string currency) => PlanText.Money(h, amount, currency);

    /// <summary>"+3.150,00 €": money that comes in.</summary>
    public static string Plus(in Html h, decimal amount, string currency) => "+" + PlanText.Money(h, amount, currency);

    /// <summary>The colour of a contract: its category's, else one of its own.</summary>
    public static int Colour(ContractRow c, IReadOnlyDictionary<Guid, ContractCategory> categories) =>
        c.CategoryId is { } id && categories.TryGetValue(id, out var cat) && cat.Color is { } colour ? colour % 10 : (c.Id.GetHashCode() & 0x7fffffff) % 10;

    public static string IconOf(Guid? category, IReadOnlyDictionary<Guid, ContractCategory> categories, string fallback) =>
        category is { } id && categories.TryGetValue(id, out var cat) && cat.Icon is { } icon && IconSprite.Has(icon) ? icon : fallback;

    public static void Sign(ref Html h, ContractRow c, IReadOnlyDictionary<Guid, ContractCategory> categories, AvatarSize size = AvatarSize.Tray) =>
        new Avatar(c.Name) { IconName = IconOf(c.CategoryId, categories, Ic.Clock), Cat = Colour(c, categories), Size = size }.Write(ref h);
}
