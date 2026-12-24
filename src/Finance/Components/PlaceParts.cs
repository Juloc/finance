using Base.Ui;
using Finance.Accounts;
using Finance.Balances;
using Finance.Bookings;

namespace Finance.Pages;

/// <summary>A part of the page of an account or a bank: its title (and, at its end, a figure or a choice) above what it holds. The title has one height on every part, so the boxes of columns beside each other start on one line.</summary>
public sealed class PlacePart(string titleKey, IComponent? end, params IComponent[] body) : IComponent
{
    /// <summary>The name of the part among the ones a narrow screen shows one at a time.</summary>
    public string? Name { get; init; }

    /// <summary>What stands behind the words of the title, in one piece with them ("Vorgemerkt · −14,25 €").</summary>
    public IComponent? After { get; init; }

    public void Write(ref Html h)
    {
        h.Open(Tag.Section); h.Class("ak-part"u8); if (Name is not null) h.Class("part-" + Name);
        h.Open(Tag.Div); h.Class("ak-title"u8); h.Open(Tag.H2); h.T(titleKey); if (After is not null) { h.Text(" · "); After.Write(ref h); } h.Close(Tag.H2); end?.Write(ref h); h.Close(Tag.Div);
        foreach (var c in body) c.Write(ref h);
        h.Close(Tag.Section);
    }
}

/// <summary>The way back to Konten on a computer, above the card (a phone has it in its bar).</summary>
internal static class PlaceBack
{
    public static void Write(ref Html h, IComponent? end = null) { h.Open(Tag.Div); h.Class("ak-back"u8); new LinkButton("/accounts", "nav.accounts", ButtonKind.Neutral) { IconName = Ic.Left }.Write(ref h); end?.Write(ref h); h.Close(Tag.Div); }
}

/// <summary>A fact of the page of an account or a bank as a row: what it is, small, above its value, and at the end the key that changes it.</summary>
public sealed class PlaceFact(string labelKey, IComponent value, IComponent? end = null) : IComponent
{
    /// <summary>The row is a step, not a value: its name stands large and what it does small under it.</summary>
    public bool NameFirst { get; init; }

    private readonly IComponent? _whole;

    /// <summary>A row that is a part of its own, a switch with its two lines.</summary>
    public PlaceFact(IComponent whole) : this("", whole) => _whole = whole;

    public void Write(ref Html h)
    {
        h.Open(Tag.Li); h.Class("ak-fact"u8); if (NameFirst) h.Class("name-first"u8);
        if (_whole is not null) { _whole.Write(ref h); h.Close(Tag.Li); return; }
        h.Open(Tag.Span); h.Class("ak-fact-text"u8);
        h.Open(Tag.Span); h.T(labelKey); h.Close(Tag.Span);
        h.Open(Tag.B); value.Write(ref h); h.Close(Tag.B);
        h.Close(Tag.Span);
        end?.Write(ref h);
        h.Close(Tag.Li);
    }
}

/// <summary>Facts under each other as the rows of a box.</summary>
public sealed class FactRows(IReadOnlyList<PlaceFact> facts) : IComponent
{
    public void Write(ref Html h) { h.Open(Tag.Ul); h.Class("ak-facts"u8); foreach (var f in facts) f.Write(ref h); h.Close(Tag.Ul); }
}

/// <summary>The value of a depot on its account, which has no balance of its own.</summary>
internal static class DepotValues
{
    public static AccountDto On(AccountDto a, IEnumerable<Depot.DepotSummary> all) =>
        a.Kind == "depot" && all.FirstOrDefault(d => d.AccountId == a.Id && d.Value.Amount is not null) is { } own ? a with { Depot = new DepotNote(PlanText.Num(own.Value.Amount!), own.Value.Currency, own.LastReport, own.Value.Complete) } : a;
}

/// <summary>The latest bookings of a place, the noted ones apart: a row per booking with its mark, name, day and category (or account) and amount; a tap opens it.</summary>
public sealed class PlaceBookings(LatestBookings latest, string? allHref, bool showAccount) : IComponent
{
    /// <summary>One list of what is noted and what is booked, the newest first (the page of a bank), instead of two.</summary>
    public bool OneList { get; init; }

    public void Write(ref Html h)
    {
        var booked = OneList ? [.. latest.Noted.Concat(latest.Booked).OrderByDescending(b => b.Day ?? DateOnly.MaxValue).Take(Math.Max(latest.Booked.Count, latest.Noted.Count))] : latest.Booked;
        if (!OneList && latest.Noted.Count > 0)
        {
            // one sum per currency, never added
            var sums = latest.Noted.GroupBy(b => b.Currency, StringComparer.Ordinal).Select(g => (g.Key, Sum: g.Sum(b => b.Value))).ToList();
            new PlacePart("place.noted", null, Rows(latest.Noted, showAccount))
            {
                Name = "noted",
                After = new Piece((ref Html w) => { for (var i = 0; i < sums.Count; i++) { if (i > 0) w.Text(" · "); w.Text(MoneyText.Shown(ref w, sums[i].Sum, sums[i].Key)); } }),
            }.Write(ref h);
        }
        List<IComponent> body = [booked.Count > 0 ? Rows(booked, showAccount, OneList) : new Card(null, new Muted(new T("place.none")))];
        if (allHref is not null)
            body.Add(new LinkButton(allHref, latest.Count > 1 ? "place.all_n" : "place.all", ButtonKind.Neutral) { IconName = Ic.List, Words = latest.Count > 1 ? [("n", latest.Count.ToString(System.Globalization.CultureInfo.InvariantCulture))] : null });
        new PlacePart("place.latest", null, [.. body]) { Name = "booked" }.Write(ref h);
    }

    public static Card Rows(IReadOnlyList<BookingDto> rows, bool showAccount, bool markNoted = false) => new(null, new RowList(rows.Select(b => new ListRow(
        new Piece((ref Html h) => BookingRows.Lead(ref h, b, square: true)),
        new Piece((ref Html h) => { h.Open(Tag.Span); h.Class("ak-one"u8); BookingRows.Title(ref h, new BRow(b, null, b.Currency, showAccount)); h.Close(Tag.Span); }),
        new Piece((ref Html h) =>
        {
            if (b.Day is { } day) { h.Text(Days.Near(ref h, day)); h.Text(" · "); }
            // in one list with the booked ones a noted row says that it is one
            if (markNoted && b.Status == "pending") { h.T("booking.pending"); h.Text(" · "); }
            // the purpose only where there is room for it, as in the draft
            if (b.PurposeShown.Length > 0 && b.Counterparty.Length > 0 && CounterpartyName.Purpose(b.PurposeShown, BookingRows.Name(b)) is { Text: { Length: > 0 } purpose }) { h.Open(Tag.Span); h.Class("ak-purpose"u8); h.Text(purpose); h.Text(" · "); h.Close(Tag.Span); }
            if (showAccount) h.Text(b.Names?.Account ?? ""); else if (b.IsTransfer) h.T("booking.transfer"); else if (b.Names?.Category is { } category) h.Text(category); else h.T("place.no_category");
        }),
        new Piece((ref Html h) => MoneyText.Write(ref h, b.Value, b.Currency, plusSign: true))) { Href = "/bookings/" + b.Id.ToString() }))) { Flush = true };
}
