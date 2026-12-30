using Base.Ui;
using Finance.Banks;
using Finance.Bookings;
using Finance.Expected;

namespace Finance.Pages;

/// <summary>
/// The one list of bookings by day (PAGES.md): what is to come on top, what is noted and booked under it, each day's head with the balance at its end. Buchungen, the page of an account and the page of a bank are this
/// list, over all accounts or over some.
/// </summary>
public static class BookingTimeline
{
    public const string Id = "bk";

    /// <summary>Whether the list is of one account: its rows need not name it.</summary>
    public static bool OneAccount(BookingsQuery q) => q.AccountId is not null || q.AccountIds is { Length: 1 };

    /// <summary>The rows of the list: the future days on top (the farthest first), then today and the past.</summary>
    public static List<BRow> Rows(BookingsView view, BookingsQuery query, DateOnly today, BankPictures pictures)
    {
        var one = OneAccount(query);
        var ends = view.DayEnds.ToDictionary(e => e.Day);
        var expected = (view.ExpectedEnds ?? []).ToDictionary(e => e.Day);
        var all = new List<BRow>(view.Ahead.Count + view.Rows.Count + (view.Plan?.Count ?? 0));
        // the future: the real rows that are pending or dated after today and what contracts and budgets expect, the farthest day on top and within a day by what it is (pending, contract, budget)
        var future = view.Ahead.Select(b => (Day: b.Day ?? DateOnly.MinValue, Rank: 0, Id: b.Id, Row: new BRow(b, null, view.Currency, !one, false, null, b.Day is { } d && expected.TryGetValue(d, out var x) ? x : null)))
            .Concat((view.Plan ?? []).Select(i => (i.Day, Rank: ExpectedGenerator.Rank(i.Source), Id: i.RefId, Row: BRow.OfPlan(i, !one, expected.GetValueOrDefault(i.Day), view.Look?.Names(i.AccountId, i.CategoryId)))))
            .OrderByDescending(x => x.Day).ThenBy(x => x.Rank).ThenBy(x => x.Id).Select(x => x.Row).ToList();
        // the list opens at today: on the first page the head of the first day that is not in the future holds the anchor, with the future days above it
        var anchored = query.After is not null || query.Before is not null;
        foreach (var r in future.Concat(view.Rows.Select(b => new BRow(b, null, view.Currency, !one))))
        {
            var isToday = !anchored && r.B.Day is { } day && day <= today;
            anchored |= isToday;
            all.Add(BookingRows.WithAccount(r, view, pictures) with { Today = isToday, End = r.Day <= today && ends.TryGetValue(r.Day, out var e) ? e : null });
        }
        return WarnOnce(all, today);
    }

    /// <summary>The warning that not every account has a balance stands once: at the newest day up to today that lacks one, else at the nearest day to come.</summary>
    private static List<BRow> WarnOnce(List<BRow> all, DateOnly today)
    {
        static bool Lacks(BRow r) => r.Expected is { Complete: false } || r.Expected is null && r.End is { Complete: false };
        var at = all.FirstOrDefault(r => r.Day <= today && Lacks(r)) ?? all.LastOrDefault(Lacks);
        if (at is not null) for (var i = 0; i < all.Count; i++) if (all[i].Day == at.Day) all[i] = all[i] with { Warn = true };
        return all;
    }

    /// <summary>
    /// The days with their ways to older and newer ones. <paramref name="path"/> is the page the real links lead to. <paramref name="slim"/>: the list stands in a part of another page: cards of two lines, no choosing.
    /// </summary>
    public static DayList<BRow> List(BookingsView view, BookingsQuery query, DateOnly today, BankPictures pictures, string path, IComponent empty, TableSelection<BRow>? selection, bool selectInBar) =>
        List(view, query, Rows(view, query, today, pictures), today, path, empty, selection, selectInBar, slim: false);

    private static DayList<BRow> List(BookingsView view, BookingsQuery query, List<BRow> rows, DateOnly today, string path, IComponent empty, TableSelection<BRow>? selection, bool selectInBar, bool slim)
    {
        (string, string)? as_ = slim ? ("slim", "1") : null;
        var older = view.Older is { } o ? new DayMore(BookingsAddress.Href(path, query, after: o), BookingsAddress.Href("/bookings/days", query, after: o, account: true, also: as_)) : (DayMore?)null;
        var newer = view.Newer is { } n ? new DayMore(BookingsAddress.Href(path, query, before: n), BookingsAddress.Href("/bookings/days", query, before: n, account: true, also: as_))
            : query.Before is not null || query.After is not null ? new DayMore(BookingsAddress.Href(path, query)) : (DayMore?)null;
        return BookingRows.List(rows, today, Id, older, newer, false, selection, empty, selectInBar, dense: !slim, cards: true);
    }

    /// <summary>How many days to come stand open above today on the page of an account and of a bank.</summary>
    private const int Near = 7;

    /// <summary>
    /// The list in a part of another page (an account's, a bank's): the days to come of the next <see cref="Near"/> days stand above today, the later ones are folded into one line above them, "Später: 24 bis 31. März".
    /// </summary>
    public static void Slim(ref Html h, BookingsView view, BookingsQuery query, DateOnly today, BankPictures pictures, string path, IComponent empty)
    {
        var rows = Rows(view, query, today, pictures);
        var first = query.After is null && query.Before is null;
        var later = first ? rows.Where(r => r.Day > today.AddDays(Near)).ToList() : [];
        if (later.Count > 0)
        {
            rows = rows.Where(r => r.Day <= today.AddDays(Near)).ToList();
            var (from, to) = (later.Min(r => r.Day), later.Max(r => r.Day));
            // the year once, at the end, where it is another than this one
            string Day(in Html w, DateOnly d) => ForecastText.Day(w, d, d.Year != today.Year && (d == to || from.Year != to.Year));
            var title = h.Plain(from == to ? "bookings.later_one" : "bookings.later")
                .Replace("{day}", Day(h, from), StringComparison.Ordinal)
                // of one month the first is only its number: "24 bis 31. März"
                .Replace("{from}", from.Year == to.Year && from.Month == to.Month ? from.Day.ToString(System.Globalization.CultureInfo.InvariantCulture) : Day(h, from), StringComparison.Ordinal)
                .Replace("{to}", Day(h, to), StringComparison.Ordinal);
            new FoldCard("bookings.label", BookingRows.List(later, today, Id + "-later", null, null, false, null, null, false, dense: false, cards: true)) { TitleText = title, Quiet = true }.Write(ref h);
        }
        if (rows.Count == 0 && later.Count > 0) return;
        List(view, query, rows, today, path, empty, null, false, slim: true).Write(ref h);
    }

    /// <summary>With accounts chosen: one quiet line above the days to come, how much of them names no account, leading to it.</summary>
    public static void Unassigned(ref Html h, BookingsView view, BookingsQuery query)
    {
        if (view.Unassigned.Count == 0) return;
        var sums = string.Empty;
        foreach (var g in view.Unassigned.GroupBy(r => r.Currency, StringComparer.Ordinal))
            sums += (sums.Length > 0 ? " · " : "") + MoneyText.Shown(ref h, g.Sum(r => r.Amount), g.Key);
        new LinkButton(BookingsAddress.Href("/bookings/unassigned", query with { After = null, Before = null }, account: true), "bookings.unassigned", ButtonKind.Quiet)
        {
            Dialog = true, Words = [("n", view.Unassigned.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("sum", sums)],
        }.Write(ref h);
    }

    /// <summary>The key back to today, which the page's script shows while today is out of sight.</summary>
    public static void TodayKey(ref Html h)
    {
        h.Open(Tag.A); h.Class("btn"u8); h.Class("go"u8); h.Class("fin-today"u8); h.Set(Attr.Href, "#today"); h.Flag(Attr.Hidden);
        Icon.WriteSmall(ref h, Ic.Calendar);
        h.Open(Tag.Span); h.T("day.today"); h.Close(Tag.Span);
        h.Close(Tag.A);
    }
}
