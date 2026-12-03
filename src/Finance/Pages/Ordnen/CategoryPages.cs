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
    public static OrderRow Row(Category c, IReadOnlyDictionary<Guid, Category> all, bool write, bool first, bool last)
    {
        var parent = c.ParentId is { } p && all.TryGetValue(p, out var found) ? found : null;
        var icon = c.Icon ?? parent?.Icon;
        List<MenuItem> menu = [MenuItem.Link("common.edit", "/categories/" + c.Id, Ic.Edit)];
        if (write)
        {
            menu.Add(MenuItem.Link("category.add_child", "/categories/new?parent=" + c.Id, Ic.Plus));
            if (!first) menu.Add(MenuItem.Post("category.up", "/categories", Sym.Up, false, ("do", "move"), ("id", c.Id.ToString()), ("direction", "up")));
            if (!last) menu.Add(MenuItem.Post("category.down", "/categories", Ic.Down, false, ("do", "move"), ("id", c.Id.ToString()), ("direction", "down")));
            menu.Add(MenuItem.Link("category.merge", $"/categories/{c.Id}/merge", Sym.Arrows));
            menu.Add(MenuItem.Post(c.ArchivedAt is null ? "category.archive" : "category.unarchive", "/categories", Sym.Folder, false, ("do", "archive"), ("id", c.Id.ToString()), ("archived", c.ArchivedAt is null ? "1" : "0")));
            menu.Add(MenuItem.Separator());
            menu.Add(MenuItem.Link("common.delete", $"/categories/{c.Id}/delete", Ic.Trash, danger: true));
        }
        return new(write ? "/categories/" + c.Id : null, c.Name, null, icon is not null && IconSprite.Has(icon) ? icon : null, c.Color ?? parent?.Color ?? 0, null,
            c.ArchivedAt is null ? null : new T("category.archived_mark"), write ? [.. menu] : null, c.ArchivedAt is not null, "categories.bookings", c.Bookings);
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
[Page("/categories", FinanzenHost.Perm.Read)]
public sealed class CategoriesPage(ReadCategories read, SeedCategories seed, UpdateCategory update, MoveCategory move) : Page
{
    private IReadOnlyList<Category> _all = [];
    private bool _write, _archived;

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
        var byId = _all.ToDictionary(x => x.Id);
        var shown = _all.Where(x => _archived || x.ArchivedAt is null).ToList();
        page.Add(new Chips("categories.more", new Chip(_archived ? "/categories" : "/categories?archived=1", _archived ? "categories.hide_archived" : "categories.show_archived", _archived)));
        foreach (var root in shown.Where(x => x.ParentId is null || !byId.ContainsKey(x.ParentId.Value)).OrderBy(x => x.Sort).ThenBy(x => x.Name))
        {
            var children = shown.Where(x => x.ParentId == root.Id).OrderBy(x => x.Sort).ThenBy(x => x.Name).ToList();
            var siblings = shown.Where(x => x.ParentId == root.ParentId || x.ParentId is null && root.ParentId is null).OrderBy(x => x.Sort).ThenBy(x => x.Name).ToList();
            var rows = new List<OrderRow> { CategoryLook.Row(root, byId, _write, siblings[0].Id == root.Id, siblings[^1].Id == root.Id) };
            rows.AddRange(children.Select((x, i) => CategoryLook.Row(x, byId, _write, i == 0, i == children.Count - 1)));
            page.Add(new OrderCard(children.Count + 1, false, new OrderRows(rows)) { Title = root.Name });
        }
        if (_write) page.Add(new ActionBar(null, null, new LinkButton("/categories/new", "category.new", ButtonKind.Primary) { IconName = Ic.Plus }));
    }
}

internal static class CategoryForm
{
    public static DialogCard Dialog(string titleKey, string action, FormState state, Category? c, IReadOnlyList<ChoiceCategory> all, Guid? parent, string? deleteHref)
    {
        const string id = "dialog-form";
        return new DialogCard(titleKey, "/categories",
            [new Form(action,
                new FormControl("name", "category.name", state, maxLength: 100, start: c?.Name ?? "").Required().Autofocus(),
                new FormSelect("parentId", "category.parent", state, CategoryLook.Parents(all, c?.Id), c?.ParentId?.ToString() ?? parent?.ToString() ?? "") { Search = true },
                new MarkChoice(state.Value("color", c?.Color?.ToString(CultureInfo.InvariantCulture) ?? ""), state.Value("icon", c?.Icon ?? "")),
                new Hint("category.color_hint")) { Id = id }],
            deleteHref is null ? [] : [new LinkButton(deleteHref, "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash }],
            [new LinkButton("/categories", "common.cancel", ButtonKind.Quiet), new Button("common.save", ButtonKind.Primary) { FormId = id }]);
    }

    public static CategoryInput Read(FormData f, bool archived) => new(f.Get("name"), Guid.TryParse(f.Get("parentId"), out var p) ? p : null, int.TryParse(f.Get("color"), out var c) ? c : null, f.Get("icon"), archived);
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
        var done = await c.Run(update, new CategoryUpdate(id, CategoryForm.Read(form, form.Get("archived") == "1")));
        return done.Ok ? PageResult.Redirect("/categories", "category.saved") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("category.edit").AddDialog(CategoryForm.Dialog("category.edit", "/categories/" + _category.Id, Form, _category, _choices.Categories, null, _write && !_category.IsDefault ? $"/categories/{_category.Id}/delete" : null));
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
            page.Title("category.delete_title").AddDialog(new Confirm("category.delete_title", "category.delete_text", "name", _category.Name, "common.delete", $"/categories/{_category.Id}/delete", back));
            return;
        }
        page.Title("category.delete_title").AddDialog(new DialogCard("category.delete_title", back,
            [new Notice("", new Say("category.in_use", ("bookings", _inUse.GetValueOrDefault("bookings", "0")), ("rules", _inUse.GetValueOrDefault("rules", "0")), ("children", _inUse.GetValueOrDefault("children", "0"))))], [],
            [new LinkButton(back, "common.close", ButtonKind.Quiet), new LinkButton($"/categories/{_category.Id}/merge", "category.merge", ButtonKind.Primary)]));
    }
}
