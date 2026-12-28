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

    /// <summary>The rows for a list of check boxes. A bank with one account has no head: its row carries the plate of the bank.</summary>
    public static List<PickRow> Of<T>(IEnumerable<T> all, Func<T, string> bank, Func<T, PickRow> row) =>
        [.. ByBank(all, bank).SelectMany(g => g.Bank.Length > 0 && g.Rows.Count > 1
            ? [new PickRow("bank-" + g.Bank, g.Bank) { Sign = new BankPlate(g.Bank, true), Choosable = false }, .. g.Rows.Select(r => row(r) with { ParentId = "bank-" + g.Bank })]
            : g.Rows.Select(r => g.Bank.Length > 0 ? row(r) with { Sign = new BankPlate(g.Bank, true) } : row(r)))];

    public const string Icon = "bank";

    public static int Colour(string bank)
    {
        var n = 7u;
        foreach (var c in bank.ToUpperInvariant()) n = n * 31 + c;
        return (int)(n % 10);
    }
}

/// <summary>Choosing accounts, the same everywhere: bank by bank with the bank's sign, what each is under its name, a box that turns a whole bank, and the search.</summary>
internal sealed class AccountChecks(string name, string labelKey, FormState state, IReadOnlyList<(Guid Id, string Name, string Bank, string Kind)> accounts, IReadOnlySet<Guid> on) : IComponent
{
    /// <summary>False where a heading of the page says it already.</summary>
    public bool Titled { get; init; } = true;

    public void Write(ref Html h)
    {
        var kinds = new Dictionary<string, string>();
        foreach (var a in accounts) kinds.TryAdd(a.Kind, h.Plain("kind." + a.Kind));
        new CheckTree(name, labelKey, AccountGroups.Of(accounts, a => a.Bank, a => new PickRow(a.Id.ToString("D"), a.Name)
        {
            Icon = AccountRows.KindIcon(a.Kind), Colour = a.Bank.Length > 0 ? BankLook.Tone(a.Bank) : AccountRows.Colour(a.Id), Sub = kinds[a.Kind],
        }))
        { State = state, Selected = [.. on.Select(a => a.ToString("D"))], Titled = Titled }.Write(ref h);
    }
}
