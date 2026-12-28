using Base.Ui;
using Finance.Accounts;
using Finance.Banks;
using Finance.Shares;

namespace Finance.Pages;

/// <summary>An account as a row of a list: where Konten shows no card of its own for it (the hidden ones), with its round mark, the bank and kind, what is wrong with the bank, and the balance(s).</summary>
public static class AccountRows
{
    /// <summary>One account: the whole row leads to its bookings.</summary>
    internal static ListRow Row(AccountDto a, bool twin = false)
    {
        // a depot has no bookings of its own: its row leads to its positions
        var href = a.Kind == "depot" ? "/wealth" : "/accounts/" + a.Id.ToString() + "#today";
        IComponent name = twin && a.IbanLast4 is { } digits
            ? new Piece((ref Html h) => { h.Text(a.Name); h.Text(" "); new QuietMark("…" + digits).Write(ref h); })
            : new Text(a.Name);
        var sub = new Piece((ref Html h) =>
        {
            if (a.Institution.Length > 0) { h.Text(a.Institution); h.Text(" · "); }
            h.T("kind." + a.Kind);
            // the last digits stand once: after the name when the group has twins, else here; when the bank was read is on the page of the bank (the line stays short on a phone)
            if (!twin && a.IbanLast4 is { } last) { h.Text(" · …"); h.Text(last); }
        });
        // what is wrong with the bank that fills the account is a line of its own: the line above wraps on a phone, and a warning must not be cut off
        var concern = new Piece((ref Html h) =>
        {
            if (a.Bank is { } bank && BankConcern.Of(bank, h.Context.Now) is { } problem) problem.Tag().Write(ref h);
        });
        var balances = new Piece((ref Html h) =>
        {
            h.Open(Tag.Span); h.Class("row-end"u8);
            if (a.Depot is { } depot)
            {
                MoneyText.Write(ref h, depot.Amount, depot.Currency);
                if (depot.Day is { } day) { h.Open(Tag.Span); h.Class("muted"u8); h.Text(" · "); h.T("accounts.depot_day", "day", PlanText.Day(day)); h.Close(Tag.Span); }
            }
            else if (a.Balances.Count == 0) { h.Open(Tag.Span); h.Class("muted"u8); h.T(a.Kind == "depot" ? "accounts.depot_none" : "accounts.no_balance"); h.Close(Tag.Span); }
            foreach (var b in a.Balances) MoneyText.Write(ref h, b.Value, b.Currency);
            h.Close(Tag.Span);
        });
        return new ListRow(Mark(a.Id, a.Name, KindIcon(a.Kind)), name, sub, balances) { Href = href, Extra = [concern] };
    }

    /// <summary>The symbol of a kind of account.</summary>
    internal static string KindIcon(string kind) => kind switch { "savings" => "piggy", "credit_card" => "card", "wallet" or "cash" => "wallet", "depot" => "chart", "loan" => "debt", _ => "bank" };

    /// <summary>The picture colour of an account (one of the ten category colours, from its id): its round mark and its card have the same. A bank's own colour takes its place once the app knows one.</summary>
    internal static int Colour(Guid id) => (id.GetHashCode() & 0x7fffffff) % 10;

    internal static Avatar Mark(Guid id, string name, string icon) => new(name) { IconName = icon, Cat = Colour(id) };
}

/// <summary>The hidden accounts at the end of Konten, folded at first (the browser's own <c>details</c>): they keep everything, count in no sum and are shown again from their menu.</summary>
public sealed class HiddenAccounts(IReadOnlyList<AccountDto> accounts) : IComponent
{
    public void Write(ref Html h) => new FoldCard("accounts.hidden", new RowList(accounts.Select(a => AccountRows.Row(a)))) { SubPlural = ("accounts.count", accounts.Count), Id = "hidden" }.Write(ref h);
}

/// <summary>The accounts other people shared with the person: listed apart, with who owns them and what the person may do, and never added to anything of their own (ARCHITECTURE 17.2).</summary>
public sealed class SharedCard(IReadOnlyList<SharedAccountDto> accounts) : IComponent
{
    public void Write(ref Html h) => new FoldCard("accounts.shared", new RowList(accounts.Select(a => new ListRow(
        AccountRows.Mark(a.Id, a.Name, "bank"), new Text(a.Name),
        new Piece((ref Html w) => { w.T("accounts.shared_by", "name", a.Owner); w.Text(" · "); w.T("share.mode." + a.Mode); }),
        new Piece((ref Html w) => { w.Open(Tag.Span); w.Class("row-end"u8); foreach (var b in a.Balances) MoneyText.Write(ref w, b.Value, b.Currency); w.Close(Tag.Span); }))
        { Href = "/accounts/" + a.Id.ToString() + "#today" }))) { SubText = accounts.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), Open = true }.Write(ref h);
}
