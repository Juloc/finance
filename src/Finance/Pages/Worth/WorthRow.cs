using System.Globalization;
using Base.Ui;
using Finance.Services;
using Finance.Worth;

namespace Finance.Pages;

/// <summary>
/// One purchase of "Hat es sich gelohnt?": the row leads to the booking, the three keys lie on the same plate under it (a link may not hold them, and <see cref="ListRow"/> has no such place, docs/BASE-SWITCH.md). The sign is the category's;
/// under the name stand the amount, the day and how long ago, then what else helps to remember.
/// </summary>
/// <param name="postTo">Where a key posts; null: no keys (the person may not write).</param>
internal sealed class WorthRow(WorthItem item, DateOnly today, string? postTo, string part) : IComponent
{
    public Finance.Banks.BankPictures? Pictures { get; init; }

    /// <summary>What fits a line of a 390 px screen.</summary>
    internal const int Line = 38;

    public void Write(ref Html h)
    {
        var id = item.Id.ToString("D");
        var name = "w" + item.Id.ToString("N");
        h.Open(Tag.Li);
        h.Open(Tag.A); h.Class("row"u8); h.Class("wrap"u8); h.Set(Attr.Href, "/bookings/" + id); h.Set(Attr.AriaLabelledBy, name);
        PartRow.Tile(item.Icon is { } own && IconSprite.Has(own) ? own : Sym.Tag, item.Category is null ? 9 : item.Color).Write(ref h);
        h.Open(Tag.Div); h.Class("g"u8);
        h.Open(Tag.Span); h.Class("rn"u8); h.Set(Attr.Id, name); h.Text(item.Payee); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("rm"u8);
        h.Open(Tag.B); h.Text(PlanText.Money(h, item.Amount, item.Currency)); h.Close(Tag.B);
        h.Text(" · " + ForecastText.Weekday(h, item.Day) + " " + ContractWords.Short(h, item.Day, today) + " · " + Ago(h));
        h.Close(Tag.Span);
        if (Remember(item, h.Plain("worth.no_category")) is { Length: > 0 } remember) {
            h.Open(Tag.Span); h.Class("rm"u8);
            // the account, where it fits the line, stands first and wears its sign
            if (item.Face is { } face && item.Account is { } account && remember.StartsWith(account, StringComparison.Ordinal))
            {
                new AccountMark(face, Pictures) { Named = true }.Write(ref h);
                h.Text(remember[account.Length..]);
            }
            else h.Text(remember);
            h.Close(Tag.Span);
        }
        h.Close(Tag.Div);
        h.Close(Tag.A);
        if (postTo is not null)
        {
            h.Use("c/RowFold.css");
            h.Open(Tag.Div); h.Class("row-fold"u8);
            var keys = new List<SegmentKey>(3);
            foreach (var r in WorthRules.Ratings) keys.Add(new(r, h.Plain(WorthWords.Key(r)), WorthWords.Icon(r), item.Rating == r));
            new Form(postTo, new HiddenField("booking", id), new HiddenField("chosen", item.Rating ?? ""), new SegmentPost("rating", "worth.title", null, keys)) { Layout = "", SwapParts = [part] }.Write(ref h);
            h.Close(Tag.Div);
        }
        h.Close(Tag.Li);
    }

    private string Ago(in Html h) => (today.DayNumber - item.Day.DayNumber) switch
    {
        <= 0 => h.Plain("worth.today"),
        1 => h.Plain("worth.yesterday"),
        var n => h.Plain("worth.days_ago").Replace("{n}", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal),
    };

    /// <summary>
    /// The account (where there are several), the category and the note or the collection, as many as fit a line, never a part of one: the note goes first into the line, then the account, then the category. A note that is longer than a line
    /// stands alone, ending after a whole word.
    /// </summary>
    internal static string Remember(WorthItem item, string noCategory)
    {
        var note = string.Join(' ', (item.Note.Length > 0 ? item.Note : item.Collection ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        // a single word longer than a line stays whole: the browser wraps it
        if (note.Length > Line) return note.LastIndexOf(' ', Line - 2) is > 0 and var at ? note[..at] + " …" : note;
        var room = Line - note.Length;
        string? Fits(string? text)
        {
            if (text is null) return null;
            var cost = text.Length + (room == Line ? 0 : 3);
            if (cost > room) return null;
            room -= cost;
            return text;
        }
        var account = Fits(item.Account);
        var category = Fits(item.Category ?? noCategory);
        // a name too long for the line with the rest is still said when it stands alone
        if (account is null && category is null && note.Length == 0) return item.Account ?? item.Category ?? noCategory;
        return string.Join(" · ", new[] { account, category, note }.Where(x => x is { Length: > 0 }));
    }
}
