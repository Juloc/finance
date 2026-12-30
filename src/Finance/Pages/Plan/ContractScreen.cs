using System.Globalization;
using Base.Ui;
using Finance.Bookings;
using Finance.Contracts;
using Finance.Hints;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// One contract as the accepted draft "Vertrag A" draws it: the large head (what it costs, the next payment, by when to cancel), then what happens when it is cancelled and the price with its course, the payments of this year,
/// and what was entered. Every figure is a figure of the services; what there is no data for is left out or said to be empty.
/// </summary>
internal sealed class ContractScreen(ContractDetail detail, BookingChoices choices, Finance.Loans.LoanRow? loan, bool write, DateOnly today) : IComponent
{
    public Finance.Banks.BankPictures? Pictures { get; init; }

    public const int PaymentsOfYearShown = 8, PaymentsInCourse = 12;

    private readonly ContractRow _row = detail.Contract;

    /// <summary>The tips about this contract: a quiet row to Spartipps, only when there is one.</summary>
    public IReadOnlyList<Finance.Tips.Tip> Tips { get; init; } = [];

    private string Here => "/contracts/" + _row.Id.ToString("D");

    private Dictionary<Guid, ContractCategory> Categories => choices.Categories.ToDictionary(c => c.Id, c => new ContractCategory(c.Name, c.ParentId, c.Color, c.Icon));

    public void Write(ref Html h)
    {
        h.Use(ContractWords.Css); h.Use(ResultPart.Css);
        h.Open(Tag.Div); h.Class("vc"u8);
        // the card "Kündigung" says the day to cancel by itself; what else needs an answer stands on top
        var asks = detail.Hints.Where(x => _row.CancelBy is null || !x.Key.EndsWith(":deadline", StringComparison.Ordinal)).ToList();
        if (write && asks.Count > 0) Needs(ref h, asks);
        Head(ref h);
        h.Open(Tag.Div); h.Class("vc-cols"u8);
        h.Open(Tag.Div); h.Class("vc-col"u8);
        // who may answer reads it at the top, with the two answers
        if (!write && _row.MissingSince is not null) new Notice("warn", new T("contract.missing")).Write(ref h);
        Cancel(ref h);
        Coming(ref h);
        Price(ref h);
        Changes(ref h);
        if (Tips.Count > 0) TipRow(ref h);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("vc-col"u8); Planned(ref h); Payments(ref h); h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("vc-col"u8); Facts(ref h); h.Close(Tag.Div);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    private void TipRow(ref Html h)
    {
        var words = new TipWords(_row.Currency, today);
        new RowList(new ListRow(TipWords.Sign(Tips[0]), new T("tips.title"), new Piece((ref Html w) => w.Text(string.Join(" · ", Words(w))))) { Href = "/tips" }) { Variant = ListVariant.Tray }.Write(ref h);

        IEnumerable<string> Words(Html w)
        {
            var list = new List<string>();
            foreach (var t in Tips) list.Add(words.Title(w, t));
            return list;
        }
    }

    /// <summary>The hints of "Braucht dich" about this contract, the same sentences and the same two answers.</summary>
    private void Needs(ref Html h, IReadOnlyList<Finance.Hints.Hint> hints)
    {
        var lines = new ContractHintLines(detail.Rows, detail.PriceChange is { } change ? [change] : [], [], Categories, Here, today);
        h.Open(Tag.Div); h.Class("vt-main"u8);
        h.Open(Tag.Section); h.Class("vt-grp"u8); h.Class("vt-needs"u8);
        lines.Write(ref h, hints);
        h.Close(Tag.Section);
        h.Close(Tag.Div);
    }

    /// <summary>"um einen Monat", "um 2 Jahre": how long one more term is.</summary>
    private string Period(in Html h) =>
        _row.RenewMonths is not { } months ? Period(h, _row.Cycle, _row.Interval) : months % 12 == 0 ? Period(h, "yearly", months / 12) : Period(h, "monthly", months);

    /// <summary>The same as the sentence about cancelling says it: "läuft er ein Jahr weiter".</summary>
    private string Span(in Html h) =>
        _row.RenewMonths is not { } months ? Span(h, _row.Cycle, _row.Interval) : months % 12 == 0 ? Span(h, "yearly", months / 12) : Span(h, "monthly", months);

    private static string Span(in Html h, string cycle, int n) =>
        h.Plain("contracts.span." + cycle + (n == 1 ? "_one" : "")).Replace("{n}", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    private static string Period(in Html h, string cycle, int n) =>
        h.Plain("contracts.period." + cycle + (n == 1 ? "_one" : "")).Replace("{n}", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    /// <summary>What one more term costs: the payments that fall in it (one, when it renews by its payment rhythm).</summary>
    private decimal TermCost() => _row.RenewMonths is { } months
        ? Math.Round(PlanText.Num(_row.Amount) * ContractCycle.PeriodsPerYear(_row.Cycle, _row.Interval) * months / 12m, Money.Digits(_row.Currency), MidpointRounding.AwayFromZero)
        : PlanText.Num(_row.Amount);

    private void Head(ref Html h)
    {
        var category = choices.Categories.FirstOrDefault(x => x.Id == _row.CategoryId)?.Name;
        var account = choices.Accounts.FirstOrDefault(x => x.Id == _row.AccountId);
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("vc-head"u8);
        h.Open(Tag.Div); h.Class("vc-who"u8);
        ContractWords.Sign(ref h, _row, Categories, AvatarSize.PageHead);
        h.Open(Tag.Div);
        h.Open(Tag.H2); h.Text(_row.Name); h.Close(Tag.H2);
        h.Open(Tag.Span); h.Class("vt-rm"u8);
        var first = true;
        if (category is not null) { PlanText.Dot(ref h, ref first); h.Text(category); }
        PlanText.Dot(ref h, ref first); h.Text(ContractWords.Rhythm(h, _row.Cycle, _row.Interval));
        if (account is not null) { PlanText.Dot(ref h, ref first); AccountMark.Of(account, Pictures).Write(ref h); }
        h.Close(Tag.Span);
        h.Close(Tag.Div);
        h.Close(Tag.Div);

        var costs = _row.Direction == "income" ? ContractWords.Plus(h, PlanText.Num(_row.Amount), _row.Currency) : ContractWords.Money(h, PlanText.Num(_row.Amount), _row.Currency);
        Figure(ref h, h.Plain(_row.Direction == "income" ? "contracts.brings" : "contracts.costs"), costs,
            h.Plain("contracts.group.a_year").Replace("{amount}", ContractWords.Money(h, PlanText.Num(_row.PerYear), _row.Currency), StringComparison.Ordinal),
            !_row.Ended && _row.Ahead.FirstOrDefault(a => a.Amount is not null) is { Amount: { } to } coming ? h.Plain("contract.from_day_amount").Replace("{day}", ContractWords.Near(h, coming.Day, today), StringComparison.Ordinal)
                .Replace("{amount}", ContractWords.Money(h, PlanText.Num(to), _row.Currency), StringComparison.Ordinal) : null);
        if (_row.Ended)
        {
            if (_row.EndsOn is { } ended) Figure(ref h, h.Plain("contracts.state.ended"), ContractWords.Short(h, ended, today), "");
        }
        else
        {
            if (_row.StoppedSince is { } since) Figure(ref h, h.Plain("contracts.group.due.none"), ContractWords.Month(h, since, today), "");
            else if (_row.NextDay is { } next) Figure(ref h, h.Plain("contract.next_payment"), ContractWords.Short(h, next, today), InDays(h, next.DayNumber - today.DayNumber));
            else if (_row.EndsOn is { } last) Figure(ref h, h.Plain("contracts.ends_head"), ContractWords.Short(h, last, today), InDays(h, last.DayNumber - today.DayNumber));
            if (_row.CancelBy is { } by)
            {
                var days = by.DayNumber - today.DayNumber;
                h.Open(Tag.Div); h.Class("vc-z"u8);
                h.Open(Tag.Span); h.T("contract.cancel_until"); h.Close(Tag.Span);
                h.Open(Tag.B); h.Text(ContractWords.Short(h, by, today)); h.Close(Tag.B);
                if (HintRules.DeadlineSoon(by, today)) BudgetPieces.Tag(ref h, "warn", Days(h, days));
                else { h.Open(Tag.Span); h.Text(InDays(h, days)); h.Close(Tag.Span); }
                h.Close(Tag.Div);
            }
            else if (_row.NextDay is not null && _row.EndsOn is { } until) Figure(ref h, h.Plain("contracts.ends_head"), ContractWords.Short(h, until, today), InDays(h, until.DayNumber - today.DayNumber));
        }
        h.Close(Tag.Section);
    }

    internal static string InDays(in Html h, int days) =>
        days == 0 ? h.Plain("contracts.today") : days == 1 ? h.Plain("contracts.tomorrow") : h.Plain("contracts.in_days").Replace("{n}", days.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    private static string Days(in Html h, int days) => h.Plain(days == 1 ? "contracts.days_one" : "contracts.days_many").Replace("{n}", days.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    private static void Figure(ref Html h, string word, string value, string under, string? then = null)
    {
        h.Open(Tag.Div); h.Class("vc-z"u8);
        h.Open(Tag.Span); h.Text(word); h.Close(Tag.Span);
        h.Open(Tag.B); h.Text(value); h.Close(Tag.B);
        h.Open(Tag.Span); h.Text(under); h.Close(Tag.Span);
        if (then is not null) { h.Open(Tag.Span); h.Class("vc-then"u8); h.Text(then); h.Close(Tag.Span); }
        h.Close(Tag.Div);
    }

    private static void Title(ref Html h, string title, string? right = null)
    {
        h.Open(Tag.H2); h.Class("vc-title"u8);
        h.Open(Tag.Span); h.Text(title); h.Close(Tag.Span);
        if (right is not null) { h.Open(Tag.B); h.Text(right); h.Close(Tag.B); }
        h.Close(Tag.H2);
    }

    private void Cancel(ref Html h)
    {
        h.Open(Tag.Div); h.Class("vc-part"u8);
        Title(ref h, h.Plain("contracts.cancel_card"));
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("vc-cancel"u8);
        h.Open(Tag.P);
        if (_row.Ended && _row.EndsOn is { } over) h.T("contracts.cancel.over", "day", ContractWords.Long(h, over));
        else if (_row.Ended) h.T("contract.ended_hint");
        else if (_row.Cancelled)
        {
            if (_row.EndsOn is { } ends) h.T("contracts.cancel.done", "day", ContractWords.Long(h, ends));
            else h.T("contracts.cancel.done_open");
        }
        else if (_row.CancelBy is { } by && detail.SuggestedEnd is { } end)
        {
            var sentence = h.Plain("contracts.cancel.by").Replace("{end}", ContractWords.Near(h, end, today), StringComparison.Ordinal).Split("{day}", 2);
            h.Text(sentence[0]);
            h.Open(Tag.B); h.Text(ContractWords.Near(h, by, today)); h.Close(Tag.B);
            if (sentence.Length > 1) h.Text(sentence[1]);
            if (_row.AutoRenews)
            {
                h.Text(" ");
                h.T("contracts.cancel.else", ("period", Span(h)), ("amount", ContractWords.Money(h, TermCost(), _row.Currency)));
            }
        }
        else h.T("contracts.cancel.no_term");
        h.Close(Tag.P);
        if (write)
        {
            h.Use("c/DialogHost.js");
            h.Open(Tag.Div); h.Class("cluster"u8);
            if (!_row.Ended)
            {
                h.Open(Tag.A); h.Class("btn"u8); if (_row.CancelBy is not null) h.Class("go"u8); h.Set(Attr.Href, ContractCancelPage.Href(_row.Id)); h.Flag(Attr.DataDialog);
                Icon.WriteSmall(ref h, _row.Cancelled ? Ic.Edit : Ic.XCircle); h.T(_row.Cancelled ? "contracts.cancel.change" : "contracts.hint.cancelled"); h.Close(Tag.A);
            }
            if (_row.Ended || _row.Cancelled)
                new Form(Here, new HiddenField("do", "reactivate"), new Button("contract.reactivate", ButtonKind.Quiet) { IconName = Ic.Repeat }) { Layout = "" }.Write(ref h);
            h.Close(Tag.Div);
        }
        h.Close(Tag.Section);
        h.Close(Tag.Div);
    }

    private void Price(ref Html h)
    {
        var steps = ContractFigures.Steps(detail.Course.Where(p => p.Day is not null).Select(p => (p.Day!.Value, p.Amount)));
        h.Open(Tag.Div); h.Class("vc-part"u8);
        Title(ref h, h.Plain("contracts.price_card"));
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("vc-price"u8);
        if (detail.PriceChange is { } change)
        {
            h.Open(Tag.P);
            h.T("contract.price_change", ("from", ContractWords.Money(h, PlanText.Num(change.OldAmount), change.Currency)), ("to", ContractWords.Money(h, PlanText.Num(change.NewAmount), change.Currency)), ("change", PlanText.PriceChange(h, change.Percent)));
            h.Close(Tag.P);
            // asked at the top already; here only when the question was put off there
            if (write && detail.Hints.All(x => x.Key != ContractHints.PriceKey(change.Id))) new HintAnswerKeys(new HintKey("contracts.hint.right", Ic.Check, Here, [("do", "price_confirm"), ("change", change.Id.ToString("D"))]), new HintKey("contracts.hint.wrong", Ic.X, Here, [("do", "price_ignore"), ("change", change.Id.ToString("D"))])).Write(ref h);
        }
        if (steps.Count == 0) new Muted("contract.no_payments").Write(ref h);
        else
        {
            Course(ref h);
            h.Open(Tag.Div); h.Class("vc-two"u8);
            var now = steps[^1];
            h.Open(Tag.Div);
            h.Open(Tag.B); h.Text(ContractWords.Money(h, now.Amount, _row.Currency)); h.Close(Tag.B);
            h.Open(Tag.Span);
            h.T("contracts.since", "day", ContractWords.MonthYear(h, now.From));
            if (steps.Count > 1) { var diff = now.Amount - steps[^2].Amount; h.Text(", " + (diff > 0 ? "+" : "−") + (diff == decimal.Truncate(diff) ? PlanText.Whole(h, Math.Abs(diff), _row.Currency) : ContractWords.Money(h, Math.Abs(diff), _row.Currency))); }
            h.Close(Tag.Span);
            h.Close(Tag.Div);
            if (steps.Count > 1)
            {
                var before = steps[^2];
                h.Open(Tag.Div);
                h.Open(Tag.B); h.Text(ContractWords.Money(h, before.Amount, _row.Currency)); h.Close(Tag.B);
                h.Open(Tag.Span); h.T("contracts.from_to", ("from", ContractWords.MonthYear(h, before.From)), ("to", ContractWords.MonthYear(h, before.To))); h.Close(Tag.Span);
                h.Close(Tag.Div);
            }
            h.Close(Tag.Div);
        }
        h.Close(Tag.Section);
        h.Close(Tag.Div);
    }

    /// <summary>The last twelve payments as the base's columns in the category's colour.</summary>
    private void Course(ref Html h)
    {
        var paid = detail.Course.Where(p => p.Day is not null).TakeLast(PaymentsInCourse).ToList();
        var points = new Base.Ui.ChartPoint[paid.Count];
        for (var i = 0; i < points.Length; i++)
        {
            var day = paid[i].Day!.Value;
            var month = BudgetPieces.Month(h, day);
            points[i] = new(month.Length > 3 ? month[..3] : month, [(double)Math.Abs(paid[i].Amount)], ContractWords.MonthYear(h, day));
        }
        var german = h.Texts.Language == "de";
        new Chart("contract-course", [ChartSeries.Keyed("contract.spark_label") with { Cat = ContractWords.Colour(_row, Categories) }], points)
        { Bare = true, Legend = ChartLegend.None, Kind = ChartKind.Bars, Form = PartForm.B, Height = 150, Format = v => PlanText.Number(german, (decimal)v, "#,##0.##") }.Write(ref h);
    }

    /// <summary>The planned payments that belong to the contract and have not come yet; nothing when there is none.</summary>
    private void Planned(ref Html h)
    {
        if (detail.Planned.Count == 0) return;
        h.Open(Tag.Div); h.Class("vc-part"u8);
        Title(ref h, h.Plain("planned.many"));
        h.Open(Tag.Ul); h.Class("vt-tray"u8); h.Class("vc-payments"u8);
        foreach (var p in detail.Planned)
        {
            var under = PlannedWords.When(h, p) + (p.About ? " · " + h.Plain("planned.about") : "") + (p.Status is "late" or "missing" ? " · " + h.Plain("planned.not_yet") : "");
            Ahead(ref h, PlannedWords.Href(p.Id), p.Name, under, PlannedWords.Sum(h, p));
        }
        h.Close(Tag.Ul);
        h.Close(Tag.Div);
    }

    /// <summary>The changes that are still to come (14.14): the day, the new amount, the new account. A tap opens the window that changes or removes one.</summary>
    private void Coming(ref Html h)
    {
        if (_row.Ended || _row.Ahead.Count == 0) return;
        h.Open(Tag.Div); h.Class("vc-part"u8);
        Title(ref h, h.Plain("contract.ahead"));
        h.Open(Tag.Ul); h.Class("vt-tray"u8); h.Class("vc-payments"u8);
        foreach (var a in _row.Ahead)
            Ahead(ref h, write ? Here + "/change?ahead=" + a.Id.ToString("D") : null, h.Plain("contract.from_day").Replace("{day}", ContractWords.Near(h, a.Day, today), StringComparison.Ordinal),
                choices.Accounts.FirstOrDefault(x => x.Id == a.AccountId)?.Name is { } account ? h.Plain("contract.from_account").Replace("{account}", account, StringComparison.Ordinal) : InDays(h, a.Day.DayNumber - today.DayNumber),
                a.Amount is { } to ? ContractWords.Money(h, PlanText.Num(to), _row.Currency) : "");
        h.Close(Tag.Ul);
        h.Close(Tag.Div);
    }

    /// <summary>A row of something that is still to come; it opens as a window.</summary>
    private void Ahead(ref Html h, string? href, string name, string under, string amount)
    {
        h.Use("c/DialogHost.js");
        var tag = href is null ? Tag.Div : Tag.A;
        h.Open(Tag.Li);
        h.Open(tag); h.Class("vt-row"u8); h.Class("vc-pay"u8); if (href is not null) { h.Set(Attr.Href, href); h.Flag(Attr.DataDialog); }
        new Avatar(name) { IconName = Ic.Calendar, Cat = ContractWords.Colour(_row, Categories), Square = true, Size = AvatarSize.Tray }.Write(ref h);
        h.Open(Tag.Span); h.Class("vt-g"u8);
        h.Open(Tag.Span); h.Class("vt-rn"u8); h.Text(name); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("vt-rm"u8); h.Text(under); h.Close(Tag.Span);
        h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("vt-num"u8); h.Open(Tag.B); h.Text(amount); h.Close(Tag.B); h.Close(Tag.Span);
        h.Close(tag);
        h.Close(Tag.Li);
    }

    private void Payments(ref Html h)
    {
        var year = detail.ThisYear.Where(p => p.Day is not null).ToList();
        var shown = year.Count > 0 ? year.Take(PaymentsOfYearShown).ToList() : detail.Payments.Take(PaymentsOfYearShown).ToList();
        h.Open(Tag.Div); h.Class("vc-part"u8);
        if (year.Count > 0)
        {
            var sum = year.Where(p => p.Status == "booked" && p.Currency == _row.Currency).Sum(p => p.Amount);
            Title(ref h, h.Plain("contracts.payments_year").Replace("{year}", today.Year.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal), (sum > 0 ? "+" : sum < 0 ? "−" : "") + ContractWords.Money(h, Math.Abs(sum), _row.Currency));
        }
        else Title(ref h, h.Plain("contract.payments"));
        if (shown.Count == 0) { h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); new Muted("contract.no_payments").Write(ref h); h.Close(Tag.Section); h.Close(Tag.Div); return; }
        h.Open(Tag.Ul); h.Class("vt-tray"u8); h.Class("vc-payments"u8);
        foreach (var p in shown)
        {
            h.Open(Tag.Li);
            h.Open(Tag.A); h.Class("vt-row"u8); h.Class("vc-pay"u8); h.SetUrl(Attr.Href, "/bookings/", p.Id);
            ContractWords.Sign(ref h, _row, Categories);
            h.Open(Tag.Span); h.Class("vt-g"u8);
            h.Open(Tag.Span); h.Class("vt-rn"u8);
            if (p.Day is { } d) h.Text(d.Year == today.Year ? d.Day.ToString(CultureInfo.InvariantCulture) + ". " + BudgetPieces.Month(h, d) : ContractWords.Long(h, d)); else h.T("bookings.no_day");
            h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("vt-rm"u8);
            var purpose = CounterpartyName.Display(p.Purpose);
            var first = true;
            if (purpose.Length > 0) { PlanText.Dot(ref h, ref first); h.Text(purpose.Length > 40 ? purpose[..40] + "…" : purpose); }
            if (p.Account.Length > 0)
            {
                PlanText.Dot(ref h, ref first);
                if (choices.Accounts.FirstOrDefault(x => x.Id == p.AccountId) is { } from) AccountMark.Of(from, Pictures).Write(ref h); else h.Text(p.Account);
            }
            if (p.Status == "pending") { PlanText.Dot(ref h, ref first); h.T("booking.pending"); }
            h.Close(Tag.Span);
            h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("vt-num"u8); h.Open(Tag.B); MoneyText.Write(ref h, p.Amount, p.Currency, plusSign: true); h.Close(Tag.B); h.Close(Tag.Span);
            h.Close(Tag.A);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        if (_row.Payments > 0)
        {
            h.Open(Tag.P); h.Class("vc-all"u8);
            h.Open(Tag.A); h.SetUrl(Attr.Href, "/overview?contractId=", _row.Id);
            h.T(_row.Payments == 1 ? "contracts.all_one" : "contracts.all_many", "n", _row.Payments.ToString(CultureInfo.InvariantCulture));
            Icon.WriteSmall(ref h, Ic.Right);
            h.Close(Tag.A);
            h.Close(Tag.P);
        }
        h.Close(Tag.Div);
    }

    private void Facts(ref Html h)
    {
        h.Open(Tag.Div); h.Class("vc-part"u8);
        Title(ref h, h.Plain("contract.details"));
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8);
        h.Open(Tag.Dl); h.Class("vc-facts"u8);
        var firstPaid = detail.Course.FirstOrDefault()?.Day;
        Fact(ref h, "contracts.fact.since", ContractWords.Long(h, firstPaid is { } f && f < _row.AnchorOn ? f : _row.AnchorOn));
        if (_row.EndsOn is { } ends) Fact(ref h, "contract.ends_on", ContractWords.Long(h, ends));
        if (_row.NoticeValue is { } n) Fact(ref h, "contract.notice", n.ToString(CultureInfo.InvariantCulture) + " " + h.Plain((n == 1 ? "contracts.unit_one." : "contract.unit.") + (_row.NoticeUnit ?? "months")));
        if (_row.AutoRenews) Fact(ref h, "contracts.fact.renews", _row.RenewMonths is { } months ? Period(h, "monthly", months) : Period(h));
        Fact(ref h, "contracts.fact.cancel", h.Plain("contract.state." + _row.CancelState));
        if (_row.CancelSentOn is { } sent) Fact(ref h, "contract.sent_on", ContractWords.Long(h, sent));
        if (_row.CancelConfirmedOn is { } confirmed) Fact(ref h, "contract.confirmed_on", ContractWords.Long(h, confirmed));
        // the account with its last digits, as the draft says it; a choice that shares its name carries them already
        if (choices.Accounts.FirstOrDefault(x => x.Id == _row.AccountId) is { } account)
        {
            var name = detail.AccountLast4 is { } digits && !account.Name.EndsWith(digits, StringComparison.Ordinal) ? account.Name + " …" + digits : account.Name;
            h.Open(Tag.Dt); h.T("contract.account"); h.Close(Tag.Dt);
            h.Open(Tag.Dd); AccountMark.Of(account with { Name = name }, Pictures).Write(ref h); h.Close(Tag.Dd);
        }
        Fact(ref h, "contract.customer", _row.CustomerNumber);
        Fact(ref h, "contract.contact", _row.Contact);
        Fact(ref h, "contracts.fact.text", _row.MatchText);
        Fact(ref h, "contracts.fact.fixed", h.Plain(_row.CountsAsFixedCost ? "contract.yes" : "contract.no_word"));
        Fact(ref h, "contract.note", _row.Note);
        h.Close(Tag.Dl);
        if (loan is not null)
        {
            var cur = loan.Currency;
            var text = loan.Debt is { } debt
                ? loan.PayoffOn is { } off ? new Say("contract.loan_line_end", ("amount", PlanText.Money(h, PlanText.Num(debt.Amount), cur)), ("day", PlanText.Day(off))) : new Say("contract.loan_line", ("amount", PlanText.Money(h, PlanText.Num(debt.Amount), cur)))
                : new Say("contract.loan_line_none");
            h.Open(Tag.P); new Link("/wealth/loans/" + loan.Id.ToString("D"), text).Write(ref h); h.Close(Tag.P);
        }
        h.Close(Tag.Section);
        h.Close(Tag.Div);
    }

    private static void Fact(ref Html h, string key, string? value)
    {
        if (string.IsNullOrEmpty(value)) return;
        h.Open(Tag.Dt); h.T(key); h.Close(Tag.Dt);
        h.Open(Tag.Dd); h.Text(value); h.Close(Tag.Dd);
    }

    /// <summary>What "Gehört zu" and "Geändert ab" did (the newest one that is not undone has "Rückgängig"), then the other confirmed changes of price.</summary>
    private void Changes(ref Html h)
    {
        if (detail.History.Count == 0 && detail.Changes.Count == 0) return;
        new FoldCard("contract.history", new Piece((ref Html cw) =>
        {
            if (detail.Changes.Count > 0)
                new RowList(detail.Changes.Select(c => new ListRow(null,
                    new Piece((ref Html w) =>
                    {
                        w.Text(PlanText.Day(c.Day)); w.Text(" · ");
                        if (c.Kind == "attach") { if (c.AliasKey is { Length: > 0 } key) w.T("contract.change_attach", ("key", CounterpartyName.Display(key)), ("n", c.Payments.ToString(CultureInfo.InvariantCulture))); else w.T("contract.change_attach_same", "n", c.Payments.ToString(CultureInfo.InvariantCulture)); }
                        else if (c.Kind == "merge") { if (c.Merged.Length > 0) w.T("contract.change_merge", "names", c.Merged); else w.T("contract.change_merge_found", "n", c.Payments.ToString(CultureInfo.InvariantCulture)); }
                        else w.T("contract.change_change", "day", PlanText.Day(c.Day));
                    }),
                    c.Undone ? new T("contract.undone") : null,
                    new Piece((ref Html w) =>
                    {
                        if (c.Kind != "merge" || c.OldAmount != c.NewAmount) { w.Text(PlanText.Money(w, PlanText.Num(c.OldAmount), c.Currency)); w.Text(" → "); w.Text(PlanText.Money(w, PlanText.Num(c.NewAmount), c.Currency)); }
                        if (write && c.CanUndo) PostButton.Write(ref w, Here, "contract.undo", ButtonKind.Quiet, null, false, [("do", "undo"), ("change", c.Id.ToString("D"))]);
                    })))) { Variant = ListVariant.Tray }.Write(ref cw);
            if (detail.History.Count > 0)
                new RowList(detail.History.Select(p => new ListRow(null, new Piece((ref Html w) => w.Text(PlanText.Day(p.DetectedOn))), null,
                    new Piece((ref Html w) => w.T("contract.price_change", ("from", PlanText.Money(w, PlanText.Num(p.OldAmount), p.Currency)), ("to", PlanText.Money(w, PlanText.Num(p.NewAmount), p.Currency)), ("change", PlanText.PriceChange(w, p.Percent))))))) { Variant = ListVariant.Tray }.Write(ref cw);
        })) { Open = false }.Write(ref h);
    }
}
