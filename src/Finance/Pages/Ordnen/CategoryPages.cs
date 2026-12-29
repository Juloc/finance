using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Bookings;
using Finance.Budgets;
using Finance.Analysis;
using Finance.Categories;
using Finance.Services;

namespace Finance.Pages;

/// <summary>The path of a category and the choice of a parent.</summary>
internal static class CategoryLook
{
    /// <summary>The names from just under the root down to the category's parent ("Eltern › Kind"), for a row that is not a direct child.</summary>
    public static IEnumerable<string> Path(Category c, IReadOnlyDictionary<Guid, Category> all, Category root)
    {
        var names = new List<string>();
        for (var up = c.ParentId is { } p && all.TryGetValue(p, out var f) ? f : null; up is not null && up.Id != root.Id; up = up.ParentId is { } q && all.TryGetValue(q, out var g) ? g : null) names.Insert(0, up.Name);
        return names;
    }

    /// <summary>The categories to choose a parent among: "Hauptkategorie" first, then the tree with a child named under its parent.</summary>
    public static List<PickRow> Parents(IReadOnlyList<ChoiceCategory> categories, Guid? except) =>
        [.. Picks.Categories([.. categories.Where(x => !x.Archived && x.Id != except && (x.ParentId is null || x.ParentId != except))]).Select(x => x with { EditHref = null, AddHref = null })];
}

/// <summary>The three places that keep the data in order: the capsule on top of each says which one this is (the draft).</summary>
public sealed class OrderCapsule(string current) : IComponent
{
    public void Write(ref Html h) =>
        new Capsule("categories.title", new NavLink("/tidy", "tidyup.title", current == "tidyup"), new NavLink("/categories", "categories.title", current == "categories"), new NavLink("/merchants", "merchants.title", current == "merchants"), new NavLink("/rules", "rules.title", current == "rules")).Write(ref h);
}

/// <summary>
/// Kategorien (PAGES.md, the accepted draft): beside the list of the groups (closed at first, each with what it took this month, its budget and a menu), the bookings without a category with what the person's history suggests, and two categories that
/// mean the same. The archived ones stand at the end, closed. The default set is made as the page first opens.
/// </summary>
// the categories (the tidy too), the month (the tree, the rates, the bookings without one) and the budgets; the first visit seeds and reads again
[Budget(Calls = 6, Trips = 16)]
[Page("/categories", FinanzenHost.Perm.Read)]
public sealed class CategoriesPage(ReadCategories read, SeedCategories seed, UpdateCategory update, MoveCategory move, ReadCategoryTidy tidy, ReadCategoryMonth month, ReadBudgets budgets, MergeCategories merge, KeepCategories keep, UndoHint unanswer, SetBookingCategory set) : Page
{
    private IReadOnlyList<Category> _all = [];
    private IReadOnlyList<TidyProposal> _tidy = [];
    private CategoryMonthView _month = null!;
    private IReadOnlyList<BudgetRow> _budgets = [];
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, default);
        if (r.Ok && !r.Value.Seeded && _write)
        {
            await c.Run(seed, default);
            r = await c.Run(read, default);
        }
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _all = r.Value.Items;
        if (_write && await c.Run(tidy, default) is { Ok: true } found) _tidy = found.Value;
        var m = await c.Run(month, default);
        if (!m.Ok) { c.Fail(m.Error!); return; }
        _month = m.Value;
        if (await c.Run(budgets, new BudgetsQuery()) is { Ok: true } b) _budgets = b.Value.Items;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        // "Zurück" of the message after "Beide behalten"
        if (c.Query("undo") is { } apart && apart.StartsWith(FileCategoryMap.ApartPrefix, StringComparison.Ordinal))
        {
            var back = await c.Run(unanswer, new HintDismiss(apart));
            return back.Ok ? PageResult.Redirect("/categories", "contracts.undone") : back.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect("/categories", "contracts.undone_gone") : PageResult.Fail(back.Error);
        }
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
                return done.Ok ? PageResult.Redirect("/categories", archive ? "category.archived_done" : "category.unarchived") : PageResult.Fail(done.Error!);
            }
            case "merge":
            {
                var done = await c.Run(merge, new CategoriesMerge([id]));
                return done.Ok ? PageResult.Redirect("/categories", "tidy.done_one") : done.Error!.Code is "category.cycle" or "category.too_deep" ? PageResult.Redirect("/categories", "err." + done.Error.Code) : PageResult.Fail(done.Error!);
            }
            case "keep":
            {
                var done = await c.Run(keep, new CategoriesKeep(id));
                return done.Ok ? PageResult.Redirect("/categories", "tidy.kept", action: new HintAction("/categories?undo=" + Uri.EscapeDataString(done.Value.Key), "contracts.back", Post: true)) : PageResult.Fail(done.Error!);
            }
            case "assign":
            {
                if (!Guid.TryParse(form.Get("category"), out var category)) return PageResult.Redirect("/categories");
                var done = await c.Run(set, new CategoryChange(id, category, false, null));
                return done.Ok ? PageResult.Redirect("/categories", "booking.updated") : PageResult.Fail(done.Error!);
            }
            default:
                return PageResult.Redirect("/categories");
        }
    }

    public override void Define(PageBody page)
    {
        page.Title("categories.title").HeadUnseen().Layout("stack");
        page.Add(new OrderCapsule("categories"));
        page.Add(new CategoryBoard(_all, _tidy, _month, _budgets, _write));
        if (_write) page.Add(new ActionBar(null, null, new LinkButton("/categories/new", "category.new_short", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true }));
    }
}

/// <summary>The two columns: what waits for a decision, and the person's categories with the archived ones after them. Nothing waiting is one column.</summary>
internal sealed class CategoryBoard(IReadOnlyList<Category> all, IReadOnlyList<TidyProposal> tidy, CategoryMonthView month, IReadOnlyList<BudgetRow> budgets, bool write) : IComponent
{
    private readonly Dictionary<Guid, Category> _byId = all.ToDictionary(x => x.Id);

    public void Write(ref Html h)
    {
        var waiting = month.Open.Count > 0 || tidy.Count > 0;
        h.Open(Tag.Div); h.Class("kg-grid"u8); if (waiting) h.Class("kg-two"u8);
        if (waiting)
        {
            h.Open(Tag.Div); h.Class("kg-col"u8);
            Queue(ref h);
            Twice(ref h);
            h.Close(Tag.Div);
        }
        h.Open(Tag.Div); h.Class("kg-col"u8);
        Groups(ref h);
        Archived(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    private Category? Of(Guid? id) => id is { } g && _byId.TryGetValue(g, out var c) ? c : null;

    private int Color(Category c) => c.Color ?? Of(c.ParentId)?.Color ?? 0;

    private void Mark(ref Html h, Category c)
    {
        var icon = c.Icon ?? Of(c.ParentId)?.Icon ?? Sym.Tag;
        new Avatar(c.Name) { IconName = IconSprite.Has(icon) ? icon : Sym.Tag, Cat = Color(c), Square = true }.Write(ref h);
    }

    private static void SubNumber(ref Html h, string key, long n) => h.Plural(key, (int)Math.Min(n, int.MaxValue));

    private void Queue(ref Html h)
    {
        if (month.Open.Count == 0) return;
        h.Open(Tag.Section); h.Class("kg-part"u8);
        h.Open(Tag.H2); h.Class("kg-h"u8); h.T("analysis.no_category"); h.Close(Tag.H2);
        h.Open(Tag.Ul); h.Class("kg-tray"u8);
        // beside the groups as many as fill their height (a row is about 105 px, a group 67, the card "Zweimal dasselbe?" 230); a phone shows the first three
        var groups = all.Count(x => x.ParentId is null && x.ArchivedAt is null);
        foreach (var b in month.Open.Take(Math.Max(3, (groups * 67 - (tidy.Count > 0 ? 230 : 0)) / 105)))
        {
            var name = b.Counterparty.Length > 0 ? b.Counterparty : b.Purpose;
            h.Open(Tag.Li); h.Class("kg-ask"u8);
            new Avatar(name) { IconName = Sym.Tag, Cat = 0, Square = true }.Write(ref h);
            h.Open(Tag.Div); h.Class("kg-name"u8);
            h.Open(Tag.A); h.Class("kg-title"u8); h.Set(Attr.Href, "/bookings/" + b.Id.ToString("D")); h.Text(name); h.Close(Tag.A);
            h.Open(Tag.Span);
            if (b.Day is { } day) { h.Text(AnalysisWords.Day(h, day)); h.Text(" · "); }
            h.Text(b.Account + " · " + PlanText.Money(h, b.Amount, b.Currency));
            h.Close(Tag.Span);
            if (write)
            {
                h.Open(Tag.Div); h.Class("kg-do"u8);
                if (Of(b.Suggested) is { } suggested)
                {
                    var name_ = suggested.Name;
                    new Form("/categories", new HiddenField("do", "assign"), new HiddenField("id", b.Id.ToString("D")), new HiddenField("category", suggested.Id.ToString("D")), new Piece((ref Html w) =>
                    {
                        w.Open(Tag.Button); w.Class("btn"u8); w.Class("sm"u8); w.Class("kg-suggest"u8); w.Set(Attr.Type, "submit"); Icon.Write(ref w, Ic.Check); w.Open(Tag.Span); w.Text(name_); w.Close(Tag.Span); w.Close(Tag.Button);
                    })) { Layout = "" }.Write(ref h);
                }
                new LinkButton("/bookings/" + b.Id.ToString("D") + "/category?from=/categories", "booking.category", ButtonKind.Quiet) { IconName = Ic.Edit, IconOnly = Of(b.Suggested) is not null, Mini = true }.Write(ref h);
                h.Close(Tag.Div);
            }
            h.Close(Tag.Div);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        if (month.OpenCount > month.Open.Count)
        {
            h.Open(Tag.A); h.Class("kg-more"u8); h.Set(Attr.Href, "/tidy");
            h.T("categories.all_open", "n", month.OpenCount.ToString(CultureInfo.InvariantCulture)); Icon.Write(ref h, Ic.Right); h.Close(Tag.A);
        }
        h.Close(Tag.Section);
    }

    /// <summary>"Zweimal dasselbe?": the first category a file import made that the catalogue has already, with the main category both belong to and the answers "merge" and "keep both"; more of them are all on one page.</summary>
    private void Twice(ref Html h)
    {
        if (tidy.Count == 0) return;
        var first = tidy[0];
        if (Of(first.SourceId) is not { } source || Of(first.TargetId) is not { } target) return;
        var main = target;
        for (var i = 0; i < 8 && Of(main.ParentId) is { } up; i++) main = up;
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("stack"u8); h.Class("kg-merge"u8);
        h.Open(Tag.Div); h.Class("kg-merge-head"u8);
        h.Open(Tag.H2); h.Class("kg-twice-title"u8); h.T("categories.twice"); h.Close(Tag.H2);
        if (main != target)
        {
            var sign = main.Icon ?? Sym.Tag;
            h.Open(Tag.Span); h.Class("badge"u8); h.Class("no"u8);
            Icon.Write(ref h, IconSprite.Has(sign) ? sign : Sym.Tag);
            h.Text(main.Name);
            h.Close(Tag.Span);
        }
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("kg-pair"u8);
        foreach (var (c, count) in new[] { (source, first.Bookings), (target, target.Bookings) })
        {
            if (c == target) Icon.Write(ref h, Sym.Arrows);
            h.Open(Tag.Span); h.Class("kg-one"u8);
            Mark(ref h, c);
            h.Open(Tag.Span); h.Class("kg-name"u8);
            h.Open(Tag.B); h.Text(c.Name); h.Close(Tag.B);
            h.Open(Tag.Span); SubNumber(ref h, "categories.bookings", count); h.Close(Tag.Span);
            h.Close(Tag.Span);
            h.Close(Tag.Span);
        }
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("kg-do"u8);
        var id = first.SourceId.ToString("D");
        new PostButton("/categories", "tidy.merge") { Kind = ButtonKind.Primary, IconName = Ic.Link, Mini = true, Fields = [("do", "merge"), ("id", id)] }.Write(ref h);
        new PostButton("/categories", "tidy.keep") { IconName = Ic.X, Mini = true, Fields = [("do", "keep"), ("id", id)] }.Write(ref h);
        h.Close(Tag.Div);
        if (tidy.Count > 1)
        {
            h.Open(Tag.A); h.Class("kg-more"u8); h.Class("kg-pairs"u8); h.Set(Attr.Href, "/categories/tidy");
            h.T("categories.all_open", "n", tidy.Count.ToString(CultureInfo.InvariantCulture)); Icon.Write(ref h, Ic.Right); h.Close(Tag.A);
        }
        h.Close(Tag.Section);
    }

    /// <summary>Every category under <paramref name="parent"/>, depth first, in the person's order.</summary>
    private List<Category> Below(Category parent) => [.. all.Where(x => x.ParentId == parent.Id).OrderBy(x => x.Sort).ThenBy(x => x.Name).SelectMany(x => new[] { x }.Concat(Below(x)))];

    private void Groups(ref Html h)
    {
        // an archived root stays as the head of its group while an active child of it is shown, or the child could not be reached
        var roots = all.Where(x => x.ParentId is null || !_byId.ContainsKey(x.ParentId.Value)).Where(x => x.ArchivedAt is null || Below(x).Any(k => k.ArchivedAt is null)).OrderBy(x => x.Sort).ThenBy(x => x.Name).ToList();
        if (roots.Count == 0) return;
        h.Open(Tag.Section); h.Class("kg-part"u8);
        h.Open(Tag.H2); h.Class("kg-h"u8); h.T("categories.mine"); h.Text(" · " + AnalysisWords.Month(h, month.Month.Month)); h.Close(Tag.H2);
        h.Open(Tag.Ul); h.Class("kg-tray"u8);
        foreach (var root in roots) Group(ref h, root);
        h.Close(Tag.Ul);
        h.Close(Tag.Section);
    }

    private void Group(ref Html h, Category root)
    {
        var children = Below(root).Where(x => x.ArchivedAt is null).ToList();
        var bookings = root.Bookings + Below(root).Sum(x => x.Bookings);
        var budget = BudgetOf(root);
        h.Open(Tag.Li); h.Class("kg-group"u8);
        if (children.Count > 0) { h.Open(Tag.Details); h.Class("kg-open"u8); h.Open(Tag.Summary); h.Class("kg-line"u8); }
        else { h.Open(Tag.Div); h.Class("kg-open"u8); h.Open(Tag.Div); h.Class("kg-line"u8); }
        Mark(ref h, root);
        h.Open(Tag.Span); h.Class("kg-name"u8);
        h.Open(Tag.B);
        if (children.Count == 0) { h.Open(Tag.A); h.Set(Attr.Href, "/categories/" + root.Id.ToString("D")); h.Text(root.Name); h.Close(Tag.A); } else h.Text(root.Name);
        h.Close(Tag.B);
        h.Open(Tag.Span); h.Class("kg-wide"u8);
        if (children.Count > 0) { SubNumber(ref h, "categories.subs", children.Count); h.Text(" · "); }
        SubNumber(ref h, "categories.bookings", bookings);
        h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("kg-narrow"u8);
        SubNumber(ref h, "categories.bookings", bookings);
        if (budget is not null) { h.Text(" · "); Left(ref h, budget, false); if (PartOf(budget, root) is { } some) { h.Text(" · "); h.T(some); } }
        h.Close(Tag.Span);
        h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("kg-budget"u8);
        if (budget is not null)
        {
            h.Open(Tag.Small); Left(ref h, budget, true); h.Close(Tag.Small);
            var percent = (double)Math.Clamp(budget.Percent, 0m, 100m);
            new Meter(percent, 100) { Bare = true, Cat = Color(root), Tone = budget.State == "over" ? "danger" : "", LabelText = root.Name }.Write(ref h);
            if (PartOf(budget, root) is { } part) { h.Open(Tag.Small); h.T(part); h.Close(Tag.Small); }
        }
        else { h.Open(Tag.Small); h.T("categories.no_budget"); h.Close(Tag.Small); }
        h.Close(Tag.Span);
        Amount(ref h, root, false);
        if (children.Count > 0)
        {
            Icon.Write(ref h, Ic.Down);
            h.Close(Tag.Summary);
            h.Open(Tag.Ul); h.Class("kg-subs"u8);
            foreach (var child in children)
            {
                h.Open(Tag.Li);
                Mark(ref h, child);
                h.Open(Tag.Span); h.Class("kg-name"u8);
                h.Open(Tag.B);
                h.Open(Tag.A); h.Set(Attr.Href, "/categories/" + child.Id.ToString("D")); h.Text(child.Name); h.Close(Tag.A);
                h.Close(Tag.B);
                h.Open(Tag.Span);
                if (child.ParentId != root.Id) h.Text(string.Join(" › ", CategoryLook.Path(child, _byId, root)) + " · ");
                SubNumber(ref h, "categories.bookings", child.Bookings);
                h.Close(Tag.Span);
                h.Close(Tag.Span);
                Amount(ref h, child, true);
                MenuOf(child).Write(ref h);
                h.Close(Tag.Li);
            }
            h.Close(Tag.Ul);
            h.Close(Tag.Details);
        }
        else { h.Close(Tag.Div); h.Close(Tag.Div); }
        MenuOf(root).Write(ref h);
        h.Close(Tag.Li);
    }

    /// <summary>What the category took this month; one that only received money shows that with a plus.</summary>
    private void Amount(ref Html h, Category c, bool exact)
    {
        var (spent, income) = month.Totals.GetValueOrDefault(c.Id);
        var amount = spent != 0 || income == 0 ? spent : income;
        var text = exact ? PlanText.Money(h, amount, month.Currency) : PlanText.Whole(h, amount, month.Currency);
        h.Open(Tag.B); h.Class("kg-sum"u8); h.Text(spent == 0 && income != 0 ? "+" + text : text); h.Close(Tag.B);
    }

    /// <summary>The monthly budget that names this category and runs this month: the one that counts all of it and nothing else first, so the amount beside it is what it was used for.</summary>
    private BudgetRow? BudgetOf(Category c) =>
        budgets.Where(b => b.IsActive && b.Period == "monthly" && b.Scope.Categories.Any(s => s.Id == c.Id) && !(b.StartsOn > b.PeriodEnd) && !(b.EndsOn < b.PeriodStart)).OrderBy(b => PartOf(b, c) is null ? 0 : 1).FirstOrDefault();

    /// <summary>What a budget counts other than the whole category (the key of its words), or null: without these words "80 € of 80 € left" beside 50 € spent looks like a mistake.</summary>
    private string? PartOf(BudgetRow b, Category c) =>
        b.Scope.Accounts.Count > 0 ? "categories.part.accounts"
        : b.Scope.Merchants.Count > 0 ? "categories.part.merchants"
        : b.Scope.Collections.Count > 0 ? "categories.part.collections"
        : b.Scope.Categories.Count > 1 ? "categories.part.more"
        : !b.Scope.Categories[0].IncludeChildren && Below(c).Count > 0 ? "categories.part.no_subs"
        : PlanText.Num(b.CarriedIn) != 0 ? "categories.part.carried" : null;

    private void Left(ref Html h, BudgetRow b, bool withTotal)
    {
        var (left, total) = (PlanText.Num(b.Left), PlanText.Whole(h, PlanText.Num(b.Effective), b.Currency));
        if (left < 0)
        {
            var over = PlanText.Whole(h, -left, b.Currency);
            h.Open(Tag.Span); h.Class("kg-bad"u8);
            if (withTotal) h.T("categories.over_of", ("over", over), ("total", total)); else h.T("budget.over", "over", over);
            h.Close(Tag.Span);
        }
        else if (withTotal) h.T("categories.left_of", ("left", PlanText.Whole(h, left, b.Currency)), ("total", total));
        else h.T("categories.left", "left", PlanText.Whole(h, left, b.Currency));
    }

    private Menu MenuOf(Category c)
    {
        var id = c.Id.ToString("D");
        var view = MenuItem.Link("categories.view_bookings", BookingsAddress.Href("/bookings", new BookingsQuery(null, null, null, null, null, [c.Id, .. Below(c).Select(x => x.Id)], null, null, null, false, false, true, true, false, null, false)), Ic.List);
        if (!write) return new Menu("common.more_choices", view) { IconName = "more-vertical" };
        var archived = c.ArchivedAt is not null;
        return new Menu("common.more_choices",
            MenuItem.Link("common.edit", $"/categories/{id}/edit", Ic.Edit),
            MenuItem.Link("category.add_child", "/categories/new?parent=" + id, Ic.Plus),
            view,
            MenuItem.Link("category.merge", $"/categories/{id}/merge", Ic.List),
            MenuItem.Post("category.up", "/categories", Sym.Up, false, ("do", "move"), ("id", id), ("direction", "up")),
            MenuItem.Post("category.down", "/categories", Ic.Down, false, ("do", "move"), ("id", id), ("direction", "down")),
            MenuItem.Post(archived ? "category.unarchive" : "category.archive", "/categories", Ic.Inbox, false, ("do", "archive"), ("id", id), ("archived", archived ? "0" : "1")),
            MenuItem.Link("common.delete", $"/categories/{id}/delete", Ic.Trash, true)) { IconName = "more-vertical" };
    }

    private void Archived(ref Html h)
    {
        var gone = all.Where(x => x.ArchivedAt is not null).OrderBy(x => x.Name).ToList();
        if (gone.Count == 0) return;
        h.Open(Tag.Details); h.Class("card"u8); h.Class("kg-archive"u8);
        h.Open(Tag.Summary); Icon.Write(ref h, Ic.Right);
        h.Open(Tag.Span); h.Class("kg-name"u8); h.Open(Tag.B); h.T("categories.archived"); h.Close(Tag.B); h.Open(Tag.Span); SubNumber(ref h, "categories.count", gone.Count); h.Close(Tag.Span); h.Close(Tag.Span);
        h.Close(Tag.Summary);
        h.Open(Tag.Ul); h.Class("kg-subs"u8);
        foreach (var c in gone)
        {
            h.Open(Tag.Li);
            Mark(ref h, c);
            h.Open(Tag.Span); h.Class("kg-name"u8);
            h.Open(Tag.B); h.Open(Tag.A); h.Set(Attr.Href, "/categories/" + c.Id.ToString("D")); h.Text(c.Name); h.Close(Tag.A); h.Close(Tag.B);
            h.Open(Tag.Span); SubNumber(ref h, "categories.bookings", c.Bookings); h.Close(Tag.Span);
            h.Close(Tag.Span);
            MenuOf(c).Write(ref h);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        h.Close(Tag.Details);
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
        page.Title("tidy.title");
        var close = new LinkButton("/categories", _rows.Count == 0 ? "common.close" : "common.cancel", ButtonKind.Quiet) { IconName = Ic.X };
        if (_rows.Count == 0) { page.AddDialog(new DialogCard("tidy.title", "/categories", [new EmptyState(Ic.Check, "tidy.none")], [], [close])); return; }
        page.AddDialog(new DialogCard("tidy.title", "/categories",
            [new El(Tag.P, new T("tidy.text")), new Form("/categories/tidy", new Card(null, new El(Tag.Div, [.. _rows.Select(x => (IComponent)new TidyRowCheck(x))]).Class("stack"))) { Id = "dialog-form" }], [],
            [close, new Button("tidy.merge", ButtonKind.Primary) { IconName = Ic.Check, FormId = "dialog-form" }]));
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
    public static DialogCard Dialog(string titleKey, string action, FormState state, Category? c, IReadOnlyList<ChoiceCategory> all, Guid? parent, string back)
    {
        const string id = "dialog-form";
        return new DialogCard(titleKey, back,
            [new Form(action, new FormGrid(
                new FormControl("name", "category.name", state, maxLength: 100, start: c?.Name ?? "").Required().Autofocus(),
                new PickField("parentId", "category.parent", state, CategoryLook.Parents(all, c?.Id)) { Start = c?.ParentId?.ToString() ?? parent?.ToString() ?? "", NoneKey = "category.root", NoneIcon = Ic.Folder },
                new Muted("category.color_hint"),
                new MarkChoice(state, CategoryDefaults.Marks, c?.Color?.ToString(CultureInfo.InvariantCulture) ?? "", c?.Icon ?? ""))) { Id = id }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'l');
    }

    public static CategoryInput Read(FormData f, bool? archived) => new(f.Get("name"), Guid.TryParse(f.Get("parentId"), out var p) ? p : null, int.TryParse(f.Get("color"), out var c) ? c : null, f.Get("icon"), archived);
}

/// <summary>The rows of every category picker, written anew: what <c>PickField.js</c> asks for after a category was added or changed over the window it stands in.</summary>
[Page(Picks.CategorySource, FinanzenHost.Perm.Write)]
public sealed class CategoryPickPage(ReadBookingChoices choices) : Page
{
    private BookingChoices _choices = new([], [], [], []);

    public override async ValueTask Load(PageContext c)
    {
        var all = await c.Run(choices, new ChoiceQuery());
        if (!all.Ok) { c.Fail(all.Error!); return; }
        _choices = all.Value;
    }

    public override void Define(PageBody page) => page.Title("categories.title").Back("/categories").Add(new PickList("category", Picks.Categories(_choices.Categories)));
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
        // a picker the window was opened from reads the new one from the address (PickField.js)
        return made.Ok ? PageResult.Redirect("/categories?made=" + made.Value.Id.ToString("D"), "category.added") : PageResult.From(made.Error!);
    }

    public override void Define(PageBody page) => page.Title("category.new").AddDialog(CategoryForm.Dialog("category.new", "/categories/new", Form, null, _choices.Categories, _parent, "/categories"));
}

/// <summary>
/// One category with everything under it, to read: what it took this month and in a usual one, its twelve months, its subcategories and its latest bookings. "Bearbeiten" opens the form as a window (<see cref="CategoryEditPage"/>).
/// </summary>
[Page("/categories/{id:guid}", FinanzenHost.Perm.Read)]
[Budget(Calls = 4, Trips = 12)]    // the months are read on their own connections (the report currency, the cells, the rates)
public sealed class CategoryPage(ReadCategories read, ReadThingMonths months, ReadBookings bookings) : Page
{
    private Category _category = null!;
    private Dictionary<Guid, Category> _all = [];
    private Guid[] _tree = [];
    private ThingMonths _months = null!;
    private BookingsView _bookings = null!;
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, default);
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _all = r.Value.Items.ToDictionary(x => x.Id);
        if (c.RouteGuid("id") is not { } id || !_all.TryGetValue(id, out var found)) { c.Fail(Error.NotFound()); return; }
        _category = found;
        _tree = Tree(id);
        var m = await c.Run(months, new ThingAsk(Categories: _tree));
        var b = await c.Run(bookings, ThingParts.Latest(null, _tree));
        if (!m.Ok || !b.Ok) { c.Fail((m.Error ?? b.Error)!); return; }
        (_months, _bookings) = (m.Value, b.Value);
    }

    private Guid[] Tree(Guid id) => [id, .. _all.Values.Where(x => x.ParentId == id).SelectMany(x => Tree(x.Id))];

    private Category? Parent(Category c) => c.ParentId is { } p ? _all.GetValueOrDefault(p) : null;

    private int Colour(Category c) => c.Color ?? (Parent(c) is { } up ? Colour(up) : 0);

    private Avatar Sign(Category c)
    {
        var icon = c.Icon;
        for (var up = Parent(c); icon is null && up is not null; up = Parent(up)) icon = up.Icon;
        return new Avatar(c.Name) { IconName = icon is not null && IconSprite.Has(icon) ? icon : Sym.Tag, Cat = Colour(c) };
    }

    public override void Define(PageBody page)
    {
        var here = "/categories/" + _category.Id.ToString("D");
        page.TitleOf(_category.Name).Back("/categories").HeadUnseen();
        IComponent under = Parent(_category) is { } up ? new Link("/categories/" + up.Id.ToString("D"), new Text(up.Name)) : new T("category.root");
        page.Add(new ResultScreen(new ResultHead(Sign(_category), _category.Name, under, ThingParts.Figures(_months)),
            [.. ThingParts.Course(_months, Colour(_category)), .. Below()], [ThingParts.Bookings(_bookings, new BookingsQuery(CategoryIds: _tree))]));
        if (_write) page.Add(new ActionBar(null, null, [
            new LinkButton(here + "/edit", "common.edit", ButtonKind.Primary) { IconName = Ic.Edit, Dialog = true },
            new LinkButton("/categories/new?parent=" + _category.Id.ToString("D"), "category.add_child", ButtonKind.Quiet) { IconName = Ic.Plus, Dialog = true },
            new LinkButton(here + "/merge", "category.merge", ButtonKind.Quiet) { IconName = Sym.Arrows, Dialog = true },
            new LinkButton(here + "/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash, Dialog = true }]) { Pill = true });
    }

    /// <summary>The categories right under it, each with everything under itself over the twelve months, the largest first.</summary>
    private IComponent[] Below()
    {
        decimal Took(Category c) { var tree = Tree(c.Id); return _months.Parts.Where(p => tree.Contains(p.Category)).Sum(p => _months.Incoming ? p.Income : p.Spending); }
        var under = _all.Values.Where(x => x.ParentId == _category.Id && x.ArchivedAt is null).Select(x => (Category: x, Sum: Took(x))).OrderByDescending(x => x.Sum).ThenBy(x => x.Category.Sort).ToList();
        if (under.Count == 0) return [];
        Piece Sum(decimal sum) => new((ref Html h) => h.Text(PlanText.Whole(h, sum, _months.Currency)));
        List<ResultRow> rows = [.. under.Select(x => new ResultRow(Sign(x.Category), new Text(x.Category.Name), null, Sum(x.Sum), "/categories/" + x.Category.Id.ToString("D")))];
        // what lies on the category itself, so the rows make up its year
        var own = _months.Parts.Where(p => p.Category == _category.Id).Sum(p => _months.Incoming ? p.Income : p.Spending);
        if (own != 0) rows.Add(new ResultRow(Sign(_category), new T("category.itself"), null, Sum(own), null));
        return [new ResultPart("category.below", new ResultRows(rows)) { Bare = true, Right = new T("thing.year") }];
    }
}

/// <summary>The form of one category as a window (<c>/categories/{id}/edit</c>), also over the window a category is chosen in.</summary>
[Page("/categories/{id:guid}/edit", FinanzenHost.Perm.Write)]
public sealed class CategoryEditPage(ReadCategories read, ReadBookingChoices choices, UpdateCategory update) : Page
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
        var done = await c.Run(update, new CategoryUpdate(id, CategoryForm.Read(form, null)));
        return done.Ok ? PageResult.Redirect("/categories/" + id, "category.saved") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("category.edit").AddDialog(CategoryForm.Dialog("category.edit", $"/categories/{_category.Id}/edit", Form, _category, _choices.Categories, null, "/categories/" + _category.Id));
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
        page.Title("category.merge_title").AddDialog(PickWindow.Category("category.merge_title", $"/categories/{_category.Id}/merge", "/categories", "target", [.. _choices.Categories.Where(x => x.Id != _category.Id)], [],
            recent: [.. _choices.Recent.Where(x => x != _category.Id)], canAdd: false, top: new El(Tag.Div, new Say("category.merge_into", ("name", _category.Name)), PickWindow.Always("category.merge_archive")).Class("stack")));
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
