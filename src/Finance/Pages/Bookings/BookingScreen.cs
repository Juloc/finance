using System.Globalization;
using Base.Ui;
using Finance.Bookings;
using Finance.Budgets;
using Finance.Overview;
using Finance.Services;
using Finance.Worth;
using BaseChartPoint = Base.Ui.ChartPoint;

namespace Finance.Pages;

/// <summary>
/// The body of the page of one booking (the accepted draft "Buchung A"): at the left the head with its facts and the note; at the right the budget, the figures and months of the provider or contract, the latest bookings
/// there and where the row came from. A phone shows them in this order. It draws what the services read and works nothing out that they already give.
/// </summary>
public sealed class BookingScreen(BookingView item, BookingChoices names, OverviewView? overview, BookingAround? around, DateOnly today, bool editor) : IComponent
{
    public Finance.Banks.BankPictures? Pictures { get; init; }

    public const string Css = "p/BookingPage.css";

    // the booking as read, wearing the names of its category and merchant (the sign, the colour)
    private BookingDto B => around?.Named is { Names: { } words } ? item.Booking with { Names = words } : item.Booking;
    private string Here => "/bookings/" + B.Id;
    private bool Guest => item.Shared is not null;

    public void Write(ref Html h)
    {
        h.Use(Css);
        h.Use("p/BookingPage.js");
        h.Open(Tag.Div); h.Class("bp"u8);
        h.Open(Tag.Div); h.Class("bp-col"u8); h.Class("bp-main"u8);
        Head(ref h);
        Worth(ref h);
        Links(ref h);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("bp-col"u8); h.Class("bp-side"u8);
        if (around?.Budget is { } budget) Budget(ref h, budget);
        There(ref h);
        Latest(ref h);
        Origins(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    // ---- the head

    private void Head(ref Html h)
    {
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("bp-head"u8);
        h.Open(Tag.Div); h.Class("bp-top"u8);
        h.Open(Tag.Span); h.Class("bp-sign"u8); BookingRows.Lead(ref h, B, square: true, AvatarSize.PageHead); h.Close(Tag.Span);
        h.Open(Tag.Div); h.Class("bp-who"u8);
        h.Open(Tag.H2); BookingEditPage.Facts.Name(ref h, B); h.Close(Tag.H2);
        h.Open(Tag.Span); h.Class("rm"u8); LongDay(ref h); h.Close(Tag.Span);
        Extra(ref h);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("bp-amount"u8);
        MoneyText.Write(ref h, B.Value, B.Currency, plusSign: true);
        if (item.Split is { } split) BookingEditPage.Facts.Split(ref h, B, split);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        if (B.Status == "pending" && B.EndedAt is not null) new Notice("warn", new T("booking.gone_hint")).Write(ref h);
        FactList(ref h);
        Note(ref h);
        h.Close(Tag.Section);
    }

    /// <summary>"Heute, 22. Dezember 2026": the day the person sees (their own when they set one).</summary>
    private void LongDay(ref Html h)
    {
        if ((B.ShownDay ?? B.Day) is not { } day) { h.T("bookings.no_day"); return; }
        var diff = day.DayNumber - today.DayNumber;
        if (diff == 0) { h.T("day.today"); h.Text(", "); }
        else if (diff == -1) { h.T("day.yesterday"); h.Text(", "); }
        h.T("booking.long_day", ("day", day.Day.ToString(CultureInfo.InvariantCulture)), ("month", h.Plain("booking.month." + day.Month.ToString(CultureInfo.InvariantCulture))), ("year", day.Year.ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>What the date does not say, under it: the marks of the row, how it was paid, the day the bank booked it, the bank's own words.</summary>
    private void Extra(ref Html h)
    {
        var first = true;
        void Part(ref Html w) { if (!first) w.Text(" · "); first = false; }
        var b = B;
        var shown = b.Counterparty.Length > 0 && BookingRows.Name(b) != b.Counterparty;
        var booked = b.ShownDay is null && b.BookingDay is { } paid && b.ValueDay is { } value && value != paid;
        if (!(b.Status == "pending" || b.IsIgnored || b.Names?.ViaProvider == true || shown || booked || b.ShownDay is not null || b.ShownPurpose is not null)) return;
        h.Open(Tag.Span); h.Class("bp-extra"u8);
        if (b.Status == "pending") { Part(ref h); Badge.Write(ref h, b.EndedAt is null ? "booking.pending" : "booking.gone", b.EndedAt is null ? BadgeKind.Wait : BadgeKind.Gone); }
        if (b.IsIgnored) { Part(ref h); h.T("booking.ignored"); }
        if (b.Names?.ViaProvider == true) { Part(ref h); h.T("booking.via_provider"); }
        if (booked) { Part(ref h); h.T("booking.booked_on", ("day", Days.Shown(ref h, b.ValueDay!.Value))); }
        if (shown) { Part(ref h); h.T("booking.bank_text", ("text", b.Counterparty)); }
        if (b.ShownDay is not null || b.ShownPurpose is not null)
        { Part(ref h); h.T("booking.bank_original", ("text", (b.Purpose.Length > 0 ? b.Purpose + " · " : "") + (b.Day is { } own ? Days.Shown(ref h, own) : "–"))); }
        h.Close(Tag.Span);
    }

    // ---- the facts

    private void FactList(ref Html h)
    {
        var b = B;
        var account = names.Accounts.Concat(names.Shared ?? []).FirstOrDefault(a => a.Id == b.AccountId);
        var category = names.Categories.FirstOrDefault(x => x.Id == b.CategoryId)?.Name ?? b.Names?.Category;
        var collections = string.Join(", ", names.Collections.Where(x => b.CollectionIds.Contains(x.Id)).Select(x => x.Name));
        h.Open(Tag.Div); h.Class("bp-facts"u8);
        Fact(ref h, "booking.category", category ?? h.Plain("booking.none_f"), b.Names?.CategoryIcon is { } icon && IconSprite.Has(icon) ? icon : "tag", b.Names?.CategoryColor ?? 0, editor ? Here + "/category" : null);
        if (account is not null) Fact(ref h, "booking.account", account.Name, "bank", 0, "/accounts/" + b.AccountId, around?.Last4 is { Length: > 0 } last ? "…" + last : null, AccountMark.Of(account, Pictures));
        Fact(ref h, "booking.purpose_short", b.PurposeShown.Length > 0 ? b.PurposeShown : h.Plain("booking.none_m"), "file", 9, editor && !Guest ? Here + "/edit" : null);
        if (!Guest)
        {
            Fact(ref h, "booking.contract_short", item.Contract?.Name ?? h.Plain("booking.none_m"), "clock", 6, item.Contract is { } linked ? "/contracts/" + linked.Id : editor ? Here + "/contract" : null);
            if (item.Planned is { } planned) Fact(ref h, "planned.title", planned.Name, Ic.Calendar, 5, PlannedWords.Href(planned.Id));
            if (item.Rates is { } rates) Fact(ref h, "cards.plan", CardWords.Of(ref h, rates.Plan, rates.Currency), Ic.Repeat, 6, CardWords.Href(rates.Account));
            Fact(ref h, "booking.collection_short", collections.Length > 0 ? collections : h.Plain("booking.none_f"), Ic.Folder, 1, editor ? Here + "/collections" : null);
        }
        // the balance of the account after this one: the end of its day, and said as such when the day has more rows
        if (around?.After is { Amount: { } after })
            Fact(ref h, around.Alone ? "booking.balance_after" : "booking.balance_day", MoneyText.Shown(ref h, after, b.Currency), "wallet", 2, "/accounts/" + b.AccountId);
        h.Close(Tag.Div);
    }

    /// <summary>One fact as a tile: the sign, the word over it and the value. The page of a planned payment shows its facts the same way.</summary>
    internal static void Fact(ref Html h, string key, string value, string icon, int cat, string? href, string? number = null, IComponent? shown = null)
    {
        var tag = href is null ? Tag.Div : Tag.A;
        h.Open(tag); h.Class("bp-fact"u8); if (href is not null) h.Set(Attr.Href, href);
        new Avatar(value) { IconName = icon, Cat = cat, Square = true, Size = AvatarSize.Tray }.Write(ref h);
        h.Open(Tag.Span); h.Class("bp-words"u8);
        h.Open(Tag.Span); h.Class("rm"u8); h.T(key); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("rn"u8); h.Class("bp-value"u8);
        if (number is null) { if (shown is null) h.Text(value); else shown.Write(ref h); }
        else
        {
            // a long name is cut, the last digits never
            h.Class("bp-numbered"u8);
            h.Open(Tag.Span); if (shown is null) h.Text(value); else shown.Write(ref h); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Text(number); h.Close(Tag.Span);
        }
        h.Close(Tag.Span);
        h.Close(Tag.Span);
        h.Close(tag);
    }

    /// <summary>The note, written on the page: saved when the field is left (BookingPage.js), with a key without script.</summary>
    private void Note(ref Html h)
    {
        if (!editor)
        {
            if (B.Note.Length == 0) return;
            h.Open(Tag.P); h.Class("bp-note-read"u8); h.Text(B.Note); h.Close(Tag.P);
            return;
        }
        var version = B.UpdatedAt?.ToString("o", CultureInfo.InvariantCulture) ?? "";
        new Form(Here, [new Piece((ref Html w) =>
        {
            w.Open(Tag.Input); w.Set(Attr.Type, "hidden"); w.Set(Attr.NameOf, "version"); w.Set(Attr.Value, version);
            w.Open(Tag.Div); w.Class("field"u8);
            w.Open(Tag.Label); w.Set(Attr.For, "bp-note"); w.T("booking.note"); w.Close(Tag.Label);
            w.Open(Tag.Textarea); w.Class("textarea"u8); w.Set(Attr.Id, "bp-note"); w.Set(Attr.NameOf, "note"); w.Set(Attr.Rows, "1"); w.AttrT(Attr.Placeholder, "booking.note_write");
            w.Set(Attr.Autocomplete, "off"); w.Text(B.Note); w.Close(Tag.Textarea);
            w.Close(Tag.Div);
            w.Open(Tag.Button); w.Class("btn"u8); w.Class("sm"u8); w.Class("bp-save"u8); w.Set(Attr.Type, "submit"); w.T("common.save"); w.Close(Tag.Button);
        })]) { Id = "bp-note-form", Layout = "bp-note" }.Write(ref h);
    }

    // ---- "Hat es sich gelohnt?": one quiet row for an own booking that is money out

    private void Worth(ref Html h)
    {
        if (!editor || Guest || B.Value >= 0) return;
        var keys = new List<SegmentKey>(3);
        foreach (var r in WorthRules.Ratings) keys.Add(new(r, h.Plain(WorthWords.Key(r)), WorthWords.Icon(r), item.Worth == r));
        var form = new Form(Here, new HiddenField("chosen", item.Worth ?? ""), new SegmentPost("rating", "worth.title", null, keys)) { Layout = "" };
        new RowList(new ListRow(null, new T("worth.title"), null, form)) { Variant = ListVariant.Tray }.Write(ref h);
    }

    // ---- what points at other rows: split, transfer, refund

    private void Links(ref Html h)
    {
        var rows = new List<IComponent>();
        foreach (var line in item.Lines)
        {
            var category = names.Categories.FirstOrDefault(x => x.Id == line.CategoryId)?.Name;
            var amount = ImportAmount(line.Amount);
            rows.Add(new ListRow(null, new Piece((ref Html w) => { if (category is not null) w.Text(category); else w.T("analysis.no_category"); }),
                new Piece((ref Html w) => w.Text(line.Note.Length > 0 ? line.Note : w.Plain("booking.split"))), new Piece((ref Html w) => MoneyText.Write(ref w, amount, B.Currency, plusSign: true))) { Href = editor ? Here + "/split" : null });
        }
        if (item.PayLater is { } later) rows.Add(Later(later));
        if (item.TransferPartner is { } partner) rows.Add(Linked(partner, "booking.transfer", editor && !Guest ? Here + "/transfer" : "/bookings/" + partner.Id));
        else if (item.PayLater is { IsPurchase: true }) { if (editor && !Guest) rows.Add(new ListRow(null, new T("booking.transfer"), new Piece((ref Html w) => w.T("booking.transfer.to", ("name", "PayPal"))), []) { Href = Here + "/transfer" }); }
        else if (B.IsTransfer) rows.Add(new ListRow(null, new T("booking.transfer"), new T("booking.transfer.elsewhere"), []) { Href = editor && !Guest ? Here + "/transfer" : null });
        if (item.RefundOf is { } original) rows.Add(Linked(original, "booking.refund_of", "/bookings/" + original.Id));
        foreach (var refund in item.Refunds) rows.Add(Linked(refund, "booking.refunded_by", "/bookings/" + refund.Id));
        if (rows.Count == 0) return;
        h.Open(Tag.Div); h.Class("bp-tray"u8);
        new RowList([.. rows.Cast<ListRow>()]).Write(ref h);
        h.Close(Tag.Div);
    }

    private static decimal ImportAmount(string text) => PlanText.Num(text);

    /// <summary>PayPal "pay later": on the debit the purchase it paid, on the purchase the day it was taken from the bank; each with the way to the other.</summary>
    private static ListRow Later(Finance.Transfers.PayLaterOther other) =>
        new(null, new Piece((ref Html w) => w.T(other.IsPurchase ? "booking.paid_purchase" : "booking.debited_on", ("day", Days.Long(w, other.Day)))),
            new Piece((ref Html w) => w.T(other.IsPurchase ? "booking.not_counted_again" : "booking.debited_hint")), []) { Href = "/bookings/" + other.Id };

    private static ListRow Linked(LinkedBooking other, string key, string href)
    {
        var amount = ImportAmount(other.Amount);
        return new ListRow(null, new Piece((ref Html w) => w.Text(CounterpartyName.Shown(null, other.Counterparty))),
            new Piece((ref Html w) => { w.T(key); if (other.Day is { } d) { w.Text(" · "); w.Text(Days.Shown(ref w, d)); } }),
            new Piece((ref Html w) => MoneyText.Write(ref w, amount, other.Currency, plusSign: true))) { Href = href };
    }

    // ---- the budget

    private void Budget(ref Html h, BudgetRow budget)
    {
        var spent = PlanText.Num(budget.Spent);
        var limit = PlanText.Num(budget.Effective);
        var left = PlanText.Num(budget.Left);
        Title(ref h, "booking.budget_title", ("name", budget.Name));
        h.Open(Tag.A); h.Class("bp-budget"u8); h.Set(Attr.Href, "/budgets/" + budget.Id);
        h.Open(Tag.Span); h.Class("bp-mark"u8); BookingRows.Lead(ref h, B, square: true, AvatarSize.Tray); h.Close(Tag.Span);
        new Meter((double)spent, (double)limit)
        {
            LabelText = h.Plain("booking.budget_of_limit").Replace("{spent}", PlanText.Money(h, spent, budget.Currency), StringComparison.Ordinal).Replace("{limit}", PlanText.Money(h, limit, budget.Currency), StringComparison.Ordinal),
            Text = h.Plain(left < 0 ? "booking.budget_over" : "booking.budget_left").Replace("{amount}", PlanText.Money(h, Math.Abs(left), budget.Currency), StringComparison.Ordinal),
            Cat = B.Names?.CategoryColor, Tone = left < 0 ? "danger" : "",
        }.Write(ref h);
        h.Close(Tag.A);
        if (budget.PerDay is { } perDay && budget.PeriodStart <= today && today <= budget.PeriodEnd)
        {
            h.Open(Tag.P); h.Class("muted"u8); h.Class("bp-per-day"u8); h.T("budget.per_day", "amount", PlanText.Money(h, PlanText.Num(perDay), budget.Currency)); h.Close(Tag.P);
        }
    }

    private static void Title(ref Html h, string key, params (string Name, string Value)[] words)
    {
        h.Open(Tag.H2); h.Class("ct"u8); h.Class("bp-title"u8); h.T(key, words); h.Close(Tag.H2);
    }

    // ---- what the person pays there

    private string ThereName() => overview is { ByContract: true, ContractName: { } contract } ? contract : B.Counterparty.Length > 0 ? BookingRows.Name(B) : B.PurposeShown;

    private void There(ref Html h)
    {
        if (overview is null) return;
        var math = new OverviewMath(overview.Months, B.Currency);
        if (!math.Any) return;
        var (sum, count) = math.Year(today);
        var (color, spending) = (B.Names?.CategoryColor, B.Value < 0);
        Title(ref h, "booking.there", ("name", ThereName()));
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("bp-there"u8);
        h.Open(Tag.Div); h.Class("bp-figures"u8);
        Figure(ref h, count.ToString(CultureInfo.InvariantCulture), spending ? "booking.purchases" : "booking.payments");
        Figure(ref h, PlanText.Whole(h.Texts.Language, Math.Abs(sum), B.Currency), "booking.this_year");
        Figure(ref h, count == 0 ? "–" : PlanText.Money(h, Math.Abs(sum) / count, B.Currency), "booking.on_average");
        h.Close(Tag.Div);
        var bars = math.Bars(today, false);
        var points = new BaseChartPoint[bars.Count];
        for (var i = 0; i < bars.Count; i++)
        {
            var month = h.Plain("fmt.month." + bars[i].Month.Month.ToString(CultureInfo.InvariantCulture));
            points[i] = new BaseChartPoint(month, [(double)Math.Abs(bars[i].Sum)], month + " " + bars[i].Month.Year.ToString(CultureInfo.InvariantCulture));
        }
        var german = h.Texts.Language == "de";
        // the figures of the axis without the currency, the sums stand above
        new Chart("booking-months", [new ChartSeries("") { LabelKey = "overview.sum", Cat = color ?? 0 }], points)
        { Kind = ChartKind.Bars, Form = PartForm.B, Format = v => PlanText.Number(german, (decimal)v, "#,##0"), Height = 150 }.Write(ref h);
        h.Close(Tag.Section);
    }

    private static void Figure(ref Html h, string value, string key)
    {
        h.Open(Tag.Div); h.Open(Tag.B); h.Text(value); h.Close(Tag.B); h.Open(Tag.Span); h.Class("muted"u8); h.T(key); h.Close(Tag.Span); h.Close(Tag.Div);
    }

    private void Latest(ref Html h)
    {
        if (overview is null) return;
        var rows = overview.Rows.Where(r => r.Id != B.Id && r.Day is { } d && d <= today).Take(9).ToList();      // four in sight, nine where a very wide screen has the room (BookingPage.css)
        if (rows.Count == 0) return;
        var all = new OverviewMath(overview.Months, B.Currency).Count;
        Title(ref h, B.Value < 0 ? "booking.latest_there" : "booking.latest_from");
        h.Open(Tag.Div); h.Class("bp-tray"u8); h.Class("bp-latest"u8);
        new RowList([.. rows.Select(r => new ListRow(new Piece((ref Html w) => BookingRows.Lead(ref w, r, square: true)),
            new Piece((ref Html w) => w.T("booking.short_day", ("day", r.Day!.Value.Day.ToString(CultureInfo.InvariantCulture)), ("month", w.Plain("booking.month." + r.Day!.Value.Month.ToString(CultureInfo.InvariantCulture))))),
            new Piece((ref Html w) => w.Text(r.PurposeShown.Length > 0 ? r.PurposeShown : r.Names?.Account ?? "")),
            [new Piece((ref Html w) => MoneyText.Write(ref w, r.Value, r.Currency, plusSign: true))]) { Href = "/bookings/" + r.Id })]).Write(ref h);
        h.Close(Tag.Div);
        h.Open(Tag.P); h.Class("more-link"u8);
        h.Open(Tag.A); h.Set(Attr.Href, Here + "/overview"); h.T("booking.all_there", "n", all.ToString(CultureInfo.InvariantCulture)); Icon.WriteSmall(ref h, Ic.Right); h.Close(Tag.A);
        h.Close(Tag.P);
    }

    // ---- where the row came from

    private void Origins(ref Html h)
    {
        if (item.Origins is not { Count: > 0 } origins) return;
        Title(ref h, "booking.origin");
        h.Open(Tag.Div); h.Class("bp-tray"u8);
        new RowList([.. origins.Select(Origin)]).Write(ref h);
        h.Close(Tag.Div);
    }

    /// <summary>"Herkunft": one line a source: how it came (an import's file, a bank read, by hand, read again), when, the Finanzen version that wrote it, and the state (new, completed, confirmed, edited with the names of the fields).</summary>
    private static ListRow Origin(OriginLine o)
    {
        var title = new Piece((ref Html h) =>
        {
            h.T("origin.kind." + o.Kind, "name", o.Label);
            h.Text(" "); h.At(o.At);
        });
        var sub = new Piece((ref Html h) =>
        {
            if (o.Version.Length > 0) { h.T("origin.version", "version", o.Version); h.Text(" · "); }
            if (o.Effect == "edited" && o.Fields.Length > 0) h.T("origin.edited_fields", "fields", string.Join(", ", o.Fields));
            else h.T("origin.effect." + o.Effect);
        });
        return new ListRow(null, title, sub, []) { Href = o.ImportRunId is not null ? "/settings/import" : null };
    }
}
