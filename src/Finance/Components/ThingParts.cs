using System.Globalization;
using Base.Ui;
using Finance.Analysis;
using Finance.Bookings;
using Finance.Services;

namespace Finance.Pages;

/// <summary>What the pages of a merchant and of a category share: the figures of the head, the picture of twelve months and the latest bookings.</summary>
internal static class ThingParts
{
    /// <summary>The bookings a page shows; the whole list is one tap away.</summary>
    public const int Rows = 8;

    public static BookingsQuery Latest(Guid? merchant, Guid[]? categories, Guid? collection = null) => new(MerchantId: merchant, CategoryIds: categories, CollectionId: collection, NoFuture: true, Limit: Rows, WholeDays: false);

    public static ResultFigure[] Figures(ThingMonths m)
    {
        Piece Whole(decimal value) => new((ref Html h) => h.Text(PlanText.Whole(h, value, m.Currency)));
        return
        [
            new(m.Incoming ? "thing.month_in" : "thing.month_out", Whole(m.ThisMonth)),
            new("thing.average", m.Average is { } a ? Whole(a.Amount) : new Text("–"), m.Average is { } b ? new Piece((ref Html h) => h.Plural("thing.of_months", b.Months)) : null),
            new("thing.year", Whole(m.Year), m.Other != 0
                ? new Piece((ref Html h) => h.T(m.Incoming ? "thing.also_out" : "thing.also_in", "amount", PlanText.Whole(h, m.Other, m.Currency)))
                : new Piece((ref Html h) => h.Plural("categories.bookings", (int)Math.Min(m.Bookings, int.MaxValue)))),
        ];
    }

    /// <summary>A column a month; nothing without a booking in them.</summary>
    public static IComponent[] Course(ThingMonths m, int colour) => m.Year == 0 ? [] : [new ResultPart("thing.course", new Piece((ref Html h) =>
    {
        var german = h.Texts.Language == "de";
        var points = new Base.Ui.ChartPoint[m.Months.Count];
        for (var i = 0; i < points.Length; i++)
        {
            var month = m.Months[i].Month;
            points[i] = new(BudgetPieces.ShortMonth(h, month), [(double)m.Of(m.Months[i])], h.Plain("analysis.month" + month.Month.ToString(CultureInfo.InvariantCulture)) + " " + month.Year.ToString(CultureInfo.InvariantCulture));
        }
        new Chart("thing-months", [ChartSeries.Keyed(m.Incoming ? "analysis.income" : "start.t.spending") with { Cat = colour }], points) { Bare = true, Legend = ChartLegend.None, Kind = ChartKind.Bars, Form = PartForm.B, Height = 190, Format = v => PlanText.Number(german, (decimal)v, "#,##0") }.Write(ref h);
        if (m.Missing.Count > 0) new Muted(new Say("wealth.without", ("what", string.Join(", ", m.Missing)))).Write(ref h);
    }))];

    /// <summary>The latest bookings, each a link to its page, and the way to all of them in the list of Buchungen.</summary>
    public static ResultPart Bookings(BookingsView view, BookingsQuery all, Finance.Banks.BankPictures pictures)
    {
        if (view.Rows.Count == 0) return new ResultPart("place.part.bookings", new Muted("place.none"));
        return new ResultPart("place.part.bookings",
            new ResultRows(view.Rows.Take(Rows).Select(b => new ResultRow(new Piece((ref Html h) => BookingRows.Lead(ref h, b, size: AvatarSize.Tray)), new Piece((ref Html h) => BookingRows.Title(ref h, new BRow(b, null, b.Currency, true))),
                new Piece((ref Html h) =>
                {
                    if (b.Day is { } day) h.Text(Days.Near(ref h, day)); else h.T("bookings.no_day");
                    if (b.Names?.Account is { Length: > 0 } account) { h.Text(" · "); AccountMark.Line(ref h, view.Faces.GetValueOrDefault(b.AccountId), account, pictures); }
                }),
                new Piece((ref Html h) => MoneyText.Write(ref h, b.Value, b.Currency, plusSign: true)), "/bookings/" + b.Id.ToString("D")))),
            new KeyRow(new LinkButton(BookingsAddress.Href("/bookings", all), "thing.all_bookings", ButtonKind.Neutral) { IconName = Ic.List })) { Bare = true };
    }
}
