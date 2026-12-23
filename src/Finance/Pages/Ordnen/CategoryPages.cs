using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Categories;
using Finance.Services;

namespace Finance.Pages;

/// <summary>How a category looks as a row and as a choice: the round mark (its own symbol and colour, else its parent's) and the name under its parent's.</summary>
internal static class CategoryLook
{
    public static OrderRow Row(Category c, IReadOnlyDictionary<Guid, Category> all, bool write)
    {
        var parent = c.ParentId is { } p && all.TryGetValue(p, out var found) ? found : null;
        var icon = c.Icon ?? parent?.Icon;
        return new("/categories/" + c.Id, c.Name, null, icon is not null && IconSprite.Has(icon) ? icon : null, c.Color ?? parent?.Color ?? 0, null,
            c.ArchivedAt is null ? null : new T("category.archived_mark"), null, c.ArchivedAt is not null, "categories.bookings", c.Bookings);
    }

    /// <summary>The names from just under the root down to the category's parent ("Eltern › Kind"), for a row that is not a direct child.</summary>
    public static IEnumerable<string> Path(Category c, IReadOnlyDictionary<Guid, Category> all, Category root)
    {
        var names = new List<string>();
        for (var up = c.ParentId is { } p && all.TryGetValue(p, out var f) ? f : null; up is not null && up.Id != root.Id; up = up.ParentId is { } q && all.TryGetValue(q, out var g) ? g : null) names.Insert(0, up.Name);
        return names;
    }

    /// <summary>The categories to choose a parent among: "Hauptkategorie" first, then the tree with a child named under its parent.</summary>
    public static Choice[] Parents(IReadOnlyList<ChoiceCategory> categories, Guid? except)
    {
        var byId = categories.ToDictionary(x => x.Id);
        return [new("", "category.root"), .. categories.Where(x => !x.Archived && x.Id != except && x.ParentId is null).Select(x => new Choice(x.Id.ToString(), "", Text: x.Name)),
            .. categories.Where(x => !x.Archived && x.Id != except && x.ParentId is { } p && byId.ContainsKey(p) && byId[p].ParentId is null && byId[p].Id != except).Select(x => new Choice(x.Id.ToString(), "", Text: byId[x.ParentId!.Value].Name + " › " + x.Name))];
    }
}

/// <summary>Kategorien (PAGES.md): every root is a card that folds, its children are the rows inside; the menu of a row holds what changes it. The default set is made as the page first opens. One trip (two on the very first visit).</summary>
// the first open seeds and reads again; the fourth call asks what a file import left to tidy up (the notice at the top)
[Budget(Calls = 4, Trips = 4)]
[Page("/categories", FinanzenHost.Perm.Read)]
public sealed class CategoriesPage(ReadCategories read, SeedCategories seed, UpdateCategory update, MoveCategory move, ReadCategoryTidy tidy) : Page
{
    private IReadOnlyList<Category> _all = [];
    private bool _write, _archived;
    private int _tidy;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _archived = c.QueryFlag("archived") == true;
        var r = await c.Run(read, default);
        if (r.Ok && !r.Value.Seeded && _write)
        {
            await c.Run(seed, default);
            r = await c.Run(read, default);
        }
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _all = r.Value.Items;
        if (_write && await c.Run(tidy, default) is { Ok: true } found) _tidy = found.Value.Count;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!Guid.TryParse(form.Get("id"), out var id)) return PageResult.Redirect("/categories");
        switch (form.Get("do"))
        {
            case "move":
            {
                var done = await c.Run(move, new CategoryMove(id, form.Get("direction")));
                return done.Ok ? PageResult.Redirect("/categories") : PageResult.Fail(done.Error!);
            }
            case "archive":
            {
                var tree = await c.Run(read, default);
                if (!tree.Ok) return PageResult.Fail(tree.Error!);
                if (tree.Value.Items.FirstOrDefault(x => x.Id == id) is not { } one) return PageResult.Fail(Error.NotFound());
                var archive = form.Get("archived") == "1";
                var done = await c.Run(update, new CategoryUpdate(id, new CategoryInput(one.Name, one.ParentId, one.Color, one.Icon, archive)));
                return done.Ok ? PageResult.Redirect("/categories" + (archive ? "" : "?archived=1"), archive ? "category.archived_done" : "category.unarchived") : PageResult.Fail(done.Error!);
            }
            default:
                return PageResult.Redirect("/categories");
        }
    }

    public override void Define(PageBody page)
    {
        page.Title("categories.title").Back("/settings").Layout("narrow stack");
        // what a file import made that the catalogue has already: the text, then its button on a row of its own under it (as the notice of the fill)
        if (_tidy > 0)
            page.Add(new Notice("", new Say(_tidy == 1 ? "tidy.notice_one" : "tidy.notice", ("n", _tidy.ToString(CultureInfo.InvariantCulture))), new El(Tag.Div, new LinkButton("/categories/tidy", "tidy.view", ButtonKind.Tonal) { IconName = Ic.List }).Class("cluster")));
        var byId = _all.ToDictionary(x => x.Id);
        var shown = _all.Where(x => _archived || x.ArchivedAt is null).ToList();
        page.Add(new Chips("categories.more", new Chip(_archived ? "/categories" : "/categories?archived=1", _archived ? "categories.hide_archived" : "categories.show_archived", _archived)));
        // an archived root stays as the head of its card while an active child of it is shown, or the child could not be reached with the archived ones hidden
        var shownIds = shown.Select(x => x.Id).ToHashSet();
        // the tree is up to four levels deep (ORDNEN-2): a card holds its root and every shown descendant, depth first, a deeper one with its path as the line under its name
        List<Category> Below(Category parent) => [.. _all.Where(x => x.ParentId == parent.Id).OrderBy(x => x.Sort).ThenBy(x => x.Name).SelectMany(x => new[] { x }.Concat(Below(x)))];
        var heads = _all.Where(x => x.ParentId is null || !byId.ContainsKey(x.ParentId.Value)).Where(x => shownIds.Contains(x.Id) || Below(x).Any(k => shownIds.Contains(k.Id)));
        foreach (var root in heads.OrderBy(x => x.Sort).ThenBy(x => x.Name))
        {
            // the head of the card is the root's name: its own row says what it is (the root itself), not the name again
            List<OrderRow> rows = [];
            if (shownIds.Contains(root.Id)) rows.Add(CategoryLook.Row(root, byId, _write) with { TitleBody = new T("category.root_itself") });
            foreach (var x in Below(root).Where(k => shownIds.Contains(k.Id)))
            {
                var row = CategoryLook.Row(x, byId, _write);
                rows.Add(x.ParentId == root.Id ? row : row with { Sub = string.Join(" › ", CategoryLook.Path(x, byId, root)) });
            }
            // a root without children needs no card that folds over one line: it is its own row, under its name
            if (rows.Count == 1 && shownIds.Contains(root.Id)) page.Add(new Card(null, new OrderRows([CategoryLook.Row(root, byId, _write)])) { Flush = true });
            else page.Add(new OrderCard(rows.Count, false, new OrderRows(rows)) { Title = root.Name });
        }
        if (_write) page.Add(new ActionBar(null, null, new LinkButton("/categories/new", "category.new", ButtonKind.Primary) { IconName = Ic.Plus }));
    }
}

/// <summary>"Kategorien aufräumen": what a file import made that the catalogue has already, one row each ("Shopping → Einkaufen · 732 Buchungen") with a check box (ticked), and one button that merges the ticked ones.</summary>
[Page("/categories/tidy", FinanzenHost.Perm.Write)]
public sealed class CategoryTidyPage(ReadCategoryTidy read, MergeCategories merge) : Page
{
    private IReadOnlyList<TidyProposal> _rows = [];

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, default);
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _rows = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var ids = form.GetAll("ids").Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).Distinct().ToArray();
        if (ids.Length == 0) return PageResult.Redirect("/categories/tidy");
        var done = await c.Run(merge, new CategoriesMerge(ids));
        return done.Ok ? PageResult.Redirect("/categories", done.Value.Count == 1 ? "tidy.done_one" : "tidy.done", [("n", done.Value.Count)]) : done.Error!.Code is "category.cycle" or "category.too_deep" ? PageResult.Redirect("/categories/tidy", "err." + done.Error.Code) : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("tidy.title").Back("/categories").Layout("narrow stack");
        if (_rows.Count == 0) { page.Add(new EmptyState(Ic.Check, "tidy.none")); return; }
        page.Add(new El(Tag.P, new T("tidy.text")));
        page.Add(new Form("/categories/tidy", new Card(null, new El(Tag.Div, [.. _rows.Select(x => (IComponent)new TidyRowCheck(x))]).Class("stack")), new Button("tidy.merge", ButtonKind.Primary) { IconName = Ic.Check }));
    }

    /// <summary>One row: the check box (ticked), "Shopping → Einkaufen" and how many bookings go with it.</summary>
    private sealed class TidyRowCheck(TidyProposal row) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Label); h.Class("check"u8);
            h.Open(Tag.Input); h.Set(Attr.Type, "checkbox"); h.Set(Attr.NameOf, "ids"); h.Set(Attr.Value, row.SourceId.ToString()); h.Flag(Attr.Checked);
            h.Open(Tag.Span); h.Text(row.SourceName + " → " + row.TargetPath + " · "); h.Plural("categories.bookings", (int)Math.Min(row.Bookings, int.MaxValue)); h.Close(Tag.Span);
            h.Close(Tag.Label);
        }
    }
}

internal static class CategoryForm
{
    public static DialogCard Dialog(string titleKey, string action, FormState state, Category? c, IReadOnlyList<ChoiceCategory> all, Guid? parent, string? deleteHref, params IComponent[] more)
    {
        const string id = "dialog-form";
        return new DialogCard(titleKey, "/categories",
            [new Form(action,
                new FormControl("name", "category.name", state, maxLength: 100, start: c?.Name ?? "").Required().Autofocus(),
                new FormSelect("parentId", "category.parent", state, CategoryLook.Parents(all, c?.Id), c?.ParentId?.ToString() ?? parent?.ToString() ?? "") { Search = true },
                new MarkChoice(state.Value("color", c?.Color?.ToString(CultureInfo.InvariantCulture) ?? ""), state.Value("icon", c?.Icon ?? "")),
                new Notice("", new T("category.color_hint"))) { Id = id }, .. more],
            deleteHref is null ? [] : [new LinkButton(deleteHref, "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash }],
            [new LinkButton("/categories", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }]);
    }

    public static CategoryInput Read(FormData f, bool? archived) => new(f.Get("name"), Guid.TryParse(f.Get("parentId"), out var p) ? p : null, int.TryParse(f.Get("color"), out var c) ? c : null, f.Get("icon"), archived);
}

[Page("/categories/new", FinanzenHost.Perm.Write)]
public sealed class CategoryNewPage(ReadBookingChoices choices, CreateCategory create) : Page
{
    private BookingChoices _choices = new([], [], [], []);
    private Guid? _parent;

    public override async ValueTask Load(PageContext c)
    {
        _parent = c.QueryGuid("parent");
        var all = await c.Run(choices, new ChoiceQuery());
        if (all.Ok) _choices = all.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var made = await c.Run(create, CategoryForm.Read(form, false));
        return made.Ok ? PageResult.Redirect("/categories", "category.added") : PageResult.From(made.Error!);
    }

    public override void Define(PageBody page) => page.Title("category.new").AddDialog(CategoryForm.Dialog("category.new", "/categories/new", Form, null, _choices.Categories, _parent, null));
}

[Page("/categories/{id:guid}", FinanzenHost.Perm.Read)]
public sealed class CategoryEditPage(ReadCategories read, ReadBookingChoices choices, UpdateCategory update) : Page
{
    private Category _category = null!;
    private BookingChoices _choices = new([], [], [], []);
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, default);
        if (!r.Ok) { c.Fail(r.Error!); return; }
        if (r.Value.Items.FirstOrDefault(x => x.Id == c.RouteGuid("id")) is not { } found) { c.Fail(Error.NotFound()); return; }
        _category = found;
        var all = await c.Run(choices, new ChoiceQuery());
        if (all.Ok) _choices = all.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!c.Allows(FinanzenHost.Perm.Write)) return PageResult.Fail(Error.Forbidden());
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var done = await c.Run(update, new CategoryUpdate(id, CategoryForm.Read(form, null)));
        return done.Ok ? PageResult.Redirect("/categories", "category.saved") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        IComponent[] more = _write ? [new Card(null,
                new LinkRow("category.add_child", null, "/categories/new?parent=" + _category.Id), new LinkRow("category.merge", null, $"/categories/{_category.Id}/merge"),
                new PostButton("/categories", "category.up") { IconName = Sym.Up, Fields = [("do", "move"), ("id", _category.Id.ToString()), ("direction", "up")], Mini = false },
                new PostButton("/categories", "category.down") { IconName = Ic.Right, Fields = [("do", "move"), ("id", _category.Id.ToString()), ("direction", "down")], Mini = false },
                new PostButton("/categories", _category.ArchivedAt is null ? "category.archive" : "category.unarchive") { IconName = Ic.Inbox, Fields = [("do", "archive"), ("id", _category.Id.ToString()), ("archived", _category.ArchivedAt is null ? "1" : "0")], Mini = false })] : [];
        page.Title("category.edit").AddDialog(CategoryForm.Dialog("category.edit", "/categories/" + _category.Id, Form, _category, _choices.Categories, null, _write ? $"/categories/{_category.Id}/delete" : null, more));
    }
}

/// <summary>"Alles aus „Kaffee“ nach …": the picker of the base chooses where everything goes; the first is deleted, or archived with the check box.</summary>
[Page("/categories/{id:guid}/merge", FinanzenHost.Perm.Write)]
public sealed class CategoryMergePage(ReadCategories read, ReadBookingChoices choices, MergeCategory merge) : Page
{
    private Category _category = null!;
    private BookingChoices _choices = new([], [], [], []);

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, default);
        if (!r.Ok) { c.Fail(r.Error!); return; }
        if (r.Value.Items.FirstOrDefault(x => x.Id == c.RouteGuid("id")) is not { } found) { c.Fail(Error.NotFound()); return; }
        _category = found;
        var all = await c.Run(choices, new ChoiceQuery());
        if (all.Ok) _choices = all.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var done = await c.Run(merge, new CategoryMerge(id, Guid.TryParse(form.Get("target"), out var t) ? t : null, form.Get("always") == "on"));
        return done.Ok ? PageResult.Redirect("/categories", "category.merged") : done.Error!.Code is "category.cycle" or "category.too_deep" or "category.merge_self" ? PageResult.Redirect($"/categories/{id}/merge", "err." + done.Error.Code) : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("category.merge_title").Back("/categories").Layout("narrow stack")
            .Add(new Say("category.merge_into", ("name", _category.Name)))
            .Add(new CategoryPicker($"/categories/{_category.Id}/merge", "target", Picker.Items(_choices.Categories.Where(x => x.Id != _category.Id).ToList())) { AllowNone = false, CancelHref = "/categories", AlwaysKey = "category.merge_archive", TitleKey = "category.merge_title" });
}

/// <summary>The question before a category is deleted; one that is still in use says what uses it and offers to merge or archive it instead.</summary>
[Page("/categories/{id:guid}/delete", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class CategoryDeletePage(ReadCategories read, DeleteCategory delete) : Page
{
    private Category _category = null!;
    private IReadOnlyDictionary<string, string>? _inUse;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, default);
        if (!r.Ok) { c.Fail(r.Error!); return; }
        if (r.Value.Items.FirstOrDefault(x => x.Id == c.RouteGuid("id")) is not { } found) { c.Fail(Error.NotFound()); return; }
        _category = found;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var done = await c.Run(delete, new ById(id));
        if (done.Ok) return PageResult.Redirect("/categories", "category.deleted");
        if (done.Error!.Code != "category.in_use") return PageResult.Fail(done.Error);
        _inUse = done.Error.Fields;
        var r = await c.Run(read, default);
        if (r.Ok && r.Value.Items.FirstOrDefault(x => x.Id == id) is { } one) _category = one;
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        var back = "/categories";
        if (_inUse is null)
        {
            page.Title("category.delete_title").AddDialog(new Confirm("category.delete_title", "category.delete_text", "name", _category.Name, "common.delete", $"/categories/{_category.Id}/delete", back) { IconName = Ic.Trash });
            return;
        }
        page.Title("category.delete_title").AddDialog(new DialogCard("category.delete_title", back,
            [new Notice("", new Say("category.in_use", ("bookings", _inUse.GetValueOrDefault("bookings", "0")), ("rules", _inUse.GetValueOrDefault("rules", "0")), ("children", _inUse.GetValueOrDefault("children", "0")), ("budgets", _inUse.GetValueOrDefault("budgets", "0"))))], [],
            [new LinkButton(back, "common.close", ButtonKind.Quiet) { IconName = Ic.X }, new LinkButton($"/categories/{_category.Id}/merge", "category.merge", ButtonKind.Primary) { IconName = Ic.List }]));
    }
}
