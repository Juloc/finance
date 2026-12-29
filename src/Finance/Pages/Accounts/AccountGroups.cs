using Base.Ui;
using Base.Web;
using Finance.Services;

namespace Finance.Pages;

/// <summary>The accounts bank by bank, the way they are chosen everywhere: a bank is a head that turns all of its accounts (<see cref="CheckTree"/>).</summary>
internal static class AccountGroups
{
    /// <summary>The banks by name, the accounts without one last; inside a bank the order stays.</summary>
    public static List<(string Bank, List<T> Rows)> ByBank<T>(IEnumerable<T> all, Func<T, string> bank) =>
        [.. all.GroupBy(a => bank(a).Trim(), StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key.Length == 0).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase).Select(g => (g.Key, g.ToList()))];

    public const string Icon = "bank";

    public static int Colour(string bank)
    {
        var n = 7u;
        foreach (var c in bank.ToUpperInvariant()) n = n * 31 + c;
        return (int)(n % 10);
    }
}

/// <summary>Accounts to tick in a list that stands in the page: the rows of every choice of accounts (<see cref="Picks.Accounts"/>), a box that turns a whole bank, and the search.</summary>
internal sealed class AccountChecks(string name, string labelKey, FormState state, IReadOnlyList<ChoiceName> accounts, IReadOnlySet<Guid> on, Finance.Banks.BankPictures pictures) : IComponent
{
    /// <summary>False where a heading of the page says it already.</summary>
    public bool Titled { get; init; } = true;

    public void Write(ref Html h) =>
        new CheckTree(name, labelKey, Picks.Accounts(in h, accounts, accounts.Select(a => a.Id).ToHashSet(), pictures: pictures)) { State = state, Selected = [.. on.Select(a => a.ToString("D"))], Titled = Titled }.Write(ref h);
}
