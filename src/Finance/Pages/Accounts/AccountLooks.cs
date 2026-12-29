using System.Globalization;
using Base.Ui;
using Finance.Accounts;
using Finance.Balances;
using Finance.Banks;

namespace Finance.Pages;

/// <summary>The looks B (one table over all) and C (by what the money is for) of the accounts as a list; A is <see cref="AccountList"/> as it is. The same sums and the same ticks.</summary>
internal static class AccountLooks
{
    public const string Css = "p/AccountLooks.css";

    private static readonly string[] Purposes = ["current", "savings", "debts", "depots"];

    public static string Purpose(string kind) => kind switch { "savings" => "savings", "credit_card" or "loan" => "debts", "depot" => "depots", _ => "current" };

    public static void Write(ref Html h, string look, IReadOnlyList<AccountDto> accounts, bool write, BankPictures pictures, string action)
    {
        h.Use(Css);
        h.Use("p/PartRow.css");
        var faces = AccountFaces.Of(accounts.Select(a => (a.Id, new AccountFace(a.Name, a.Institution, a.Kind, a.IbanLast4))));
        h.Open(Tag.Div); h.Class("stack"u8); h.Set(Swap.PartAttr, AccountList.Part);
        if (look == "b") Table(ref h, accounts, faces, write, pictures, action);
        else ByPurpose(ref h, accounts, faces, write, pictures, action);
        h.Close(Tag.Div);
    }

    /// <summary>What all accounts of a group hold, counted or not.</summary>
    private static IReadOnlyList<Standing> Held(IEnumerable<AccountDto> rows) => Standing.Sum([.. rows.SelectMany(a =>
        a.Kind != "depot" ? a.Standings : a.Depot is { } d ? [new Standing(d.Currency, d.Amount, 0m, 0)] : [])]);

    // the share of a group is that of all the money shown, in its first currency
    private static double[] Shares(IReadOnlyList<IReadOnlyList<AccountDto>> groups)
    {
        var currency = Held(groups.SelectMany(g => g)).FirstOrDefault()?.Currency;
        var sums = groups.Select(g => Math.Max(0, Held(g).Where(s => s.Currency == currency).Sum(s => s.Booked))).ToList();
        var all = sums.Sum();
        return [.. sums.Select(s => all == 0 ? 0 : (double)(s / all * 100))];
    }

    /// <summary>The sum of a group as the figure on top counts it; where none of it counts, all it holds, quiet, with those words under it.</summary>
    private static void Total(ref Html h, IReadOnlyList<AccountDto> rows)
    {
        var counted = rows.Any(a => a.InSum);
        var sums = counted ? AccountList.Sum(rows) : Held(rows);
        var held = sums.Where(s => s.Booked != 0m).ToList();
        var parts = new List<string>();
        foreach (var s in held.Count > 0 ? held : sums.Take(1).ToList()) parts.Add(AccountCards.Sum(ref h, s.Booked, s.Currency));
        h.Open(Tag.Span); h.Class("lk-sum"u8); if (!counted) h.Class("muted"u8);
        h.Text(parts.Count > 0 ? string.Join(" · ", parts) : "–");
        if (!counted) { h.Open(Tag.Small); h.T("accounts.card.left_out"); h.Close(Tag.Small); }
        h.Close(Tag.Span);
    }

    private static void Bar(ref Html h, double share)
    {
        h.Open(Tag.Div); h.Class("lk-share"u8);
        new Meter(share, 100.0) { Bare = true, MinPercent = 0 }.Write(ref h);
        h.Open(Tag.Span); h.Text(Math.Round(share).ToString("0", CultureInfo.InvariantCulture) + " %"); h.Close(Tag.Span);
        h.Close(Tag.Div);
    }

    // ----- B -----

    private static void Table(ref Html h, IReadOnlyList<AccountDto> accounts, IReadOnlyDictionary<Guid, AccountFace> faces, bool write, BankPictures pictures, string action)
    {
        var groups = AccountGroups.ByBank(accounts, a => a.Kind == "depot" ? "" : a.Institution);
        var shares = Shares([.. groups.Select(g => (IReadOnlyList<AccountDto>)g.Rows)]);
        var now = h.Context.Now;
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8);
        h.Open(Tag.Table); h.Class("lk-accounts"u8);
        h.Open(Tag.Thead); h.Open(Tag.Tr);
        h.Open(Tag.Th); h.T("accounts.lk_account"); h.Close(Tag.Th);
        h.Open(Tag.Th); h.Class("lk-kind"u8); h.T("accounts.lk_kind"); h.Close(Tag.Th);
        h.Open(Tag.Th); h.T("accounts.lk_balance"); h.Close(Tag.Th);
        if (write) { h.Open(Tag.Th); h.T("accounts.lk_counts"); h.Close(Tag.Th); }
        h.Close(Tag.Tr); h.Close(Tag.Thead);
        for (var i = 0; i < groups.Count; i++)
        {
            var (bank, rows) = groups[i];
            var name = bank.Length > 0 ? bank : h.Plain(rows.All(a => a.Kind == "depot") ? "accounts.list.depots" : "accounts.list.no_bank");
            h.Open(Tag.Tbody);
            h.Open(Tag.Tr); h.Class("lk-bank"u8);
            h.Open(Tag.Th);
            h.Open(Tag.Div); h.Class("lk-head"u8);
            if (bank.Length > 0) AccountMark.Bank(bank, pictures).Write(ref h);
            h.Open(Tag.Span); h.Class("lk-bankname"u8); h.Text(name); h.Close(Tag.Span);
            if (rows.Select(a => a.Bank).FirstOrDefault(b => b is not null && BankConcern.Of(b, now) is not null) is { } bad) BankConcern.Of(bad, now)!.Value.Tag().Write(ref h);
            h.Close(Tag.Div);
            Bar(ref h, shares[i]);
            h.Close(Tag.Th);
            h.Open(Tag.Td); h.Class("lk-kind"u8); h.Close(Tag.Td);
            h.Open(Tag.Td); Total(ref h, rows); h.Close(Tag.Td);
            if (write) { h.Open(Tag.Td); h.Close(Tag.Td); }
            h.Close(Tag.Tr);
            foreach (var a in rows) Line(ref h, a, faces[a.Id], write, pictures, action);
            h.Close(Tag.Tbody);
        }
        h.Close(Tag.Table);
        h.Close(Tag.Section);
    }

    private static void Line(ref Html h, AccountDto a, AccountFace face, bool write, BankPictures pictures, string action)
    {
        h.Open(Tag.Tr);
        h.Open(Tag.Td);
        // the sign, and beside it the name with everything said about the account under the name
        h.Open(Tag.Div); h.Class("lk-cell"u8);
        new AccountMark(face, pictures).Write(ref h);
        h.Open(Tag.Div);
        h.Open(Tag.A); h.Set(Attr.Href, a.Kind == "depot" ? DepotPage.Address(a.Id) : AccountLinks.Page(a.Id)); h.Text(face.Name); h.Close(Tag.A);
        if (a.IbanLast4 is { } last) { h.Open(Tag.Small); h.Text("…" + last); h.Close(Tag.Small); }
        if (a.Standings.Count > 0 && a.Standings[0].NotedCount > 0) { h.Open(Tag.Small); h.T("accounts.noted", "sum", AccountCards.Noted(ref h, a.Standings[0])); h.Close(Tag.Small); }
        if (!a.InSum && !write) { h.Open(Tag.Small); h.T("accounts.card.left_out"); h.Close(Tag.Small); }
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        h.Close(Tag.Td);
        h.Open(Tag.Td); h.Class("lk-kind"u8); h.T("kind." + a.Kind); h.Close(Tag.Td);
        h.Open(Tag.Td);
        if (a.Depot is { } depot) h.Text(AccountCards.Sum(ref h, depot.Amount, depot.Currency));
        else if (a.Standings.Count == 0) h.T(a.Kind == "depot" ? "accounts.depot_none" : "accounts.no_balance");
        else
        {
            var parts = new List<string>();
            foreach (var s in a.Standings) parts.Add(AccountCards.Sum(ref h, s.Booked, s.Currency));
            h.Text(string.Join(" · ", parts));
        }
        h.Close(Tag.Td);
        if (write)
        {
            h.Open(Tag.Td);
            TickButton.Write(ref h, action, a.InSum, "accounts.counts", null, [("name", a.Name)], [("do", "count"), ("id", a.Id.ToString())], ["sum", AccountList.Part]);
            h.Close(Tag.Td);
        }
        h.Close(Tag.Tr);
    }

    // ----- C -----

    private static void ByPurpose(ref Html h, IReadOnlyList<AccountDto> accounts, IReadOnlyDictionary<Guid, AccountFace> faces, bool write, BankPictures pictures, string action)
    {
        var groups = Purposes.Select(key => (Key: key, Rows: (IReadOnlyList<AccountDto>)[.. accounts.Where(a => Purpose(a.Kind) == key)])).Where(g => g.Rows.Count > 0).ToList();
        var shares = Shares([.. groups.Select(g => g.Rows)]);
        var list = new AccountList(accounts, write, pictures) { Action = action };
        h.Use(AccountCards.Css);
        for (var i = 0; i < groups.Count; i++)
        {
            var g = groups[i];
            h.Open(Tag.Section); h.Class("stack"u8); h.Class("s"u8);
            h.Open(Tag.H2); h.Class("lk-purpose"u8); h.Open(Tag.Span); h.T("accounts.lk_" + g.Key); h.Close(Tag.Span); h.Open(Tag.B); Total(ref h, g.Rows); h.Close(Tag.B); h.Close(Tag.H2);
            if (g.Key != "debts") Bar(ref h, shares[i]);
            PartRow.Tray(ref h, g.Rows.Select(a => list.Row(a, faces[a.Id], new AccountMark(faces[a.Id], pictures))));
            h.Close(Tag.Section);
        }
    }
}
