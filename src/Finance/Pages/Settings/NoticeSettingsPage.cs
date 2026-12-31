using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Pages;
using Base.Web.Settings;
using Finance.Notices;
using Finance.Rates;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Einstellungen › Warnungen (PAGES.md): what the bell and the phone tell, a tick for each kind, and when: before a cancellation, once the salary is there, shortly before. Beside it what is to come in the next three months and when
/// it is told; a change saves at once and the server writes both anew. The phone itself is switched on in the settings of the base, where the link leads.
/// </summary>
[Page(Address, FinanzenHost.Perm.Read, MaxBody = 4096)]
[Budget(Trips = 5)]    // the choice in one, the cards with the contracts in one, then the two trips of the forecast's plan
public sealed class NoticeSettingsPage(ReadNoticeSettings read, ReadNoticePlan plan, SaveSettings save, Base.Accounts.PasskeySite site, Base.Web.BaseAppOptions options, Microsoft.AspNetCore.Hosting.IWebHostEnvironment env) : Page
{
    public const string Address = "/settings/notices";
    internal const string KindField = "kind", LargeField = "large", RemindField = "remind", EarlyField = "early", NearField = "owed", FormId = "notices";
    private NoticeSettings _s = new(NoticeChoice.Usual, "EUR", []);
    private NoticeOutlook _outlook = new(default, [], RateBook.Empty);

    /// <summary>The field of the amount for another currency than the one the figures are in.</summary>
    internal static string LargeIn(string currency) => LargeField + "-" + currency;
    internal static string Remind(int months) => RemindField + months.ToString(CultureInfo.InvariantCulture);

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _s = r.Value;
        var outlook = await c.Run(plan, _s.Choice);
        if (!outlook.Ok) { c.Fail(outlook.Error!); return; }
        _outlook = outlook.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        await Load(c);
        if (c.Error is not null) return PageResult.Fail(c.Error);
        var large = FormAmount.Read(form.Get(LargeField), _s.Currency, out var wrong);
        if (wrong || large is not > 0) return PageResult.From(FormAmount.Refused(LargeField));
        // what is said for a currency the person has no account in any more stays
        var others = new Dictionary<string, decimal>(_s.Choice.Larges ?? new Dictionary<string, decimal>(), StringComparer.Ordinal);
        foreach (var currency in _s.Others)
        {
            // left empty, such a debit counts by its worth in the report currency
            if (FormAmount.Read(form.Get(LargeIn(currency)), currency, out wrong) is { } own)
            {
                if (own <= 0 || !Money.Of(own, currency).Ok) return PageResult.From(FormAmount.Refused(LargeIn(currency)));
                others[currency] = own;
            }
            else if (wrong) return PageResult.From(FormAmount.Refused(LargeIn(currency)));
            else others.Remove(currency);
        }
        if (!int.TryParse(form.Get(NearField), NumberStyles.None, CultureInfo.InvariantCulture, out var near) || near is < 1 or > NoticeChoice.MostNearDays) return PageResult.From(FormAmount.Refused(NearField));
        var on = form.GetAll(KindField);
        var choice = new NoticeChoice([.. NoticeChoice.Kinds.Where(k => !on.Contains(k))], large.Value, [.. NoticeChoice.Reminders.Where(m => form.Get(Remind(m)) == "1")], form.Get(EarlyField) == "1", near, others);
        var saved = await c.Run(save, new SaveSettingsInput([new SettingChange(NoticeChoice.Key, choice.Write())]));
        return saved.Ok ? PageResult.Redirect(Address, "notices.saved") : PageResult.From(saved.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("notices.title").Back("/settings").Layout("stack");
        page.Add(new DeviceCard(DevicePush.Possible(site, options, env)));
        page.Add(new NoticeParts(_s, _outlook, Form));
        page.Add(new ActionBar(null, null, new LinkButton(Base.Ui.Bell.Address, "notices.inbox", ButtonKind.Primary) { IconName = Ic.Bell }, new LinkButton("/account", "notices.phone_open", ButtonKind.Quiet) { IconName = Ic.Phone }) { Pill = true });
    }
}

/// <summary>The three sorts of warnings with their times, and beside them the calendar.</summary>
internal sealed class NoticeParts(NoticeSettings now, NoticeOutlook outlook, FormState posted) : IComponent
{
    // the fields never leave the page while one types in the next one: what a save changes is the calendar and what was wrong, in parts of their own
    private readonly FormState state = FormState.New();
    private NoticeChoice Choice => now.Choice;

    public void Write(ref Html h)
    {
        h.Use("p/NoticeSettingsPage.css"); h.Use("p/WideOpen.css");
        h.Open(Tag.Div); h.Class("nt"u8);
        new Form(NoticeSettingsPage.Address, new Piece(Sorts)) { Id = NoticeSettingsPage.FormId, Layout = "", Autosave = true, SwapParts = ["wrong-near", "wrong-large", "coming"] }.Write(ref h);
        h.Open(Tag.Section); h.Class("nt-coming"u8); h.Set(Swap.PartAttr, "coming");
        h.Open(Tag.H2); h.T("notices.coming"); h.Close(Tag.H2);
        if (outlook.Coming.Count == 0) new EmptyState(Ic.Bell, "notices.none", "notices.none_text").Write(ref h);
        else Calendar(ref h);
        h.Close(Tag.Section);
        h.Close(Tag.Div);
    }

    private void Sorts(ref Html h)
    {
        h.Open(Tag.Div); h.Class("nt-sorts"u8);
        Sort(ref h, "money", [NoticeChoice.Short, NoticeChoice.Owed, NoticeChoice.Rare, NoticeChoice.Budget], (ref Html w) =>
        {
            new FormCheck(NoticeSettingsPage.EarlyField, "notices.early", state, Choice.Early).Write(ref w);
            w.Open(Tag.Div); w.Class("nt-days"u8);
            new FormControl(NoticeSettingsPage.NearField, "notices.near", state, ControlKind.Number, 2, Choice.NearDays.ToString(CultureInfo.InvariantCulture)).Range("1", NoticeChoice.MostNearDays.ToString(CultureInfo.InvariantCulture)).Hint("notices.near_hint").Write(ref w);
            w.Close(Tag.Div);
            Wrong(ref w, "wrong-near", [NoticeSettingsPage.NearField]);
        });
        Sort(ref h, "contracts", [NoticeChoice.Contract, NoticeChoice.Price], (ref Html w) =>
        {
            w.Open(Tag.Div); w.Class("nt-before"u8); w.Set(Attr.Role, "group"); w.AttrT(Attr.AriaLabel, "notices.remind");
            w.Open(Tag.P); w.T("notices.remind"); w.Close(Tag.P);
            foreach (var m in NoticeChoice.Reminders) new FormCheck(NoticeSettingsPage.Remind(m), "notices.before." + m.ToString(CultureInfo.InvariantCulture), state, Choice.Reminded.Contains(m)).Write(ref w);
            w.Close(Tag.Div);
        });
        Sort(ref h, "bookings", [NoticeChoice.Debit, NoticeChoice.Bank], (ref Html w) =>
        {
            new AmountField(NoticeSettingsPage.LargeField, "notices.large", state, now.Currency, FormAmount.Easy(Choice.Large, now.Currency)).Write(ref w);
            foreach (var other in now.Others)
                new AmountField(NoticeSettingsPage.LargeIn(other), "notices.large", state, other, Said(other) is { } own ? FormAmount.Easy(own, other) : "") { HideLabel = true }.Write(ref w);
            Wrong(ref w, "wrong-large", [NoticeSettingsPage.LargeField, .. now.Others.Select(NoticeSettingsPage.LargeIn)]);
        });
        h.Close(Tag.Div);
    }

    /// <summary>What a save refused of these fields; nothing when all of them were taken.</summary>
    private void Wrong(ref Html h, string part, string[] fields)
    {
        h.Open(Tag.Div); h.Class("nt-wrong"u8); h.Set(Swap.PartAttr, part); h.Set(Attr.Role, "alert");
        if (fields.Select(posted.Error).FirstOrDefault(e => e is not null) is { } wrong)
        {
            h.Open(Tag.P); h.Class("field-error"u8); Icon.WriteSmall(ref h, Ic.Alert); h.Open(Tag.Span); h.T("form.error." + wrong); h.Close(Tag.Span); h.Close(Tag.P);
        }
        h.Close(Tag.Div);
    }

    /// <summary>The amount for another currency: what was said, else what the one of the report currency is worth, as a figure a person would write (two digits and noughts).</summary>
    private decimal? Said(string currency)
    {
        if (Choice.Larges is { } said && said.TryGetValue(currency, out var own)) return own;
        if (outlook.Book.Convert(Choice.Large, now.Currency, currency, outlook.Today).Value is not { Amount: >= 1 } worth) return null;
        var step = 1m;
        while (worth.Amount / step >= 100) step *= 10;
        return decimal.Round(worth.Amount / step, 0, MidpointRounding.AwayFromZero) * step;
    }

    private void Sort(ref Html h, string name, string[] kinds, WriteTo when)
    {
        h.Open(Tag.Section); h.Class("nt-sort"u8);
        h.Open(Tag.H2); h.T("notices.sort." + name); h.Close(Tag.H2);
        h.Open(Tag.Div); h.Class("nt-kinds"u8);
        var rows = new CheckRow[kinds.Length];
        for (var i = 0; i < kinds.Length; i++)
            rows[i] = new(kinds[i], "notices.k." + kinds[i], Choice.Wants(kinds[i]), Sub: h.Plain("notices.k." + kinds[i] + "_sub"), Icon: Look(kinds[i]).Icon) { Cat = Look(kinds[i]).Cat };
        new CheckList(NoticeSettingsPage.KindField, "notices.kinds", state, rows).Write(ref h);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("nt-when"u8); when(ref h); h.Close(Tag.Div);
        h.Close(Tag.Section);
    }

    /// <summary>What is to come, day by day under its month, with a bell and the days it is told.</summary>
    private void Calendar(ref Html h)
    {
        h.Open(Tag.Div); h.Class("nt-days-list"u8); h.Class("wide-open"u8); h.Set(Attr.Tabindex, "0"); h.Set(Attr.Role, "region"); h.AttrT(Attr.AriaLabel, "notices.coming");
        foreach (var month in outlook.Coming.GroupBy(n => new DateOnly(n.Day.Year, n.Day.Month, 1)))
        {
            // a phone shows the nearest two months, the others fold open
            h.Open(Tag.Details); if (month.Key <= outlook.Today.AddMonths(1)) h.Flag(Attr.Open);
            h.Open(Tag.Summary); h.Text(BudgetPieces.Month(h, month.Key)); h.Text(" "); h.Text(month.Key.Year.ToString(CultureInfo.InvariantCulture)); Icon.WriteSmall(ref h, Ic.Down); h.Close(Tag.Summary);
            h.Open(Tag.Ul);
            foreach (var n in month) Line(ref h, n);
            h.Close(Tag.Ul);
            h.Close(Tag.Details);
        }
        h.Close(Tag.Div);
    }

    private void Line(ref Html h, Coming n)
    {
        h.Open(Tag.Li);
        h.Open(n.Link is null ? Tag.Div : Tag.A); h.Class("nt-line"u8); if (n.Link is not null) h.Set(Attr.Href, n.Link);
        h.Open(Tag.Span); h.Class("nt-day"u8);
        h.Open(Tag.Small); h.T("fmt.weekday." + (((int)n.Day.DayOfWeek + 6) % 7 + 1).ToString(CultureInfo.InvariantCulture)); h.Close(Tag.Small);
        h.Open(Tag.B); h.Number(n.Day.Day); h.Close(Tag.B);
        h.Close(Tag.Span);
        // the sign and the colour of the kind of warning it belongs to; what belongs to none is grey
        if (n.Notice is { } kind) new Lead(Look(kind).Icon, "cat-" + Look(kind).Cat.ToString(CultureInfo.InvariantCulture) + " cat-soft").Write(ref h);
        else new Lead(n.Why switch { ComingWhy.Contract => Ic.Repeat, ComingWhy.Salary => Ic.Coin, ComingWhy.Deadline => Ic.Clock, ComingWhy.Instalment or ComingWhy.Later => "card", _ => Ic.Calendar }, "cat-soft").Write(ref h);
        h.Open(Tag.Span); h.Class("nt-what"u8);
        h.Open(Tag.B); h.Text(n.Name); h.Close(Tag.B);
        h.Open(Tag.Small); h.Text(Why(h, n)); h.Close(Tag.Small);
        h.Close(Tag.Span);
        if (n.Amount is { } amount) { h.Open(Tag.Span); h.Class("nt-sum"u8); h.Text(MoneyText.Signed(ref h, amount, n.Currency)); h.Close(Tag.Span); }
        if (n.Told.Count > 0 || n.Large)
        {
            h.Open(Tag.Span); h.Class("nt-told"u8); if (n.Notice is { } sort) h.Class("cat-" + Look(sort).Cat.ToString(CultureInfo.InvariantCulture));
            Icon.WriteSmall(ref h, Ic.Bell);
            h.Open(Tag.Span);
            var words = new List<string>();
            foreach (var d in n.Told) if (d != n.Day) words.Add(ContractWords.Short(h, d, outlook.Today));
            if (n.Large || n.Told.Contains(n.Day)) words.Add(h.Plain("notices.same_day"));
            h.T("notices.told", ("days", string.Join(" · ", words)));
            h.Close(Tag.Span);
            h.Close(Tag.Span);
        }
        h.Close(n.Link is null ? Tag.Div : Tag.A);
        h.Close(Tag.Li);
    }

    /// <summary>Why it stands in the calendar, in words.</summary>
    private static string Why(in Html h, Coming n) => n.Why switch
    {
        ComingWhy.Contract when n.Amount > 0 => h.Plain("notices.why.income"),
        ComingWhy.Contract when n is { Cycle: { } cycle, Interval: <= 1 } => h.Plain("notices.why.contract." + cycle),
        ComingWhy.Contract when n.Cycle is { } cycle => h.Plain("notices.why.contract").Replace("{cycle}", ContractWords.Rhythm(h, cycle, n.Interval), StringComparison.Ordinal),
        ComingWhy.Contract => h.Plain("notices.why.contract.monthly"),
        _ => h.Plain("notices.why." + n.Why.ToString().ToLowerInvariant()),
    };

    private static (string Icon, int Cat) Look(string kind) => kind switch
    {
        NoticeChoice.Short => ("bank", 8), NoticeChoice.Debit => ("arrow-up", 5), NoticeChoice.Budget => ("gauge", 1), NoticeChoice.Owed => ("card", 4), NoticeChoice.Rare => (Ic.Repeat, 2), NoticeChoice.Contract => ("clock", 7), NoticeChoice.Price => ("tag", 3), _ => ("link", 6),
    };
}
