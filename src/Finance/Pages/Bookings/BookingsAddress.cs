using Base.Ui;
using Finance.Bookings;

namespace Finance.Pages;

/// <summary>
/// The address of Buchungen: what narrows the list is in the query (so a reload, a link and the back button show the same list, and the analysis can link to the rows of a figure), with the names the JSON of 0.x had.
/// <see cref="Read"/> makes the question of the service from a request; <see cref="Query"/> writes it again, with one part taken out (a chip's link) or the place in the list changed (a way on).
/// </summary>
public static class BookingsAddress
{
    public static BookingsQuery Read(PageContext c, Guid? account) => new(
        account ?? c.QueryGuid("accountId"), Text(c.Query("q")), Text(c.Query("direction")), Day(c.Query("from")), Day(c.Query("to")), Ids(c.Query("categoryIds")), c.QueryGuid("merchantId"), c.QueryGuid("collectionId"), c.QueryGuid("contractId"),
        c.QueryFlag("unconfirmed") == true, c.QueryFlag("transfers") == true, c.QueryFlag("noFuture") == true, c.QueryFlag("counted") == true, c.QueryFlag("uncategorised") == true, Ids(c.Query("accountIds")), c.QueryFlag("notSavings") == true,
        Text(c.Query("after")), Text(c.Query("before")), Min: Amount(c.Query("min")), Max: Amount(c.Query("max")),
        WithContract: c.QueryFlag("withContract") == true, NoTransfers: c.QueryFlag("noTransfers") == true);

    private static string? Text(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
    private static DateOnly? Day(string? v) => DateOnly.TryParseExact(v, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : null;
    /// <summary>An amount as the address has it: a point before the cents, no sign ("50", "12.50"); anything else is no filter.</summary>
    private static decimal? Amount(string? v) => PlanText.TryNum(v, out var d) && d is >= 0 and <= Finance.Money.Limit ? d : null;
    private static Guid[]? Ids(string? v) => string.IsNullOrEmpty(v) ? null : [.. v.Split(',', 50).Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Distinct()];

    /// <summary>The filters of the question as <c>name=value</c> pairs in a fixed order (the place in the list, <c>after</c> and <c>before</c>, is not one). <paramref name="except"/> leaves one name out.</summary>
    public static List<(string Name, string Value)> Pairs(BookingsQuery q, string? except = null)
    {
        var p = new List<(string, string)>();
        void Add(string name, string? value) { if (value is not null && name != except) p.Add((name, value)); }
        Add("accountId", q.AccountId?.ToString());
        Add("q", q.Q);
        Add("direction", q.Direction);
        Add("from", q.From?.ToString("yyyy-MM-dd"));
        Add("to", q.To?.ToString("yyyy-MM-dd"));
        Add("categoryIds", q.CategoryIds is { Length: > 0 } c ? string.Join(',', c) : null);
        Add("merchantId", q.MerchantId?.ToString());
        Add("collectionId", q.CollectionId?.ToString());
        Add("contractId", q.ContractId?.ToString());
        Add("unconfirmed", q.Unconfirmed ? "1" : null);
        Add("transfers", q.Transfers ? "1" : null);
        Add("withContract", q.WithContract ? "1" : null);
        Add("noTransfers", q.NoTransfers ? "1" : null);
        Add("noFuture", q.NoFuture ? "1" : null);
        Add("counted", q.Counted ? "1" : null);
        Add("uncategorised", q.Uncategorised ? "1" : null);
        Add("accountIds", q.AccountIds is { Length: > 0 } a ? string.Join(',', a) : null);
        Add("notSavings", q.NotSavings ? "1" : null);
        Add("min", q.Min?.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
        Add("max", q.Max?.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
        return p;
    }

    /// <summary>The address with the query of <paramref name="q"/> (the account is in the path when the page is the account's, not in the query).</summary>
    public static string Href(string path, BookingsQuery q, string? except = null, string? after = null, string? before = null, bool account = false, (string Name, string Value)? also = null)
    {
        var pairs = Pairs(q, except).Where(x => account || x.Name != "accountId").Select(x => x.Name + "=" + Uri.EscapeDataString(x.Value)).ToList();
        if (also is { } extra) pairs.Add(extra.Name + "=" + Uri.EscapeDataString(extra.Value));
        if (after is not null) pairs.Add("after=" + Uri.EscapeDataString(after));
        if (before is not null) pairs.Add("before=" + Uri.EscapeDataString(before));
        return pairs.Count == 0 ? path : path + "?" + string.Join('&', pairs);
    }
}
