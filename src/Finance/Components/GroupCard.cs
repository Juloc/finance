using Base.Ui;
using Finance.Accounts;
using Finance.Balances;
using Finance.Banks;
using Finance.Shares;

namespace Finance.Pages;

/// <summary>
/// A group of accounts on Konten (PAGES.md): a white card whose head folds it (the browser's own <c>details</c>: no script needed), with the chevron, the name, how many accounts (quiet, beside the name) and the sum per currency of what they hold; the
/// rows are the accounts, each with a round mark, a link to its list of bookings, the balance(s) and a menu. <paramref name="folded"/> is the person's setting; <paramref name="key"/> names the group for it.
/// <paramref name="info"/> is what the group holds as a whole (the page shows only some of its accounts): its count and its sums. A group that continues from the page before (<paramref name="continued"/>) shows its head again,
/// quietly and open, without a sum of its own and without the tools (the head of the page it started on said them).
/// </summary>
public sealed class GroupCard(string key, string name, IReadOnlyList<AccountDto> accounts, bool folded, bool write, Guid? groupId, string? titleKey, bool openIsListed = false, GroupInfo? info = null, bool continued = false) : IComponent
{
    public void Write(ref Html h)
    {
        if (continued)
        {
            // the rest of a group that stands on the page before: its name again, quietly, and its accounts; it folds with the group above it, not by itself
            h.Open(Tag.Section); h.Class("group-card"u8); h.Class("continued"u8); h.Set(Attr.Data("group"), key);
            h.Open(Tag.Div); h.Class("group-head"u8); h.Class("quiet"u8);
            h.Open(Tag.Span); h.Class("group-name"u8); if (titleKey is not null) h.T(titleKey); else if (name.Length > 0) h.Text(name); else h.T("group.default"); h.Close(Tag.Span);
            h.Close(Tag.Div);
            WriteRows(ref h);
            h.Close(Tag.Section);
            return;
        }
        h.Open(Tag.Details); h.Class("group-card"u8); h.Set(Attr.Data("group"), key); if (openIsListed) h.Flag(Attr.Data("inverse")); if (!folded) h.Flag(Attr.Open);
        h.Open(Tag.Summary); h.Class("group-head"u8);
        Icon.Write(ref h, Ic.Down);
        h.Open(Tag.Span); h.Class("group-name"u8); if (titleKey is not null) h.T(titleKey); else if (name.Length > 0) h.Text(name); else h.T("group.default"); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("group-count"u8); h.Plural("accounts.count", info?.Count ?? accounts.Count); h.Close(Tag.Span);
        // the tools of the group, quiet icons in the head after the count (a click on them does not fold): ONE refresh for all the bank connections its accounts come from (a read is per connection, the post starts each), and the rename, both quiet icons
        var connections = accounts.Where(a => a.Bank is { } b && b.ConnectionId != Guid.Empty).Select(a => a.Bank!.ConnectionId).Distinct().ToList();
        if (write && (connections.Count > 0 || groupId is not null))
        {
            h.Open(Tag.Div); h.Class("group-tools"u8);
            if (connections.Count > 0)
            {
                var fields = new List<(string, string)>(connections.Count + 1) { ("back", "/accounts") };
                foreach (var cid in connections) fields.Add(("id", cid.ToString()));
                PostButton.Write(ref h, "/settings/banks/refresh", "accounts.refresh_group", ButtonKind.Quiet, Ic.Refresh, true, fields.ToArray());
            }
            if (groupId is { } gid) new LinkButton("/accounts/groups/" + gid, "group.rename", ButtonKind.Quiet) { IconName = Ic.Edit, IconOnly = true }.Write(ref h);
            h.Close(Tag.Div);
        }
        if (!openIsListed) { h.Open(Tag.Span); h.Class("group-sum"u8); Sums(ref h, info, accounts); h.Close(Tag.Span); }
        h.Close(Tag.Summary);
        // the head is the one way to fold (the browser's own); the script tells the server through this form, which is never shown
        h.Open(Tag.Div); h.Class("fold-post"u8);
        PostButton.Write(ref h, "/accounts", folded ? "accounts.unfold" : "accounts.fold", ButtonKind.Quiet, folded ? Ic.Plus : Ic.Minus, false, [("do", "fold"), ("group", key), ("folded", (openIsListed ? !folded : folded) ? "0" : "1")]);
        h.Close(Tag.Div);
        WriteRows(ref h);
        h.Close(Tag.Details);
    }

    private void WriteRows(ref Html h)
    {
        // two accounts of a group with one name (a bank's "Extra-Konto") are told apart by the last digits right after the name
        var twins = accounts.GroupBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        new RowList(accounts.Select(a => Row(a, write, twins.Contains(a.Name)))).Write(ref h);
    }

    /// <summary>What the group holds, added per currency (never across currencies: a conversion is a derived value, and a missing rate is no 1:1): the whole group's when it is known, else what the card shows.</summary>
    private static void Sums(ref Html h, GroupInfo? info, IReadOnlyList<AccountDto> accounts)
    {
        var sums = new SortedDictionary<string, decimal>(StringComparer.Ordinal);
        if (info is not null) foreach (var (currency, amount) in info.Sums) sums[currency] = amount;
        else foreach (var a in accounts) foreach (var b in a.Balances) sums[b.Currency] = sums.GetValueOrDefault(b.Currency) + b.Value;
        var first = true;
        foreach (var (currency, sum) in sums)
        {
            if (!first) h.Text(" · ");
            first = false;
            MoneyText.Write(ref h, sum, currency);
        }
    }

    /// <summary>One account: the whole row leads to its bookings.</summary>
    internal static ListRow Row(AccountDto a, bool write, bool twin = false)
    {
        // a depot has no bookings of its own: its row leads to its positions
        var href = a.Kind == "depot" ? "/wealth" : "/accounts/" + a.Id.ToString() + "#today";
        IComponent name = twin && a.IbanLast4 is { } digits
            ? new Piece((ref Html h) => { h.Text(a.Name); h.Text(" "); h.Open(Tag.Span); h.Class("row-twin"u8); h.Text("…"); h.Text(digits); h.Close(Tag.Span); })
            : new Text(a.Name);
        var sub = new Piece((ref Html h) =>
        {
            if (a.Institution.Length > 0) { h.Text(a.Institution); h.Text(" · "); }
            h.T("kind." + a.Kind);
            // the last digits stand once: after the name when the group has twins, else here; when the bank was read is on Bankverbindungen (the line stays short on a phone)
            if (!twin && a.IbanLast4 is { } last) { h.Text(" · …"); h.Text(last); }
        });
        // what is wrong with the bank that fills the account is a line of its own: the line above wraps on a phone, and a warning must not be cut off
        var concern = new Piece((ref Html h) =>
        {
            if (a.Bank is not { } bank || BankConcern.Of(bank, h.Context.Now) is not { } problem) return;
            h.Open(Tag.Span); h.Class("rm"u8); h.Class("bank-concern"u8); h.Class(problem.Tone); Icon.Write(ref h, Ic.Alert);
            if (problem.Days >= 0) h.Plural(problem.Key, problem.Days); else h.T(problem.ShortKey);
            h.Close(Tag.Span);
        });
        var balances = new Piece((ref Html h) =>
        {
            h.Open(Tag.Span); h.Class("row-end"u8);
            if (a.Depot is { } depot)
            {
                MoneyText.Write(ref h, depot.Amount, depot.Currency);
                if (depot.Day is { } day) { h.Open(Tag.Span); h.Class("muted"u8); h.Text(" · "); h.T("accounts.depot_value", "day", PlanText.Day(day)); h.Close(Tag.Span); }
            }
            else if (a.Balances.Count == 0) { h.Open(Tag.Span); h.Class("muted"u8); h.T(a.Kind == "depot" ? "accounts.depot_none" : "accounts.no_balance"); h.Close(Tag.Span); }
            foreach (var b in a.Balances) MoneyText.Write(ref h, b.Value, b.Currency);
            h.Close(Tag.Span);
        });
        return new ListRow(Mark(a.Id, a.Name, a.Kind switch { "savings" => "piggy", "credit_card" => "card", "wallet" or "cash" => "wallet", "depot" => "chart", "loan" => "debt", _ => "bank" }), name, sub, balances) { Href = href, Extra = [concern] };
    }

    internal static Avatar Mark(Guid id, string name, string icon) => new(name) { IconName = icon, Cat = (id.GetHashCode() & 0x7fffffff) % 10 };
}

/// <summary>The accounts other people shared with the person: listed apart, with who owns them and what the person may do, and never added to anything of their own (ARCHITECTURE 17.2).</summary>
public sealed class SharedCard(IReadOnlyList<SharedAccountDto> accounts) : IComponent
{
    public void Write(ref Html h) => new FoldCard("accounts.shared", new RowList(accounts.Select(a => new ListRow(
        GroupCard.Mark(a.Id, a.Name, "bank"), new Text(a.Name),
        new Piece((ref Html w) => { w.T("accounts.shared_by", "name", a.Owner); w.Text(" · "); w.T("share.mode." + a.Mode); }),
        new Piece((ref Html w) => { w.Open(Tag.Span); w.Class("row-end"u8); foreach (var b in a.Balances) MoneyText.Write(ref w, b.Value, b.Currency); w.Close(Tag.Span); }))
        { Href = "/accounts/" + a.Id.ToString() + "#today" }))) { SubText = accounts.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), Open = true }.Write(ref h);
}
