using Base.Ui;
using Finance.Contracts;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// The address of Verträge: what narrows and groups the list is in the query, so a reload, a link and the back button show the same list. The names are those of <see cref="ContractsQuery"/>. A value nobody could have chosen
/// (a state or a grouping that does not exist, no id) is no filter, so an old or mistyped link shows the list and no error.
/// </summary>
public static class ContractsAddress
{
    public const string Path = "/contracts";

    public static ContractsQuery Read(PageContext c) => new(
        One(c.Query("state"), ContractStore.States), string.IsNullOrWhiteSpace(c.Query("q")) ? null : c.Query("q")!.Trim(), Ids(c.Query("accountIds")), Ids(c.Query("categoryIds")),
        Several(c.Query("cycles"), ContractInput.IsCycle), One(c.Query("group"), ContractGroups.Kinds));

    private static string? One(string? v, string[] known) => v is not null && known.Contains(v) ? v : null;
    private static string? Several(string? v, Func<string, bool> fits) => v?.Split(',', 50, StringSplitOptions.TrimEntries).Where(fits).Distinct().ToArray() is { Length: > 0 } some ? string.Join(',', some) : null;
    private static string? Ids(string? v) => Several(v, x => Guid.TryParse(x, out _));

    /// <summary>The filters and the grouping as <c>name=value</c> pairs in a fixed order.</summary>
    public static List<(string Name, string Value)> Pairs(ContractsQuery q)
    {
        var p = new List<(string, string)>();
        void Add(string name, string? value) { if (value is not null) p.Add((name, value)); }
        Add("state", q.State);
        Add("q", q.Q);
        Add("accountIds", q.AccountIds);
        Add("categoryIds", q.CategoryIds);
        Add("cycles", q.Cycles);
        Add("group", q.Group);
        return p;
    }

    public static string Href(ContractsQuery q) => Pairs(q) is { Count: > 0 } pairs ? Path + "?" + string.Join('&', pairs.Select(x => x.Name + "=" + Uri.EscapeDataString(x.Value))) : Path;
}
