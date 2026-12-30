using Base.Ui;
using Finance.Accounts;
using Finance.Balances;
using Finance.Banks;

namespace Finance.Pages;

/// <summary>The plate with the bank's sign on it (<see cref="BankLook"/>): its short name in its colour, the base's <see cref="ColorPlate"/>. <paramref name="small"/> is the plate of a row. With a <paramref name="picture"/> (the address of the bank's own
/// picture, <see cref="BankPictures"/>) the large plate shows it before the sign and the small one shows it alone.</summary>
public sealed class BankPlate(string name, bool small = false, string? picture = null) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use(AccountCards.Css);
        new ColorPlate(BankLook.Sign(name), name) { Class = "ak-plate", Color = BankLook.Class(name), Small = small, Picture = picture }.Write(ref h);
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
}

/// <summary>
/// One account of Konten as a card in its colour: the plate with the bank, the check mark (counts in the sum on top), the name, the amount that is left after the noted bookings, a line that says how it
/// comes about, and the last digits. A tap anywhere else opens the account's page. Without script the check mark is a form and the rest are links; with script the mark swaps the card and the sum in place.
/// </summary>
public sealed class AccountCard(AccountDto a, bool write, DateOnly today, BankPictures pictures) : IComponent
{
    /// <summary>The name of the card as a part of the page that a tick swaps.</summary>
    public static string PartOf(Guid id) => "a-" + id.ToString("N");

    public void Write(ref Html h)
    {
        h.Use(AccountCards.Css);
        var bankName = a.Institution.Length > 0 ? a.Institution : h.Plain("kind." + a.Kind);
        var concern = write && a.Bank is { } bank && BankConcern.Of(bank, h.Context.Now) is { Days: < 0 } broken ? Problem(bank, broken) : null;
        var stand = a.Standings.Count > 0 ? a.Standings[0] : null;
        // a depot without a number says what its figure is at the right, where the others have their digits (as the draft has it)
        var worth = a.Depot is not null && a.IbanLast4 is null;
        new ColorCard(a.Name)
        {
            Class = "ak-card", Color = BankLook.Class(a.Institution, a.Kind), Off = !a.InSum, SwapPart = PartOf(a.Id), Href = AccountLinks.Page(a.Id),
            Plate = new BankPlate(bankName, false, pictures.AddressOf(a.Institution)),
            Keys = write ? new TickButton("/accounts", a.InSum, "accounts.counts") { LabelValues = [("name", a.Name)], Fields = [("do", "count"), ("id", a.Id.ToString())], SwapParts = ["sum", PartOf(a.Id)] } : null,
            Note = concern,
            Figure = new Piece((ref Html w) =>
            {
                if (a.Depot is { } depot) w.Text(AccountCards.Sum(ref w, depot.Amount, depot.Currency));
                else if (stand is null) w.T(a.Kind == "depot" ? "accounts.depot_none" : "accounts.no_balance");
                else w.Text(AccountCards.Sum(ref w, stand.Free, stand.Currency));
            }),
            Foot = new Piece((ref Html w) => { if (!worth) Line(ref w, stand); }),
            Tail = a.IbanLast4 is { } last ? new Text("…" + last) : worth ? new Piece((ref Html w) => Line(ref w, stand)) : null,
        }.Write(ref h);
    }

    /// <summary>How the amount comes about, in a few words: the balance and what is noted on it, a card's debt, all of it free, or that the account is left out of the sum.</summary>
    private void Line(ref Html h, Standing? s)
    {
        if (a.Depot is { } depot) { if (depot.Day is { } day && day != today) h.T("accounts.depot_day", "day", PlanText.Day(day)); else h.T("accounts.depot_today"); return; }
        if (a.Kind == "depot") return;
        if (s is null)
        {
            if (write) { h.Open(Tag.A); h.Set(Attr.Href, "/accounts/" + a.Id.ToString() + "/balance"); h.T("accounts.enter_balance"); h.Close(Tag.A); }
            return;
        }
        if (s.NotedCount > 0 && a.Kind == "credit_card") h.T("accounts.card.debt_noted", "sum", AccountCards.Noted(ref h, s));
        else if (s.NotedCount > 0) h.T(s.Noted > 0 ? "accounts.card.noted_in" : "accounts.card.noted", ("stand", AccountCards.Sum(ref h, s.Booked, s.Currency)), ("sum", AccountCards.Sum(ref h, Math.Abs(s.Noted), s.Currency)));
        else h.T(a.Kind == "credit_card" ? "accounts.card.debt" : !a.InSum ? "accounts.card.left_out" : s.Booked < 0 ? "accounts.card.open" : "accounts.card.free");
        // what the account holds in other currencies stands beside it, never added
        foreach (var more in a.Standings.Skip(1)) { h.Text(" · "); h.Text(AccountCards.Sum(ref h, more.Free, more.Currency)); }
    }

    /// <summary>What keeps the bank from being read, with the way to put it right: a tap leads there.</summary>
    private static ColorNote Problem(BankNote bank, BankConcern concern)
    {
        var (icon, href) = concern.Action switch
        {
            "tan" => (Ic.Key, BankLinks.Tan(bank.ConnectionId)),
            "relogin" => (Ic.Key, BankLinks.Relogin(bank.ConnectionId)),
            "renew" => (Ic.Link, BankLinks.Renew(bank.ConnectionId)),
            _ => (Ic.Alert, BankLinks.Page(bank.ConnectionId)),
        };
        return new ColorNote(icon, new Piece((ref Html h) =>
        {
            if (bank.State == "tan_needed") h.T("accounts.card.tan"); else if (bank.State == "consent_ended") h.T("accounts.card.apart"); else h.Text(concern.Words(ref h, true));
        }), href) { Beside = icon == Ic.Key };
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
        h.Open(Tag.Span); h.Class("ak-state"u8); if (Bad(c)) h.Class("bad"u8);
        Icon.WriteSmall(ref h, Sign(c));
        h.Open(Tag.Span); Words(ref h, c); h.Close(Tag.Span); h.Close(Tag.Span);
    }

    /// <summary>The same on the coloured card of a bank.</summary>
    public static ColorState OnCard(Banks.BankConnection c) => new(Sign(c), new Piece((ref Html h) => Words(ref h, c)));

    private static bool Bad(Banks.BankConnection? c) => c is null || c.State != "active" || c.LastOkAt is null;
    private static string Sign(Banks.BankConnection? c) => Bad(c) ? Ic.Alert : Ic.CheckCircle;

    private static void Words(ref Html h, Banks.BankConnection? c)
    {
        if (c is null || c.State is "consent_ended" or "removed") h.T("accounts.state.apart");
        else if (c.State == "tan_needed") h.T("banks.state.tan_needed");
        else if (c.State == "failing") h.T("banks.state.failing");
        else if (c.LastOkAt is { } ok) Moments.Write(ref h, ok);
        else h.T("banks.never_read");
    }
}
