using Base.Ui;
using Finance.Accounts;

namespace Finance.Pages;

/// <summary>
/// The cards of one page of Konten (LIST-01) and the way on: a card for each group in the order of the person's groups, "Ausgeblendet" after them, the accounts that were shared with the person on the last page, and then "Mehr" (a real
/// link with a cursor in its address; with script the next page is added in place, <see cref="Fragment"/>). A group that goes on from the page before shows its name again, quietly, and no second sum; a group that holds nothing
/// shows where its place in the order is reached, so it can still be filled or deleted.
/// </summary>
public sealed class AccountList(AccountsView view, bool write) : IComponent
{
    /// <summary>Written as the answer of the part that adds the next page in place: the cards and the way on only.</summary>
    public bool Fragment { get; init; }

    private static string Key(Guid? group) => group?.ToString("N") ?? "default";

    public void Write(ref Html h)
    {
        var place = view.Place ?? new(null, false, 0);
        var folded = view.Folded.ToHashSet();
        var defaultGroup = view.Groups.FirstOrDefault(g => g.IsDefault)?.Id;
        var shown = view.Accounts.Where(a => a.IsActive).ToLookup(a => a.GroupId ?? defaultGroup);
        var infos = (view.Infos ?? []).ToDictionary(i => i.GroupId ?? defaultGroup ?? Guid.Empty);
        var hidden = view.Accounts.Where(a => !a.IsActive).ToList();
        var order = view.Groups.Select((g, i) => (g.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var after = place.AfterGroup is { } a && order.TryGetValue(a, out var ai) ? ai : -1;
        // the last group this page reaches: the one of its last row; a page that is the last reaches them all
        var last = view.Next is null || hidden.Count > 0 ? int.MaxValue : view.Accounts.Count > 0 && order.TryGetValue(view.Accounts[^1].GroupId ?? defaultGroup ?? Guid.Empty, out var li) ? li : -1;
        var continued = place.Continues;
        for (var i = 0; i < view.Groups.Count; i++)
        {
            var g = view.Groups[i];
            var members = shown[g.Id].Concat(g.Id == defaultGroup ? shown[null] : []).ToList();
            var empty = !infos.ContainsKey(g.Id);
            if (members.Count == 0 && !(empty && i > after && i <= last && !continued)) continue;
            new GroupCard(Key(g.Id), g.Name, members, folded.Contains(Key(g.Id)), write, g.Id, null, info: infos.GetValueOrDefault(g.Id), continued: continued && members.Count > 0 && i == FirstWithMembers(view.Groups, shown, defaultGroup)).Write(ref h);
        }
        if (view.Groups.Count == 0 && view.Accounts.Any(x => x.IsActive))
            new GroupCard("default", "", [.. shown[null]], folded.Contains("default"), write, null, null, info: infos.GetValueOrDefault(Guid.Empty), continued: continued).Write(ref h);
        if (hidden.Count > 0)
            new GroupCard("hidden-open", "", hidden, !folded.Contains("hidden-open"), write, null, "accounts.hidden", true, new GroupInfo(null, place.Hidden, []), continued && shown.Count == 0).Write(ref h);
        if (view.Shared.Count > 0) new SharedCard(view.Shared).Write(ref h);
        if (view.Next is { } next)
        {
            // the wrapper carries the address of the part that adds the next page in place (data-part); the link inside is the real one
            h.Open(Tag.Div); h.Set(Attr.UrlOf("data-part"), "/accounts/more?after=" + Uri.EscapeDataString(next)); h.Flag(Attr.Data("more"));
            new LinkButton("/accounts?after=" + Uri.EscapeDataString(next), "accounts.next_page", ButtonKind.Quiet) { Wide = true }.Write(ref h);
            h.Close(Tag.Div);
        }
    }

    private static int FirstWithMembers(IReadOnlyList<AccountGroup> groups, ILookup<Guid?, AccountDto> shown, Guid? defaultGroup)
    {
        for (var i = 0; i < groups.Count; i++)
            if (shown[groups[i].Id].Any() || (groups[i].Id == defaultGroup && shown[null].Any())) return i;
        return -1;
    }
}
