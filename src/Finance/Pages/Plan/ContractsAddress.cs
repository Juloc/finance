using Base.Ui;
using Finance.Contracts;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// The address of Verträge: what narrows and orders the list is in the query, so a reload, a link and the back button show the same list. The names are those of <see cref="ContractsQuery"/>; a filter of several values
/// may stand as one list with commas or once per value (a form of several choices sends it so). A value nobody could have chosen (a state or an order that does not exist, no id) is no filter, so an old or mistyped
/// link shows the list and no error. <c>needs=all</c> opens all hints.
/// </summary>
public static class ContractsAddress
{
    public const string Path = "/contracts";

    public static ContractsQuery Read(PageContext c) => new(
        One(c.Query("state"), ContractStore.States), string.IsNullOrWhiteSpace(c.Query("q")) ? null : c.Query("q")!.Trim(), Ids(Joined(c, "accountIds")), Ids(Joined(c, "categoryIds")),
        Several(Joined(c, "cycles"), ContractInput.IsCycle), One(c.Query("group"), ContractGroups.Kinds));

    public static bool AllNeeds(PageContext c) => c.Query("needs") == "all";

    private static string Joined(PageContext c, string name) => string.Join(',', c.QueryAll(name));
    private static string? One(string? v, string[] known) => v is not null && known.Contains(v) ? v : null;
    private static string? Several(string? v, Func<string, bool> fits) => v?.Split(',', 50, StringSplitOptions.TrimEntries).Where(fits).Distinct().ToArray() is { Length: > 0 } some ? string.Join(',', some) : null;
    private static string? Ids(string? v) => Several(v, x => Guid.TryParse(x, out _));

    /// <summary>The filters and the order as <c>name=value</c> pairs in a fixed order; the order of the due day is the usual one and is left out.</summary>
    public static List<(string Name, string Value)> Pairs(ContractsQuery q, bool allNeeds = false)
    {
        var p = new List<(string, string)>();
        void Add(string name, string? value) { if (value is not null) p.Add((name, value)); }
        Add("state", q.State);
        Add("q", q.Q);
        Add("accountIds", q.AccountIds);
        Add("categoryIds", q.CategoryIds);
        Add("cycles", q.Cycles);
        Add("group", q.Group == ContractGroups.Due ? null : q.Group);
        Add("needs", allNeeds ? "all" : null);
        return p;
    }

    public static string Href(ContractsQuery q, bool allNeeds = false) => Pairs(q, allNeeds) is { Count: > 0 } pairs ? Path + "?" + string.Join('&', pairs.Select(x => x.Name + "=" + Uri.EscapeDataString(x.Value))) : Path;
}
