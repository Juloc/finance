using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Pages;
using Base.Web.Settings;
using Finance.Notices;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Einstellungen › Warnungen (PAGES.md): what the bell and the phone tell, a tick for each kind, and when: before a cancellation, once the salary is there, shortly before. Three looks (<see cref="Looks.Notices"/>): A one list, B a card for
/// each sort, C what will be told on which day beside the settings. The phone itself is switched on in the settings of the base, where the link leads.
/// </summary>
[Page(Address, FinanzenHost.Perm.Read, MaxBody = 4096)]
public sealed class NoticeSettingsPage(ReadNoticeSettings read, ReadNoticePlan plan, SaveSettings save, ReadLooks looks) : Page
{
    public const string Address = "/settings/notices";
    internal const string KindField = "kind", LargeField = "large", RemindField = "remind", EarlyField = "early", NearField = "owed", FormId = "notices";
    private NoticeSettings _s = new(NoticeChoice.Usual, "EUR");
    private List<NoticeComing> _coming = [];
    private char _look = Looks.First;
    private bool _admin;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _s = r.Value;
        _admin = c.Allows(FinanzenHost.Perm.Admin);
        if (_admin && await c.Run(looks, new None()) is { Ok: true } l) _look = l.Value[Looks.Notices];
        if (_look != 'c') return;
        var coming = await c.Run(plan, _s.Choice);
        if (!coming.Ok) { c.Fail(coming.Error!); return; }
        _coming = coming.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        await Load(c);
        if (c.Error is not null) return PageResult.Fail(c.Error);
        var large = FormAmount.Read(form.Get(LargeField), _s.Currency, out var wrong);
        if (wrong || large is not > 0) return PageResult.From(FormAmount.Refused(LargeField));
        if (!int.TryParse(form.Get(NearField), NumberStyles.None, CultureInfo.InvariantCulture, out var near) || near is < 1 or > NoticeChoice.MostNearDays) return PageResult.From(FormAmount.Refused(NearField));
        var (on, remind) = (form.GetAll(KindField), form.GetAll(RemindField));
        var choice = new NoticeChoice([.. NoticeChoice.Kinds.Where(k => !on.Contains(k))], large.Value,
            [.. NoticeChoice.Reminders.Where(m => remind.Contains(m.ToString(CultureInfo.InvariantCulture)))], form.Get(EarlyField) == "1", near);
        var saved = await c.Run(save, new SaveSettingsInput([new SettingChange(NoticeChoice.Key, choice.Write())]));
        return saved.Ok ? PageResult.Redirect(Address, "notices.saved") : PageResult.From(saved.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("notices.title").Back("/settings").Layout("stack");
        if (_admin) page.Add(new LookSwitch(Looks.Notices, _look, Address));
        page.Add(new NoticeParts(_s, _coming, Form, _look));
        page.Add(new ActionBar(null, null, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = FormId }, new LinkButton("/account", "notices.phone_open", ButtonKind.Quiet) { IconName = Ic.Phone }) { Pill = true });
    }
}

/// <summary>The three sorts of warnings with their times, the same in every look; <c>NoticeSettingsPage.css</c> lays them out.</summary>
internal sealed class NoticeParts(NoticeSettings now, IReadOnlyList<NoticeComing> coming, FormState state, char look) : IComponent
{
    private NoticeChoice Choice => now.Choice;

    public void Write(ref Html h)
    {
        h.Use("p/NoticeSettingsPage.css");
        h.Open(Tag.Div); h.Class("nt"u8); h.Class(look switch { 'b' => "cards"u8, 'c' => "plan"u8, _ => "list"u8 });
        if (look == 'c') { h.Open(Tag.Div); h.Class("nt-coming"u8); Coming(ref h); h.Close(Tag.Div); }
        new Form(NoticeSettingsPage.Address, new Piece(Sorts)) { Id = NoticeSettingsPage.FormId, Layout = "" }.Write(ref h);
        h.Close(Tag.Div);
    }

    private void Sorts(ref Html h)
    {
        h.Open(Tag.Div); h.Class("nt-sorts"u8);
        Sort(ref h, "money", [NoticeChoice.Short, NoticeChoice.Owed, NoticeChoice.Budget], (ref Html w) =>
        {
            new FormCheck(NoticeSettingsPage.EarlyField, "notices.early", state, Choice.Early).Write(ref w);
            w.Open(Tag.Div); w.Class("nt-days"u8);
            new FormControl(NoticeSettingsPage.NearField, "notices.near", state, ControlKind.Number, 2, Choice.NearDays.ToString(CultureInfo.InvariantCulture)).Hint("notices.near_hint").Write(ref w);
            w.Close(Tag.Div);
        });
        Sort(ref h, "contracts", [NoticeChoice.Contract, NoticeChoice.Price], (ref Html w) =>
        {
            var chips = new List<CheckChip>(NoticeChoice.Reminders.Length);
            foreach (var m in NoticeChoice.Reminders) chips.Add(new(m.ToString(CultureInfo.InvariantCulture), w.Plain("notices.before." + m.ToString(CultureInfo.InvariantCulture))));
            new CheckChips(NoticeSettingsPage.RemindField, "notices.remind", chips, [.. Choice.Reminded.Select(m => m.ToString(CultureInfo.InvariantCulture))]) { State = state }.Write(ref w);
        });
        Sort(ref h, "bookings", [NoticeChoice.Debit, NoticeChoice.Bank], (ref Html w) =>
            new FormControl(NoticeSettingsPage.LargeField, "notices.large", state, ControlKind.Text, 30, FormAmount.Show(Choice.Large, now.Currency)).Amount(MoneyText.Sign(now.Currency)).Hint("notices.large_hint").Write(ref w));
        h.Close(Tag.Div);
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

    /// <summary>Look C: the notices whose day is known.</summary>
    private void Coming(ref Html h)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var days = new List<AgendaDay>();
        foreach (var g in coming.GroupBy(n => n.Day))
        {
            var entries = new List<AgendaEntry>();
            foreach (var n in g) entries.Add(new(Title(h, n), About(h, n, today), Look(n.Kind).Cat, n.Link));
            days.Add(new(g.Key, entries));
        }
        if (days.Count == 0) { new EmptyState(Ic.Bell, "notices.none", "notices.none_text").Write(ref h); return; }
        new Agenda("notices.coming", today, days) { Narrow = true }.Write(ref h);
    }

    private static string Title(in Html h, NoticeComing n) => n.Name.Length > 0 ? n.Name : h.Plain("notices.coming_salary");

    private static string About(in Html h, NoticeComing n, DateOnly today) => n.About is not { } day ? h.Plain("notices.coming_salary_text")
        : h.Plain(n.Kind == NoticeChoice.Contract ? "notices.coming_cancel" : "notices.coming_debit").Replace("{day}", ContractWords.Short(h, day, today), StringComparison.Ordinal);

    private static (string Icon, int Cat) Look(string kind) => kind switch
    {
        NoticeChoice.Short => ("bank", 8), NoticeChoice.Debit => ("arrow-up", 5), NoticeChoice.Budget => ("gauge", 1), NoticeChoice.Owed => ("card", 4), NoticeChoice.Contract => ("clock", 7), NoticeChoice.Price => ("tag", 3), _ => ("link", 6),
    };
}
