using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Analysis;
using Finance.Bookings;
using Finance.Categories;
using Finance.Merchants;
using Finance.Services;

namespace Finance.Pages;

internal static class MerchantLook
{
    public static string? Picture(MerchantRow m) => m.PictureVersion is { } v ? $"/api/merchants/{m.Id}/picture?v={v}" : null;

    public static OrderRow Row(MerchantRow m) => new("/merchants/" + m.Id, m.Name, m.CategoryName, m.Icon is not null && IconSprite.Has(m.Icon) ? m.Icon : null, m.Color ?? (m.Icon is null ? null : 0), Picture(m),
        new Say("merchants.bookings." + (m.Bookings == 1 ? "one" : "other"), ("n", m.Bookings.ToString(CultureInfo.InvariantCulture))), false, m.Spellings > 0 ? "merchants.spellings" : null, m.Spellings);
}

/// <summary>Händler (PAGES.md): a page of merchants by name with a search; the counterparties that are no merchant yet wait in a part of their own (they scan the bookings). One trip for the list.</summary>
[Page("/merchants", FinanzenHost.Perm.Read)]
public sealed class MerchantsPage(ReadMerchants read) : Page
{
    private MerchantsView _view = new([], null);
    private string _q = "";
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _q = (c.Query("q") ?? "").Trim();
        var r = await c.Run(read, new MerchantsQuery(_q.Length > 0 ? _q : null, c.Query("after")));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("merchants.title").Layout("stack");
        page.Add(new OrderCapsule("merchants"));
        page.Add(new FilterBar("merchants.title", "/merchants", []) { SearchValue = _q, SearchPlaceholderKey = "merchants.search" });
        if (_view.Rows.Count == 0 && _q.Length > 0)
            page.Add(new EmptyState(Ic.Search, "merchants.nothing.title", "list.nothing.text"));
        else if (_view.Rows.Count == 0)
            page.Add(new EmptyState(Ic.List, "merchants.empty.title", "merchants.empty.text", _write ? "/merchants/new" : null, "merchant.new"));
        else
            page.Add(new OrderRows([.. _view.Rows.Select(MerchantLook.Row)]) { Wide = true });
        if (_view.Next is { } next) page.Add(new Pager("/merchants?" + (_q.Length > 0 ? "q=" + Uri.EscapeDataString(_q) + "&" : "") + "after=" + Uri.EscapeDataString(next)));
        if (_write) page.Add(new ActionBar(null, null, new LinkButton("/merchants/new", "merchant.new", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true }));
    }
}

/// <summary>"Häufige Empfänger ohne Händler", on Aufräumen › Händler (<see cref="TidyNamesPage"/>): a row for each counterparty that occurs twice or more, and "Anlegen" opens the form with its text as the first spelling.</summary>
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
        new OrderRows([.. _common.Select(p => new OrderRow("/merchants/new?spelling=" + Uri.EscapeDataString(p.Example), p.Example, null, null, null, null, new Say("merchants.bookings.other", ("n", p.Count.ToString(CultureInfo.InvariantCulture)))))]) { Wide = true }) { TitleKey = "merchants.common" };
}

internal static class MerchantForm
{
    public static DialogCard Dialog(string titleKey, string action, FormState state, MerchantRow? m, string firstSpelling, IReadOnlyList<ChoiceCategory> categories, string back)
    {
        const string id = "dialog-form";
        List<IComponent> fields =
        [
            new FormControl("name", "merchant.name", state, maxLength: 100, start: m?.Name ?? "").Required().Autofocus(),
            Picks.Category("categoryId", "merchant.category", state, categories, m?.CategoryId, "category.none", hintKey: "merchant.category_hint"),
            new MarkChoice(state, CategoryDefaults.Marks, m?.Color?.ToString(CultureInfo.InvariantCulture) ?? "", m?.Icon ?? ""),
        ];
        if (m is null) fields.Add(new FormControl("spelling", "merchant.spelling_as", state, maxLength: 200, start: firstSpelling).Hint("merchant.spelling_as_hint"));
        return new DialogCard(titleKey, back, [new Form(action, new FormGrid([.. fields])) { Id = id }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'l');
    }

    public static MerchantInput Read(FormData f, bool create) => new(f.Get("name"), int.TryParse(f.Get("color"), out var c) ? c : null, f.Get("icon"), Guid.TryParse(f.Get("categoryId"), out var k) ? k : null,
        create && f.Get("spelling").Trim() is { Length: > 0 } s ? [s] : []);
}

[Page("/merchants/new", FinanzenHost.Perm.Write)]
[Budget(Kb = 140)]    // one category picker is about 96 kB (every category with its own keys, base PickList)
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

    public override void Define(PageBody page) => page.Title("merchant.new").AddDialog(MerchantForm.Dialog("merchant.new", "/merchants/new", Form, null, _spelling, _choices.Categories, "/merchants"));
}

/// <summary>
/// One merchant, to read: what it took this month and in a usual one, its twelve months, its latest bookings, its spellings and what might belong to it. "Bearbeiten" opens the form as a window (<see cref="MerchantEditPage"/>).
/// </summary>
[Page("/merchants/{id:guid}", FinanzenHost.Perm.Read)]
[Budget(Calls = 4, Trips = 12)]    // the months are read on their own connections (the report currency, the cells, the rates)
public sealed class MerchantPage(ReadMerchant read, ReadThingMonths months, ReadBookings bookings, RemoveMerchantSpelling remove, AnswerMerchantProposal answer, RemoveMerchantPicture removePicture, Finance.Banks.BankPictures pictures) : Page
{
    private MerchantDetail _detail = null!;
    private ThingMonths _months = null!;
    private BookingsView _bookings = null!;
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var r = await c.Run(read, new ById(id));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _detail = r.Value;
        var m = await c.Run(months, new ThingAsk(Merchant: id));
        var b = await c.Run(bookings, ThingParts.Latest(id, null));
        if (!m.Ok || !b.Ok) { c.Fail((m.Error ?? b.Error)!); return; }
        (_months, _bookings) = (m.Value, b.Value);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!c.Allows(FinanzenHost.Perm.Write)) return PageResult.Fail(Error.Forbidden());
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var here = "/merchants/" + id;
        switch (form.Get("do"))
        {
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
            default: return PageResult.Redirect(here);
        }
    }

    public override void Define(PageBody page)
    {
        var m = _detail.Merchant;
        var here = "/merchants/" + m.Id;
        var icon = m.Icon is { } own && IconSprite.Has(own) ? own : null;
        page.TitleOf(m.Name).Back("/merchants").HeadUnseen();
        var head = new ResultHead(new Avatar(m.Name) { Image = MerchantLook.Picture(m), IconName = icon, Cat = m.Color ?? (icon is null ? null : 0), Size = AvatarSize.PageHead }, m.Name,
            m.CategoryId is { } category && m.CategoryName is { } name ? new Link("/categories/" + category.ToString("D"), new Text(name)) : new T("category.none"), ThingParts.Figures(_months));
        IComponent[] spellings = [Spellings(here), .. _write ? [new Deferred($"/merchants/{m.Id}/proposals", 120, 120)] : Array.Empty<IComponent>()];
        page.Add(new ResultScreen(head, ThingParts.Course(_months, m.Color ?? 1), [ThingParts.Bookings(_bookings, new BookingsQuery(MerchantId: m.Id), pictures)], spellings));
        if (!_write) return;
        List<IComponent> actions =
        [
            new LinkButton(here + "/edit", "common.edit", ButtonKind.Primary) { IconName = Ic.Edit, Dialog = true },
            new LinkButton(here + "/spelling", "merchant.spelling", ButtonKind.Quiet) { IconName = Ic.Plus, Dialog = true },
            new LinkButton(here + "/merge", "merchant.merge", ButtonKind.Quiet) { IconName = Sym.Arrows, Dialog = true },
            new LinkButton(here + "/picture", "merchant.photo", ButtonKind.Quiet) { IconName = Sym.Upload, Dialog = true, InMenu = true },
            new LinkButton(here + "/logo", "merchant.fetch_logo", ButtonKind.Quiet) { IconName = Ic.Globe, Dialog = true, InMenu = true },
            new LinkButton(here + "/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash, Dialog = true },
        ];
        page.Add(new ActionBar(null, null, [.. actions]) { Pill = true });
    }

    /// <summary>How the banks write it; the last one cannot go.</summary>
    private ResultPart Spellings(string here)
    {
        if (_detail.Spellings.Count == 0) return new ResultPart("merchant.spellings", new Muted("merchant.no_spellings"));
        List<IComponent> body = [new ResultRows(_detail.Spellings.Select(s => new ResultRow(null, new Text(s), null, null)
        {
            Key = _write && _detail.Spellings.Count > 1 ? new PostButton(here, "common.delete") { IconName = Ic.Trash, IconOnly = true, Fields = [("do", "remove_spelling"), ("spelling", s)] } : null,
        }))];
        if (_write && _detail.Merchant.PictureVersion is not null) body.Add(new KeyRow(new PostButton(here, "merchant.remove_picture") { IconName = Ic.Trash, Fields = [("do", "remove_picture")], Mini = false }));
        return new ResultPart("merchant.spellings", [.. body]) { Bare = true };
    }
}

/// <summary>The form of one merchant as a window (<c>/merchants/{id}/edit</c>): its name, category (a rule you can see on Regeln), colour and symbol.</summary>
[Page("/merchants/{id:guid}/edit", FinanzenHost.Perm.Write)]
public sealed class MerchantEditPage(ReadMerchant read, ReadBookingChoices choices, UpdateMerchant update) : Page
{
    private MerchantRow _merchant = null!;
    private BookingChoices _choices = new([], [], [], []);

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _merchant = r.Value.Merchant;
        var all = await c.Run(choices, new ChoiceQuery());
        if (all.Ok) _choices = all.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var done = await c.Run(update, new MerchantUpdate(id, MerchantForm.Read(form, false)));
        return done.Ok ? PageResult.Redirect("/merchants/" + id, "merchant.saved") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("merchant.edit").AddDialog(MerchantForm.Dialog("merchant.edit", $"/merchants/{_merchant.Id}/edit", Form, _merchant, "", _choices.Categories, "/merchants/" + _merchant.Id));
}

/// <summary>One more spelling of a merchant, as a window.</summary>
[Page("/merchants/{id:guid}/spelling", FinanzenHost.Perm.Write)]
public sealed class MerchantSpellingPage(ReadMerchant read, AddMerchantSpelling add) : Page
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
        var done = await c.Run(add, new SpellingInput(id, form.Get("text")));
        if (done.Ok) return PageResult.Redirect("/merchants/" + id, "merchant.saved");
        return PageResult.From(done.Error!.Code == "merchant.spelling_taken" ? FormAmount.Wrong(done.Error, "text") : done.Error);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var back = "/merchants/" + _merchant.Id;
        page.Title("merchant.add_spelling").AddDialog(new DialogCard("merchant.add_spelling", back, [new Form(back + "/spelling", new FormControl("text", "merchant.spelling_as", Form, maxLength: 200, start: "").Required().Autofocus()) { Id = id }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("merchant.add", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'm'));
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

    public override IComponent Define() => _proposals.Count == 0 ? new El(Tag.Div) : new ResultPart("merchant.maybe", new ResultRows(_proposals.Select(p => new ResultRow(null, new Text(p.Example), null, null)
    {
        Key = new Piece((ref Html w) =>
        {
            w.Open(Tag.Span); w.Class("row-end"u8);
            PostButton.Write(ref w, "/merchants/" + _id, "merchant.take", ButtonKind.Tonal, null, false, [("do", "proposal"), ("spelling", p.Spelling), ("accept", "1")]);
            PostButton.Write(ref w, "/merchants/" + _id, "merchant.no", ButtonKind.Quiet, null, false, [("do", "proposal"), ("spelling", p.Spelling), ("accept", "0")]);
            w.Close(Tag.Span);
        }),
    }))) { Bare = true };
}

/// <summary>The person's own picture (a png, jpeg or webp up to 256 KB): the file field of the base, read from the form's files and checked by its bytes, never by its name or the type the browser says.</summary>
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
            [new FileDrop($"/merchants/{_merchant.Id}/picture", "picture") { Accept = "image/png,image/jpeg,image/webp", HintKey = "merchant.picture_hint" }], [],
            [new LinkButton("/merchants/" + _merchant.Id, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }]));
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
        page.Title("merchant.fetch_logo").AddDialog(new DialogCard("merchant.fetch_logo", back, [.. body], [], [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("merchant.fetch_go", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }]));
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
        page.Title("merchant.merge_title").AddDialog(new DialogCard("merchant.merge_title", back, [body], [], [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, .. _others.Count > 0 ? [new Button("merchant.merge", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }] : Array.Empty<IComponent>()]));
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
        page.Title("merchant.delete_title").AddDialog(new Confirm("merchant.delete_title", "merchant.delete_text", "name", _merchant.Name, "common.delete", $"/merchants/{_merchant.Id}/delete", "/merchants/" + _merchant.Id) { IconName = Ic.Trash });
}
