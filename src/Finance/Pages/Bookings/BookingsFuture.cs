using System.Text;
using Base.Ui;

namespace Finance.Pages;

/// <summary>
/// What is still to come, folded above today on the first page of Buchungen (PAGES.md, the owner's order of 2026-12-11): one closed <c>&lt;details&gt;</c>, so the page starts at today without script. The summary names the
/// count, the next two rows in one line, how far the future reaches and what the balance is expected to be at its end; opened, it holds the future days as day cards, the nearest day first.
/// </summary>
public sealed class BookingsFuture(IReadOnlyList<BRow> rows, DateOnly today, DayMore? later) : IComponent
{
    public void Write(ref Html h)
    {
        if (rows.Count == 0) return;
        var last = rows[^1];
        h.Open(Tag.Details); h.Class("bk-future"u8);
        h.Open(Tag.Summary); h.Class("bk-future-head"u8);
        Icon.Write(ref h, Ic.Down, "fold-chevron");
        h.Open(Tag.Span); h.Class("bk-future-text"u8);
        h.Open(Tag.Strong); h.Plural("bookings.future.title", rows.Count); h.Close(Tag.Strong);
        h.Open(Tag.Span); h.Class("bk-future-next"u8);
        for (var i = 0; i < Math.Min(2, rows.Count); i++)
        {
            var r = rows[i];
            if (i > 0) h.Text(" · ");
            h.Text(Encoding.UTF8.GetString(h.Texts.Get("day.wd." + (int)r.Day.DayOfWeek)).Substring(0, 2) + " ");
            BookingRows.Title(ref h, r);
            h.Text(" ");
            h.Text(Finance.Pages.PlanText.Money(h, r.B.Value, r.Currency));
        }
        h.Close(Tag.Span);
        h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("bk-future-end"u8);
        h.Open(Tag.Span);
        h.T("bookings.future.until", "month", Encoding.UTF8.GetString(h.Texts.Get("day.mon." + last.Day.Month)) + " " + last.Day.Year);
        h.Close(Tag.Span);
        if (last.Expected is { Amount: { } expected })
        {
            h.Open(Tag.Span); h.T("bookings.expected_balance", "amount", PlanText.Money(h, expected, last.Currency)); h.Close(Tag.Span);
        }
        h.Close(Tag.Span);
        h.Close(Tag.Summary);
        h.Open(Tag.Div); h.Class("bk-future-body"u8);
        BookingRows.List(rows, today, "bkf", null, later, false, null, null).Write(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Details);
    }
}
