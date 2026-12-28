using Base.Ui;
using Finance.Accounts;
using Finance.Balances;
using Finance.Banks;

namespace Finance.Pages;

/// <summary>The white plate with the bank's sign on it (<see cref="BankLook"/>): its short name in its colour. <paramref name="small"/> is the plate of a row, of one width in every row. With a <paramref name="picture"/> (the address of the bank's own picture, <see cref="BankPictures"/>)
/// the large plate shows it before the sign and the small one shows it alone, with the name for a screen reader.</summary>
public sealed class BankPlate(string name, bool small = false, string? picture = null) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use(AccountCards.Css);
        h.Open(Tag.Span); h.Class("ak-plate"u8); if (small) h.Class("small"u8); if (picture is not null) h.Class("pic"u8); h.Class(BankLook.Class(name)); h.Set(Attr.Title, name);
        if (picture is not null) { h.Open(Tag.Img); h.Set(Attr.Src, picture); h.Set(Attr.Alt, ""); h.Set(Attr.Width, small ? "28" : "26"); h.Set(Attr.Height, small ? "28" : "26"); h.Close(Tag.Img); }
        h.Open(Tag.Span);
        if (picture is not null && small) { h.Class("sr-only"u8); h.Text(name); } else h.Text(BankLook.Sign(name));
        h.Close(Tag.Span);
        h.Close(Tag.Span);
    }
}

/// <summary>What the cards of an account and of a bank share: their style file, how an amount reads on them and the words about the noted bookings.</summary>
internal static class AccountCards
{
    public const string Css = "p/AccountCards.css";

    /// <summary>An amount on a coloured card or in a line of text: plain, without the colour an amount in a list has.</summary>
    public static string Sum(ref Html h, decimal amount, string currency) => MoneyText.Shown(ref h, amount, currency);

    /// <summary>"128,35 € vorgemerkt", or "+50,00 € vorgemerkt" when more is to come in than to go out.</summary>
    public static string Noted(ref Html h, Standing s) => s.Noted > 0 ? "+" + Sum(ref h, s.Noted, s.Currency) : Sum(ref h, -s.Noted, s.Currency);

    /// <summary>The name of a card's column count on a wide screen: as many as leave no card alone in the last row.</summary>
    public static int Columns(int n) => n <= 3 || n % 3 == 0 ? 3 : n % 4 != 1 ? 4 : 5;

    /// <summary>The same for a very wide screen (from 2000 px): up to eight accounts stand four beside each other, more of them five or six, whichever makes fewer rows and leaves no card alone in the last one.</summary>
    public static int ColumnsBig(int n) => n <= 8 ? 4 : new[] { 6, 5 }.OrderBy(c => n % c == 1).ThenBy(c => (n + c - 1) / c).ThenBy(c => (c - n % c) % c).First();
}

/// <summary>
/// One account of Konten as a card in its colour: the plate with the bank, the check mark (counts in the sum on top), the gear to the account's page, the name, the amount that is left after the noted bookings, a line that says how it
/// comes about, and the last digits. A tap anywhere else opens the account's bookings (a depot's positions). Without script the check mark is a form and the rest are links; with script the mark swaps the card and the sum in place.
/// </summary>
public sealed class AccountCard(AccountDto a, bool write, DateOnly today, BankPictures pictures) : IComponent
{
    /// <summary>The name of the card as a part of the page that a tick swaps.</summary>
    public static string PartOf(Guid id) => "a-" + id.ToString("N");

    public void Write(ref Html h)
    {
        var bookings = a.Kind == "depot" ? "/wealth" : "/accounts/" + a.Id.ToString() + "#today";
        h.Open(Tag.Section); h.Class("ak-card"u8); h.Class(BankLook.Class(a.Institution, a.Kind)); if (!a.InSum) h.Class("off"u8); h.Set(Swap.PartAttr, PartOf(a.Id));
        h.Open(Tag.Div); h.Class("ak-top"u8);
        var bankName = a.Institution.Length > 0 ? a.Institution : h.Plain("kind." + a.Kind);
        new BankPlate(bankName, false, pictures.AddressOf(a.Institution)).Write(ref h);
        if (write)
        {
            h.Open(Tag.Div); h.Class("ak-keys"u8);
            TickButton.Write(ref h, "/accounts", a.InSum, "accounts.counts", null, [("name", a.Name)], [("do", "count"), ("id", a.Id.ToString())], ["sum", PartOf(a.Id)]);
            new LinkButton(AccountLinks.Page(a.Id), "accounts.settings", ButtonKind.Quiet) { IconName = Ic.Settings, IconOnly = true }.Write(ref h);
            h.Close(Tag.Div);
        }
        h.Close(Tag.Div);
        if (write && a.Bank is { } bank && BankConcern.Of(bank, h.Context.Now) is { } concern && concern.Days < 0) Problem(ref h, bank, concern);
        h.Open(Tag.A); h.Class("ak-name"u8); h.Set(Attr.Href, bookings); h.Text(a.Name); h.Close(Tag.A);
        var stand = a.Standings.Count > 0 ? a.Standings[0] : null;
        h.Open(Tag.B); h.Class("ak-sum"u8);
        if (a.Depot is { } depot) h.Text(AccountCards.Sum(ref h, depot.Amount, depot.Currency));
        else if (stand is null) h.T(a.Kind == "depot" ? "accounts.depot_none" : "accounts.no_balance");
        else h.Text(AccountCards.Sum(ref h, stand.Free, stand.Currency));
        h.Close(Tag.B);
        h.Open(Tag.Div); h.Class("ak-foot"u8);
        // a depot without a number says what its figure is at the right, where the others have their digits (as the draft has it)
        var worth = a.Depot is not null && a.IbanLast4 is null;
        h.Open(Tag.Span); if (!worth) Line(ref h, stand); h.Close(Tag.Span);
        if (a.IbanLast4 is { } last) { h.Open(Tag.Span); h.Class("ak-digits"u8); h.Text("…" + last); h.Close(Tag.Span); }
        else if (worth) { h.Open(Tag.Span); h.Class("ak-digits"u8); Line(ref h, stand); h.Close(Tag.Span); }
        h.Close(Tag.Div);
        h.Close(Tag.Section);
    }

    /// <summary>How the amount comes about, in a few words: the balance and what is noted on it, a card's debt, all of it free, or that the account is left out of the sum.</summary>
    private void Line(ref Html h, Standing? s)
    {
        if (a.Depot is { } depot) { if (depot.Day is { } day && day != today) h.T("accounts.depot_day", "day", PlanText.Day(day)); else h.T("accounts.depot_today"); return; }
        if (a.Kind == "depot") return;
        if (s is null)
        {
            if (write) { h.Open(Tag.A); h.Class("ak-link"u8); h.Set(Attr.Href, "/accounts/" + a.Id.ToString() + "/balance"); h.T("accounts.enter_balance"); h.Close(Tag.A); }
            return;
        }
        if (s.NotedCount > 0 && a.Kind == "credit_card") h.T("accounts.card.debt_noted", "sum", AccountCards.Noted(ref h, s));
        else if (s.NotedCount > 0) h.T(s.Noted > 0 ? "accounts.card.noted_in" : "accounts.card.noted", ("stand", AccountCards.Sum(ref h, s.Booked, s.Currency)), ("sum", AccountCards.Sum(ref h, Math.Abs(s.Noted), s.Currency)));
        else h.T(a.Kind == "credit_card" ? "accounts.card.debt" : !a.InSum ? "accounts.card.left_out" : s.Booked < 0 ? "accounts.card.open" : "accounts.card.free");
        // what the account holds in other currencies stands beside it, never added
        foreach (var more in a.Standings.Skip(1)) { h.Text(" · "); h.Text(AccountCards.Sum(ref h, more.Free, more.Currency)); }
    }

    /// <summary>What keeps the bank from being read, with the way to put it right: a tap leads there.</summary>
    private static void Problem(ref Html h, BankNote bank, BankConcern concern)
    {
        var (icon, href) = concern.Action switch
        {
            "tan" => (Ic.Key, BankLinks.Tan(bank.ConnectionId)),
            "relogin" => (Ic.Key, BankLinks.Relogin(bank.ConnectionId)),
            "renew" => (Ic.Link, BankLinks.Renew(bank.ConnectionId)),
            _ => (Ic.Alert, BankLinks.Page(bank.ConnectionId)),
        };
        h.Open(Tag.A); h.Class("ak-problem"u8); if (icon == Ic.Key) h.Class("ak-corner"u8); h.Set(Attr.Href, href); Icon.WriteSmall(ref h, icon); h.Open(Tag.Span);
        if (bank.State == "tan_needed") h.T("accounts.card.tan"); else if (bank.State == "consent_ended") h.T("accounts.card.apart"); else h.Text(concern.Words(ref h, true));
        h.Close(Tag.Span); h.Close(Tag.A);
    }
}

/// <summary>The addresses of an account.</summary>
internal static class AccountLinks
{
    public static string Page(Guid id) => "/accounts/" + id.ToString() + "/details";
}

/// <summary>The addresses of a bank connection.</summary>
internal static class BankLinks
{
    /// <summary>Konten, where the banks stand.</summary>
    public const string All = "/accounts";
    private static string At(Guid id, string end) => "/settings/banks/" + id.ToString() + end;
    public static string Page(Guid id) => "/accounts/banks/" + id.ToString();
    public static string Remove(Guid id) => At(id, "/remove");
    public static string Tan(Guid id) => At(id, "/tan");
    public static string Renew(Guid id) => At(id, "/renew");
    public static string Relogin(Guid id) => At(id, "/relogin");
    public static string Pin(Guid id) => At(id, "/pin");
    public static string Replay(Guid id) => At(id, "/replay");
    public static string Choose(Guid id) => "/settings/banks/choose/" + id.ToString();
    /// <summary>The page of a read that was started for a bank, which leads back to the bank's page.</summary>
    public static string Read(Guid job, Guid id) => "/settings/banks/read/" + job.ToString() + "?back=" + Uri.EscapeDataString(Page(id));
}

/// <summary>A bank as a row of "Verbindungen" on Konten: its connection, or none for a bank whose accounts are kept without one.</summary>
public sealed record BankRow(string Name, int Accounts, Banks.BankConnection? Connection);

/// <summary>
/// "Verbindungen" of Konten: one raised row per bank with its plate, the name, how many accounts, when it was read or what is wrong, and one key: fetch, sign in, or connect. The row leads to the page of the bank.
/// </summary>
public sealed class BankConnections(IReadOnlyList<BankRow> banks, bool write, string connectHref, BankPictures pictures) : IComponent
{
    public void Write(ref Html h) => new Card("accounts.connections", new RowList(banks.Select(Row))) { Id = "connections" }.Write(ref h);

    private ListRow Row(BankRow b)
    {
        var href = b.Connection is { } c ? BankLinks.Page(c.Id) : write ? connectHref : null;
        // the row has a key of its own, so the link is the name (its area is the row, see AccountCards.css) and not the whole row: a link may not hold a button
        IComponent name = href is null ? new Text(b.Name) : new Piece((ref Html h) => { h.Open(Tag.A); h.Class("ak-over"u8); h.Set(Attr.Href, href); h.Text(b.Name); h.Close(Tag.A); });
        List<IComponent> end = [new Piece((ref Html h) => { h.Open(Tag.Span); h.Class("ak-wide-only"u8); BankState.Write(ref h, b.Connection); h.Close(Tag.Span); })];
        if (write) end.Add(new Piece((ref Html h) => { h.Open(Tag.Span); h.Class("ak-key"u8); Key(ref h, b); h.Close(Tag.Span); }));
        if (href is not null) end.Add(new Piece((ref Html h) => { h.Open(Tag.Span); h.Class("ak-go"u8); Icon.WriteSmall(ref h, Ic.Right); h.Close(Tag.Span); }));
        return new ListRow(new BankPlate(b.Name, true, pictures.AddressOf(b.Name)), name,
            new Piece((ref Html h) =>
            {
                h.Open(Tag.Span); h.Class("ak-wide-only"u8); h.Plural("accounts.count", b.Accounts); h.Close(Tag.Span);
                h.Open(Tag.Span); h.Class("ak-narrow-only"u8); BankState.Write(ref h, b.Connection); h.Close(Tag.Span);
            }), [.. end]);
    }

    private void Key(ref Html h, BankRow b)
    {
        if (b.Connection is not { } c) { new LinkButton(connectHref, "accounts.connect", ButtonKind.Tonal) { IconName = Ic.Link, IconOnly = true }.Write(ref h); return; }
        switch (BankConcern.Of(c, h.Context.Now)?.Action)
        {
            case "tan": SignIn(ref h, BankLinks.Tan(c.Id)); break;
            case "renew" when c.State != "active": new LinkButton(BankLinks.Renew(c.Id), "accounts.connect", ButtonKind.Tonal) { IconName = Ic.Link, IconOnly = true }.Write(ref h); break;
            case "relogin": SignIn(ref h, BankLinks.Relogin(c.Id)); break;
            default: new PostButton("/settings/banks/refresh", "accounts.fetch") { Kind = ButtonKind.Tonal, Mini = false, IconName = Ic.Refresh, IconOnly = true, Fields = [("back", "/accounts"), ("id", c.Id.ToString())] }.Write(ref h); break;
        }
    }

    /// <summary>The key to sign in: with its word where there is room, as the symbol alone on a phone, so it stays at the end of its row.</summary>
    private static void SignIn(ref Html h, string href)
    {
        new OnlyWide(new LinkButton(href, "accounts.sign_in", ButtonKind.Primary) { IconName = Ic.Key }).Write(ref h);
        new OnlyPhone(new LinkButton(href, "accounts.sign_in", ButtonKind.Primary) { IconName = Ic.Key, IconOnly = true }).Write(ref h);
    }
}

/// <summary>How a bank connection stands, in a sign and a few words: when it was read last, or what is wrong.</summary>
internal static class BankState
{
    public static void Write(ref Html h, Banks.BankConnection? c)
    {
        h.Use(AccountCards.Css);
        var bad = c is null || c.State != "active" || c.LastOkAt is null;
        h.Open(Tag.Span); h.Class("ak-state"u8); if (bad) h.Class("bad"u8);
        Icon.WriteSmall(ref h, bad ? Ic.Alert : Ic.CheckCircle);
        h.Open(Tag.Span);
        if (c is null || c.State is "consent_ended" or "removed") h.T("accounts.state.apart");
        else if (c.State == "tan_needed") h.T("banks.state.tan_needed");
        else if (c.State == "failing") h.T("banks.state.failing");
        else if (c.LastOkAt is { } ok) Moments.Write(ref h, ok);
        else h.T("banks.never_read");
        h.Close(Tag.Span); h.Close(Tag.Span);
    }
}
