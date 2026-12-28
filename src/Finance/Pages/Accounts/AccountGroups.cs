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

    /// <summary>The groups for a list of check boxes. A bank with one account has no head: its row says the bank.</summary>
    public static CheckGroup[] Of<T>(in Html h, IEnumerable<T> all, Func<T, string> bank, Func<T, bool, CheckRow> row)
    {
        var groups = ByBank(all, bank);
        var made = new CheckGroup[groups.Count];
        for (var i = 0; i < made.Length; i++)
        {
            var (name, rows) = groups[i];
            var alone = rows.Count == 1;
            CheckRow[] under = [.. rows.Select(r => row(r, alone))];
            made[i] = alone ? new(null, null, null, true, under)
                : new(null, null, name.Length > 0 ? name : h.Plain("counting.no_bank"), true, under) { Icon = Icon, Cat = Colour(name), Open = true, End = under.Count(r => r.On) + "/" + under.Length };
        }
        return made;
    }

    public const string Icon = "bank";

    public static int Colour(string bank)
    {
        var n = 7u;
        foreach (var c in bank.ToUpperInvariant()) n = n * 31 + c;
        return (int)(n % 10);
    }
}
