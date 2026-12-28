using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Pages;
using Base.Web.Settings;
using Finance.Notices;
using Finance.Services;

namespace Finance.Pages;

/// <summary>Einstellungen › Warnungen (PAGES.md): what the bell and the phone tell, one tick for each kind, with the amount and the days they go by. The phone itself is switched on in the settings of the base, where the link leads.</summary>
[Page("/settings/notices", FinanzenHost.Perm.Read, MaxBody = 4096)]
public sealed class NoticeSettingsPage(ReadNoticeSettings read, SaveSettings save) : Page
{
    private const string Address = "/settings/notices", KindField = "kind", LargeField = "large", CancelField = "cancel", OwedField = "owed";
    private NoticeSettings _s = new(NoticeChoice.Usual, "EUR");

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _s = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        await Load(c);
        if (c.Error is not null) return PageResult.Fail(c.Error);
        var large = FormAmount.Read(form.Get(LargeField), _s.Currency, out var wrong);
        if (wrong || large is not > 0) return PageResult.From(FormAmount.Refused(LargeField));
        if (Days(form, CancelField, NoticeChoice.MostCancelDays) is not { } cancel) return PageResult.From(FormAmount.Refused(CancelField));
        if (Days(form, OwedField, NoticeChoice.MostOwedDays) is not { } owed) return PageResult.From(FormAmount.Refused(OwedField));
        var on = form.GetAll(KindField);
        var choice = new NoticeChoice([.. NoticeChoice.Kinds.Where(k => !on.Contains(k))], large.Value, cancel, owed);
        var saved = await c.Run(save, new SaveSettingsInput([new SettingChange(NoticeChoice.Key, choice.Write())]));
        return saved.Ok ? PageResult.Redirect(Address, "notices.saved") : PageResult.From(saved.Error!);
    }

    private static int? Days(FormData form, string field, int most) => int.TryParse(form.Get(field), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= 1 && n <= most ? n : null;

    public override void Define(PageBody page)
    {
        var choice = _s.Choice;
        page.Title("notices.title").Sub("notices.sub").Back("/settings").Layout("narrow stack");
        page.Add(new Card(null, new Form(Address,
            new DialogCols([new Piece((ref Html h) => new CheckList(KindField, "notices.kinds", Form, Rows(h, choice)).Write(ref h))],
            [new FormControl(LargeField, "notices.large", Form, ControlKind.Text, 30, FormAmount.Show(choice.Large, _s.Currency)).Amount(MoneyText.Sign(_s.Currency)).Hint("notices.large_hint"),
            new FormControl(CancelField, "notices.cancel", Form, ControlKind.Number, 2, choice.CancelDays.ToString(CultureInfo.InvariantCulture)).Hint("notices.cancel_hint"),
            new FormControl(OwedField, "notices.owed", Form, ControlKind.Number, 2, choice.OwedDays.ToString(CultureInfo.InvariantCulture)).Hint("notices.owed_hint")]),
            new El(Tag.Div, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check }).Class("cluster").Class("end")) { Id = "notices" }));
        page.Add(new Card("notices.phone", new El(Tag.Div, new Muted("notices.phone_text"),
            new El(Tag.Div, new LinkButton("/account", "notices.phone_open", ButtonKind.Tonal) { IconName = Ic.Phone }).Class("cluster")).Class("stack")));
    }

    private static CheckRow[] Rows(in Html h, NoticeChoice choice)
    {
        var rows = new CheckRow[NoticeChoice.Kinds.Length];
        for (var i = 0; i < rows.Length; i++)
        {
            var k = NoticeChoice.Kinds[i];
            rows[i] = new(k, "notices.k." + k, choice.Wants(k), Sub: h.Plain("notices.k." + k + "_sub"), Icon: Look(k).Icon) { Cat = Look(k).Cat };
        }
        return rows;
    }

    private static (string Icon, int Cat) Look(string kind) => kind switch
    {
        NoticeChoice.Short => ("bank", 8), NoticeChoice.Debit => ("arrow-up", 5), NoticeChoice.Budget => ("gauge", 1), NoticeChoice.Owed => ("card", 4), NoticeChoice.Contract => ("clock", 7), NoticeChoice.Price => ("tag", 3), _ => ("link", 6),
    };
}
