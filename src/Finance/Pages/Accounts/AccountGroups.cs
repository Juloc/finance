using Base.Ui;
using Base.Web;
using Finance.Accounts;

namespace Finance.Pages;

/// <summary>The accounts bank by bank, the way they are chosen everywhere: a bank is a head that turns all of its accounts (<see cref="CheckTree"/>).</summary>
internal static class AccountGroups
{
    /// <summary>The banks by name, the accounts without one last; inside a bank the order stays.</summary>
    public static List<(string Bank, List<T> Rows)> ByBank<T>(IEnumerable<T> all, Func<T, string> bank) =>
        [.. all.GroupBy(a => bank(a).Trim(), StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key.Length == 0).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase).Select(g => (g.Key, g.ToList()))];

    /// <summary>The groups for a list of check boxes. A bank with one account has no head: its row carries the plate of the bank.</summary>
    public static List<TickGroup> Of<T>(IEnumerable<T> all, Func<T, string> bank, Func<T, IComponent, Tick> row, Func<T, IComponent> alone)
    {
        return [.. ByBank(all, bank).SelectMany(g => g.Bank.Length > 0 && g.Rows.Count > 1
            ? [new TickGroup(null, g.Bank, true, new BankPlate(g.Bank, true), [.. g.Rows.Select(r => row(r, alone(r)))])]
            : g.Rows.Select(r => TickGroup.Plain(row(r, g.Bank.Length > 0 ? new BankPlate(g.Bank, true) : alone(r)))))];
    }

    public const string Icon = "bank";

    public static int Colour(string bank)
    {
        var n = 7u;
        foreach (var c in bank.ToUpperInvariant()) n = n * 31 + c;
        return (int)(n % 10);
    }
}
