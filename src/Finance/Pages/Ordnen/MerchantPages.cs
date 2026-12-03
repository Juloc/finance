using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Categories;
using Finance.Merchants;
using Finance.Services;

namespace Finance.Pages;

internal static class MerchantLook
{
    public static string? Picture(MerchantRow m) => m.PictureVersion is { } v ? $"/api/merchants/{m.Id}/picture?v={v}" : null;

    public static OrderRow Row(MerchantRow m) => new("/merchants/" + m.Id, m.Name, m.CategoryName, m.Icon is not null && IconSprite.Has(m.Icon) ? m.Icon : null, m.Color ?? (m.Icon is null ? null : 0), Picture(m),
        new Say("merchants.bookings." + (m.Bookings == 1 ? "one" : "other"), ("n", m.Bookings.ToString(CultureInfo.InvariantCulture))), null, false, "merchants.spellings", m.Spellings);
}

/// <summary>Händler (PAGES.md): a page of merchants by name with a search; the counterparties that are no merchant yet wait in a part of their own (they scan the bookings). One trip for the list.</summary>
[Page("/merchants", FinanzenHost.Perm.Read)]
public sealed class MerchantsPage(ReadMerchants read) : Page
{
    private MerchantsView _view = new([], null);
    private string _q = "";
    private bool _write, _later;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _q = (c.Query("q") ?? "").Trim();
        _later = c.Query("after") is { Length: > 0 };
        var r = await c.Run(read, new MerchantsQuery(_q.Length > 0 ? _q : null, c.Query("after")));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("merchants.title").Back("/settings").Layout("narrow stack");
        page.Add(new Search("/merchants", "merchants.search", _q));
        if (_write && !_later && _q.Length == 0) page.Add(new Deferred("/merchants/common", 80, 80));
        if (_view.Rows.Count == 0)
            page.Add(new EmptyState(Ic.List, "merchants.empty.title", "merchants.empty.text", _write ? "/merchants/new" : null, "merchant.new"));
        else
            page.Add(new Card(null, new OrderRows([.. _view.Rows.Select(MerchantLook.Row)])));
        if (_view.Next is { } next) page.Add(new Pager("/merchants?" + (_q.Length > 0 ? "q=" + Uri.EscapeDataString(_q) + "&" : "") + "after=" + Uri.EscapeDataString(next)));
        if (_write) page.Add(new ActionBar(null, null, new LinkButton("/merchants/new", "merchant.new", ButtonKind.Primary) { IconName = Ic.Plus }));
    }
}

/// <summary>A search that is a plain GET of the page itself (no script): a field and a button.</summary>
internal sealed class Search(string action, string labelKey, string value) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Form); h.Set(Attr.Method, "get"); h.Set(Attr.Action, action); h.Class("search-row"u8);
        h.Open(Tag.Input); h.Set(Attr.Type, "search"); h.Set(Attr.NameOf, "q"); h.Set(Attr.Value, value); h.AttrT(Attr.AriaLabel, labelKey); h.AttrT(Attr.Placeholder, labelKey);
        h.Open(Tag.Button); h.Set(Attr.Type, "submit"); h.Class("btn"u8); h.Class("btn-quiet"u8); h.AttrT(Attr.AriaLabel, "common.search"); Icon.Write(ref h, Ic.Search); h.Close(Tag.Button);
        h.Close(Tag.Form);
    }
}

/// <summary>"Häufige Empfänger ohne Händler": a row for each counterparty that occurs twice or more, and "Anlegen" opens the form with its text as the first spelling.</summary>
[Part("/merchants/common", FinanzenHost.Perm.Write)]
public sealed class MerchantsCommonPart(ReadCommonCounterparties read) : Part
{
    private List<Proposal> _common = [];

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, default);
        if (r.Ok) _common = r.Value;
    }

    public override IComponent Define() => _common.Count == 0 ? new El(Tag.Div) : new OrderCard(_common.Count, true,
        new OrderRows([.. _common.Select(p => new OrderRow("/merchants/new?spelling=" + Uri.EscapeDataString(p.Example), p.Example, null, null, null, null, new Say("merchants.bookings.other", ("n", p.Count.ToString(CultureInfo.InvariantCulture)))))])) { TitleKey = "merchants.common" };
}

internal static class MerchantForm
{
    public static DialogCard Dialog(string titleKey, string action, FormState state, MerchantRow? m, string firstSpelling, IReadOnlyList<ChoiceCategory> categories, string back, string? deleteHref, params IComponent[] more)
    {
        const string id = "dialog-form";
        var choices = new List<Choice> { new("", "category.none") };
        choices.AddRange(categories.Where(x => !x.Archived).Select(x => new Choice(x.Id.ToString(), "", Text: (x.ParentId is { } p && categories.FirstOrDefault(y => y.Id == p) is { } parent ? parent.Name + " › " : "") + x.Name)));
        List<IComponent> fields =
        [
            new FormControl("name", "merchant.name", state, maxLength: 100, start: m?.Name ?? "").Required().Autofocus(),
            new FormSelect("categoryId", "merchant.category", state, [.. choices], m?.CategoryId?.ToString() ?? "") { Search = true },
            new Hint("merchant.category_hint"),
            new MarkChoice(state.Value("color", m?.Color?.ToString(CultureInfo.InvariantCulture) ?? ""), state.Value("icon", m?.Icon ?? "")),
        ];
        if (m is null) fields.Add(new FormControl("spelling", "merchant.first_spelling", state, maxLength: 200, start: firstSpelling));
        return new DialogCard(titleKey, back, [new Form(action, [.. fields]) { Id = id }, .. more],
            deleteHref is null ? [] : [new LinkButton(deleteHref, "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash }],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet), new Button("common.save", ButtonKind.Primary) { FormId = id }], 'l');
    }

    public static MerchantInput Read(FormData f, bool create) => new(f.Get("name"), int.TryParse(f.Get("color"), out var c) ? c : null, f.Get("icon"), Guid.TryParse(f.Get("categoryId"), out var k) ? k : null,
        create && f.Get("spelling").Trim() is { Length: > 0 } s ? [s] : []);
}

[Page("/merchants/new", FinanzenHost.Perm.Write)]
public sealed class MerchantNewPage(ReadBookingChoices choices, CreateMerchant create) : Page
{
    private BookingChoices _choices = new([], [], [], []);
    private string _spelling = "";

    public override async ValueTask Load(PageContext c)
    {
        _spelling = c.Query("spelling") ?? "";
        var all = await c.Run(choices, new ChoiceQuery());
        if (all.Ok) _choices = all.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var made = await c.Run(create, MerchantForm.Read(form, true));
        return made.Ok ? PageResult.Redirect("/merchants/" + made.Value.Merchant.Id, "merchant.added") : PageResult.From(made.Error!);
    }

    public override void Define(PageBody page) => page.Title("merchant.new").AddDialog(MerchantForm.Dialog("merchant.new", "/merchants/new", Form, null, _spelling, _choices.Categories, "/merchants", null));
}

/// <summary>One merchant: its name, category (a rule you can see on Regeln), colour and symbol, its spellings with what might belong to it, its picture, and the way to merge or delete it.</summary>
[Page("/merchants/{id:guid}", FinanzenHost.Perm.Read)]
public sealed class MerchantPage(ReadMerchant read, ReadBookingChoices choices, UpdateMerchant update, AddMerchantSpelling add, RemoveMerchantSpelling remove, AnswerMerchantProposal answer, RemoveMerchantPicture removePicture) : Page
{
    private MerchantDetail _detail = null!;
    private BookingChoices _choices = new([], [], [], []);
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _detail = r.Value;
        var all = await c.Run(choices, new ChoiceQuery());
        if (all.Ok) _choices = all.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var here = "/merchants/" + id;
        switch (form.Get("do"))
        {
            case "add_spelling":
            {
                var done = await c.Run(add, new SpellingInput(id, form.Get("text")));
                return done.Ok ? PageResult.Redirect(here, "merchant.saved") : done.Error!.Code == "merchant.spelling_taken" ? PageResult.Redirect(here, "err.merchant.spelling_taken") : PageResult.Fail(done.Error);
            }
            case "remove_spelling":
            {
                var done = await c.Run(remove, new SpellingInput(id, form.Get("spelling")));
                return done.Ok ? PageResult.Redirect(here, "merchant.saved") : done.Error!.Code == "merchant.last_spelling" ? PageResult.Redirect(here, "err.merchant.last_spelling") : PageResult.Fail(done.Error);
            }
            case "proposal":
            {
                var done = await c.Run(answer, new ProposalAnswer(id, form.Get("spelling"), form.Get("accept") == "1"));
                return done.Ok ? PageResult.Redirect(here, "merchant.saved") : PageResult.Fail(done.Error!);
            }
            case "remove_picture":
            {
                var done = await c.Run(removePicture, new ById(id));
                return done.Ok ? PageResult.Redirect(here, "merchant.picture_removed") : PageResult.Fail(done.Error!);
            }
            default:
            {
                var done = await c.Run(update, new MerchantUpdate(id, MerchantForm.Read(form, false)));
                return done.Ok ? PageResult.Redirect("/merchants", "merchant.saved") : PageResult.From(done.Error!);
            }
        }
    }

    public override void Define(PageBody page)
    {
        var m = _detail.Merchant;
        var here = "/merchants/" + m.Id;
        List<IComponent> more =
        [
            new Card("merchant.spellings", new SpellingList(m.Id, _detail.Spellings, _write)),
        ];
        if (_write)
        {
            more.Add(new Form(here, new HiddenField("do", "add_spelling"), new FormControl("text", "merchant.add_spelling", Form, maxLength: 200, start: "")) { Id = "spelling-form" });
            more.Add(new Button("merchant.add", ButtonKind.Quiet) { FormId = "spelling-form" });
            more.Add(new Deferred($"/merchants/{m.Id}/proposals", 120, 120));
            List<IComponent> picture = [new LinkButton($"/merchants/{m.Id}/picture", "merchant.photo", ButtonKind.Quiet) { IconName = Sym.Upload }, new LinkButton($"/merchants/{m.Id}/logo", "merchant.fetch_logo", ButtonKind.Quiet) { IconName = Ic.Globe }];
            if (m.PictureVersion is not null) picture.Add(new PostButton(here, "merchant.remove_picture") { Fields = [("do", "remove_picture")], Mini = false });
            more.Add(new Card("merchant.change_picture", [.. picture]));
            more.Add(new LinkButton($"/merchants/{m.Id}/merge", "merchant.merge", ButtonKind.Quiet) { IconName = Sym.Arrows });
        }
        if (!_write) { page.Title("merchants.title").TitleOf(m.Name).Back("/merchants").Add(new Card(null, new OrderRows([MerchantLook.Row(m) with { Href = null }]))); return; }
        page.Title("merchant.title").AddDialog(MerchantForm.Dialog("merchant.title", here, Form, m, "", _choices.Categories, "/merchants", $"/merchants/{m.Id}/delete", [.. more]));
    }

    private sealed class SpellingList(Guid id, IReadOnlyList<string> spellings, bool write) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Ul); h.Class("link-list"u8);
            foreach (var s in spellings)
            {
                h.Open(Tag.Li); h.Class("link-row"u8);
                h.Open(Tag.Span); h.Class("link-label"u8); h.Text(s); h.Close(Tag.Span);
                if (write && spellings.Count > 1) PostButton.Write(ref h, "/merchants/" + id, "common.delete", ButtonKind.Quiet, null, false, [("do", "remove_spelling"), ("spelling", s)]);
                h.Close(Tag.Li);
            }
            h.Close(Tag.Ul);
        }
    }
}

/// <summary>"Gehört vielleicht dazu": the counterparties without a merchant that look like one of its spellings, each with "Dazunehmen" and "Nein".</summary>
[Part("/merchants/{id:guid}/proposals", FinanzenHost.Perm.Write)]
public sealed class MerchantProposalsPart(ReadMerchantProposals read) : Part
{
    private Guid _id;
    private IReadOnlyList<Proposal> _proposals = [];

    public override async ValueTask Load(PageContext c)
    {
        _id = c.RouteGuid("id") ?? Guid.Empty;
        var r = await c.Run(read, new ById(_id));
        if (r.Ok) _proposals = r.Value;
    }

    public override IComponent Define() => _proposals.Count == 0 ? new El(Tag.Div) : new Card("merchant.maybe", new Proposals(_id, _proposals));

    private sealed class Proposals(Guid id, IReadOnlyList<Proposal> list) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Ul); h.Class("link-list"u8);
            foreach (var p in list)
            {
                h.Open(Tag.Li); h.Class("link-row"u8);
                h.Open(Tag.Span); h.Class("link-label"u8); h.Text(p.Example); h.Close(Tag.Span);
                PostButton.Write(ref h, "/merchants/" + id, "merchant.take", ButtonKind.Tonal, null, false, [("do", "proposal"), ("spelling", p.Spelling), ("accept", "1")]);
                PostButton.Write(ref h, "/merchants/" + id, "merchant.no", ButtonKind.Quiet, null, false, [("do", "proposal"), ("spelling", p.Spelling), ("accept", "0")]);
                h.Close(Tag.Li);
            }
            h.Close(Tag.Ul);
        }
    }
}

/// <summary>The person's own picture (a png, jpeg, gif or webp up to 256 KB): the file field of the base, read from the form's files and checked by its bytes, never by its name or the type the browser says.</summary>
[Page("/merchants/{id:guid}/picture", FinanzenHost.Perm.Write, MaxBody = PictureCheck.MaxBytes + 8 * 1024)]
public sealed class MerchantPicturePage(ReadMerchant read, SetMerchantPicture set) : Page
{
    private MerchantRow _merchant = null!;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _merchant = r.Value.Merchant;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        if (c.Request.Form.Files.GetFile("picture") is not { Length: > 0 } file) return PageResult.Redirect($"/merchants/{id}/picture", "merchant.no_file");
        if (file.Length > PictureCheck.MaxBytes) return PageResult.Redirect($"/merchants/{id}/picture", "err.picture.too_large");
        await using var stream = file.OpenReadStream();
        using var kept = new MemoryStream();
        await stream.CopyToAsync(kept, c.Ct);
        var done = await c.Run(set, new PictureUpload(id, kept.ToArray()));
        return done.Ok ? PageResult.Redirect("/merchants/" + id, "merchant.picture_saved") : done.Error!.Code.StartsWith("picture.", StringComparison.Ordinal) ? PageResult.Redirect($"/merchants/{id}/picture", "err." + done.Error.Code) : PageResult.Fail(done.Error);
    }

    public override void Define(PageBody page) =>
        page.Title("merchant.photo").AddDialog(new DialogCard("merchant.photo", "/merchants/" + _merchant.Id,
            [new FileDrop($"/merchants/{_merchant.Id}/picture", "picture") { Accept = "image/png,image/jpeg,image/gif,image/webp", HintKey = "merchant.picture_hint" }], [],
            [new LinkButton("/merchants/" + _merchant.Id, "common.cancel", ButtonKind.Quiet)]));
}

/// <summary>"Logo holen": the person types the merchant's website; the app asks it once for known icon addresses (only a public address, no redirect off the site) and keeps the first picture that passes the checks.</summary>
[Page("/merchants/{id:guid}/logo", FinanzenHost.Perm.Write)]
public sealed class MerchantLogoPage(ReadMerchant read, FetchMerchantPicture fetch) : Page
{
    private MerchantRow _merchant = null!;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _merchant = r.Value.Merchant;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var done = await c.Run(fetch, new PictureFetch(id, form.Get("domain")));
        if (done.Ok) return PageResult.Redirect("/merchants/" + id, "merchant.logo_saved");
        return done.Error!.Fields is { Count: > 0 } ? PageResult.From(done.Error) : PageResult.Again(done.Error);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var back = "/merchants/" + _merchant.Id;
        List<IComponent> body = [new T("merchant.fetch_hint")];
        if (_merchant.PictureVersion is not null) body.Add(new T("merchant.fetch_replaces"));
        body.Add(new Form(back + "/logo", new FormControl("domain", "merchant.website", Form, maxLength: 200, start: "").Required().Autofocus().Raw("characters")) { Id = id });
        page.Title("merchant.fetch_logo").AddDialog(new DialogCard("merchant.fetch_logo", back, [.. body], [], [new LinkButton(back, "common.cancel", ButtonKind.Quiet), new Button("merchant.fetch_go", ButtonKind.Primary) { FormId = id }]));
    }
}

[Page("/merchants/{id:guid}/merge", FinanzenHost.Perm.Write)]
public sealed class MerchantMergePage(ReadMerchant read, ReadMerchants list, MergeMerchant merge) : Page
{
    private MerchantRow _merchant = null!;
    private IReadOnlyList<MerchantRow> _others = [];

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _merchant = r.Value.Merchant;
        var all = await c.Run(list, new MerchantsQuery(null, null, 200));
        if (all.Ok) _others = [.. all.Value.Rows.Where(x => x.Id != _merchant.Id)];
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var done = await c.Run(merge, new MerchantMerge(id, Guid.TryParse(form.Get("target"), out var t) ? t : null));
        return done.Ok ? PageResult.Redirect("/merchants/" + t, "merchant.merged") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var back = "/merchants/" + _merchant.Id;
        IComponent body = _others.Count == 0
            ? new Notice("", new T("merchant.no_other"))
            : new Form(back + "/merge", new Say("merchant.merge_into", ("name", _merchant.Name)), new FormSelect("target", "merchant.merge_title", Form, [.. _others.Select(x => new Choice(x.Id.ToString(), "", Text: x.Name))], "") { Search = true }) { Id = id };
        page.Title("merchant.merge_title").AddDialog(new DialogCard("merchant.merge_title", back, [body], [], [new LinkButton(back, "common.cancel", ButtonKind.Quiet), .. _others.Count > 0 ? [new Button("merchant.merge", ButtonKind.Primary) { FormId = id }] : Array.Empty<IComponent>()]));
    }
}

[Page("/merchants/{id:guid}/delete", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class MerchantDeletePage(ReadMerchant read, DeleteMerchant delete) : Page
{
    private MerchantRow _merchant = null!;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _merchant = r.Value.Merchant;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var done = await c.Run(delete, new ById(id));
        if (done.Ok) return PageResult.Redirect("/merchants", "merchant.deleted");
        return done.Error!.Code == "merchant.in_use" ? PageResult.Redirect("/merchants/" + id, "err.merchant.in_use") : PageResult.Fail(done.Error);
    }

    public override void Define(PageBody page) =>
        page.Title("merchant.delete_title").AddDialog(new Confirm("merchant.delete_title", "merchant.delete_text", "name", _merchant.Name, "common.delete", $"/merchants/{_merchant.Id}/delete", "/merchants/" + _merchant.Id));
}
