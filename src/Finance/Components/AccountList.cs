using Base.Ui;
using Finance.Accounts;
using Finance.Balances;
using Finance.Banks;

namespace Finance.Pages;

/// <summary>
/// Konten as a list: a group per bank with its sign, its name and what its accounts that count hold, under it a row per account; the depots and the accounts without a bank in groups of their own. The groups add up to the
/// figure on top. The tick is the one of the card, and saving it swaps the figure and the list in place.
/// </summary>
public sealed class AccountList(IReadOnlyList<AccountDto> accounts, bool write, BankPictures pictures) : IComponent
{
    public const string Part = "list";

    /// <summary>Where a tick posts to.</summary>
    public string Action { get; init; } = "/accounts";

    private enum GroupKind { Bank, Depot, Without }

    public void Write(ref Html h)
    {
        var faces = AccountFaces.Of(accounts.Select(a => (a.Id, new AccountFace(a.Name, a.Institution, a.Kind, a.IbanLast4))));
        var groups = accounts.GroupBy(a => a.Kind == "depot" ? (GroupKind.Depot, "") : a.Institution.Trim().Length == 0 ? (GroupKind.Without, "") : (GroupKind.Bank, a.Institution.Trim().ToUpperInvariant()))
            .OrderBy(g => g.Key.Item1).ThenBy(g => g.Key.Item2, StringComparer.CurrentCultureIgnoreCase).ToList();
        h.Open(Tag.Div); h.Class("stack"u8); h.Set(Swap.PartAttr, Part);
        foreach (var g in groups) Group(ref h, g.Key.Item1, [.. g], faces);
        h.Close(Tag.Div);
    }

    /// <summary>What the accounts of a group that count hold together, per currency: a balance, and a depot's value.</summary>
    public static IReadOnlyList<Standing> Sum(IEnumerable<AccountDto> rows) => Standing.Sum([.. rows.Where(a => a.InSum).SelectMany(a =>
        a.Kind != "depot" ? a.Standings : a.Depot is { } d ? [new Standing(d.Currency, d.Amount, 0m, 0)] : [])]);

    private void Group(ref Html h, GroupKind kind, List<AccountDto> rows, IReadOnlyDictionary<Guid, AccountFace> faces)
    {
        var name = kind switch { GroupKind.Depot => h.Plain("accounts.list.depots"), GroupKind.Without => h.Plain("accounts.list.no_bank"), _ => rows[0].Institution.Trim() };
        var sums = Sum(rows);
        var now = h.Context.Now;
        var held = sums.Where(s => s.Booked != 0m).ToList();
        var shown = held.Count > 0 ? held : sums.Take(1).ToList();
        var total = string.Join(" · ", ShownSums(ref h, shown));
        new FoldCard("accounts.connections", PartRow.Rows(rows.Select(a => Row(a, faces[a.Id]))))
        {
            // flush: on a phone the rows need the room of the card's edge
            TitleText = name, Open = true, Flush = true,
            Lead = kind == GroupKind.Bank ? AccountMark.Bank(name, pictures) : PartRow.Tile(kind == GroupKind.Depot ? "chart" : "wallet", 7),
            // at the right of the head on the same line, also on a phone (the card's own values take a line of their own there)
            Actions = [new El(Tag.B, new Text(total))],
            // what is wrong with the bank stands once at its head, not at each of its accounts
            Sub = rows.Select(a => a.Bank).FirstOrDefault(b => b is not null && BankConcern.Of(b, now) is not null) is { } bad ? [BankConcern.Of(bad, now)!.Value.Tag()] : [],
        }.Write(ref h);
    }

    private static List<string> ShownSums(ref Html h, List<Standing> sums)
    {
        var parts = new List<string>(sums.Count);
        foreach (var s in sums) parts.Add(AccountCards.Sum(ref h, s.Booked, s.Currency));
        return parts;
    }

    // the bank stands at the head of the group and the last digits under the name, so the name is the account's alone. One line: sign, name, balance, tick; the name's link covers the row
    internal PartRow Row(AccountDto a, AccountFace face, IComponent? lead = null)
    {
        var action = Action;
        var name = new Piece((ref Html h) => { h.Use(AccountCards.Css); h.Open(Tag.A); h.Class("ak-over"u8); h.Set(Attr.Href, a.Kind == "depot" ? DepotPage.Address(a.Id) : AccountLinks.Page(a.Id)); h.Text(face.Name); h.Close(Tag.A); });
        var sub = new Piece((ref Html h) =>
        {
            var first = true;
            if (a.IbanLast4 is { } last) { PlanText.Dot(ref h, ref first); h.Text("…" + last); }
            if (a.Standings.Count > 0 && a.Standings[0].NotedCount > 0) { PlanText.Dot(ref h, ref first); h.T("accounts.noted", "sum", AccountCards.Noted(ref h, a.Standings[0])); }
            // with a tick beside it the words would say it twice
            if (!a.InSum && !write) { PlanText.Dot(ref h, ref first); h.T("accounts.card.left_out"); }
        });
        var amount = new Piece((ref Html h) =>
        {
            if (a.Depot is { } depot) h.Text(AccountCards.Sum(ref h, depot.Amount, depot.Currency));
            else if (a.Standings.Count == 0) h.T(a.Kind == "depot" ? "accounts.depot_none" : "accounts.no_balance");
            else h.Text(string.Join(" · ", ShownSums(ref h, [.. a.Standings])));
        });
        var tick = !write ? null : new Piece((ref Html h) =>
        {
            h.Open(Tag.Span); h.Class("ak-key"u8);
            TickButton.Write(ref h, action, a.InSum, "accounts.counts", null, [("name", a.Name)], [("do", "count"), ("id", a.Id.ToString())], ["sum", Part]);
            h.Close(Tag.Span);
        });
        return new PartRow(lead ?? new Avatar(a.Name) { IconName = AccountRows.KindIcon(a.Kind), Cat = AccountRows.Colour(a.Id), Square = true }, name, sub, amount)
        {
            Tick = tick,
        };
    }
}
