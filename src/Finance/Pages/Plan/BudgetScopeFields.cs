using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Budgets;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// "Kategorien" and "Konten" of a budget, the same field in its window, on the pages of its scope and for several budgets at once. Nothing chosen: all spending, all accounts. A category is stored with or without its
/// subcategories; the field shows a category that counts its subcategories with all of them ticked, and reads that back as the one category. What was not touched is written back as it was stored.
/// </summary>
internal static class BudgetScopeFields
{
    public const string Categories = "categories", Accounts = "accounts";

    /// <summary>The categories the field offers: those in use and the ones the budget names, archived or not (a save must not drop one).</summary>
    public static List<ChoiceCategory> Offered(IReadOnlyList<ChoiceCategory> all, IReadOnlyList<ScopeCategory> has)
    {
        var kept = has.Select(c => c.Id).ToHashSet();
        return [.. all.Where(c => !c.Archived || kept.Contains(c.Id)).Select(c => c with { Archived = false })];
    }

    /// <summary>The accounts the field offers: those in use and the ones the budget names already.</summary>
    public static List<ChoiceName> Offered(IReadOnlyList<ChoiceName> all, IReadOnlyCollection<Guid> has) =>
        [.. all.Where(a => has.Contains(a.Id) || !(a.Extra ?? "").EndsWith(":hidden", StringComparison.Ordinal))];

    public static IComponent CategoryField(FormState state, IReadOnlyList<ChoiceCategory> all, IReadOnlyList<ScopeCategory> has)
    {
        var offered = Offered(all, has);
        return new PickManyField(Categories, "budget.scope.categories", state, Picks.Categories(offered)) { Start = [.. Ticks(offered, has).Select(x => x.ToString())], NoneKey = "budget.category_all", NewHref = "/categories/new", NewKey = "category.new", Source = Picks.CategoriesSource };
    }

    /// <param name="chosen">What is ticked before anything was sent.</param>
    /// <param name="has">What the budget names already: offered even when it is not in use.</param>
    public static IComponent AccountField(FormState state, IReadOnlyList<ChoiceName> all, IReadOnlyCollection<Guid> chosen, IReadOnlyCollection<Guid> has, Finance.Banks.BankPictures pictures) => new Piece((ref Html h) =>
        new PickManyField(Accounts, "budget.scope.accounts", state, Picks.Accounts(in h, Offered(all, has), has.ToHashSet(), pictures: pictures)) { Start = [.. chosen.Select(x => x.ToString())], NoneKey = "accounts.all_chosen" }.Write(ref h));

    /// <summary>The accounts that were sent. One that the field did not offer (another person's, or one not in use) is refused.</summary>
    public static Guid[] ReadAccounts(FormData form, IReadOnlyList<ChoiceName> all, IReadOnlyCollection<Guid> has, List<(string Field, string Code)> wrong) =>
        Posted(form, Accounts, Offered(all, has).Select(a => a.Id).ToHashSet(), wrong);

    public static IReadOnlyList<ScopeCategory> ReadCategories(FormData form, IReadOnlyList<ChoiceCategory> all, IReadOnlyList<ScopeCategory> has, List<(string Field, string Code)> wrong)
    {
        var offered = Offered(all, has);
        var posted = Posted(form, Categories, offered.Select(c => c.Id).ToHashSet(), wrong).ToHashSet();
        var (roots, under) = Tree(offered);
        var before = Ticks(offered, has).ToHashSet();
        var result = new List<ScopeCategory>();
        IEnumerable<Guid> Under(Guid id) => under[id].SelectMany(k => Under(k).Prepend(k));
        bool Full(Guid id) => posted.Contains(id) && under[id].All(Full);
        void Visit(Guid id)
        {
            var stored = has.FirstOrDefault(c => c.Id == id);
            if (posted.Contains(id))
            {
                // all of it is ticked: the one category says it; a row without subcategories of its own keeps its way of counting
                if (Full(id)) { result.Add(new(id, under[id].Any() || (stored?.IncludeChildren ?? true))); return; }
                // only some of it: the category itself counts only where it was stored to count alone
                if (stored is { IncludeChildren: false }) result.Add(stored);
                else if (!under[id].Any(posted.Contains)) result.Add(new(id, true));      // without script a category is ticked by itself
            }
            foreach (var k in under[id]) Visit(k);
        }
        foreach (var root in roots)
        {
            var whole = Under(root).Prepend(root).ToList();
            if (whole.All(x => posted.Contains(x) == before.Contains(x))) result.AddRange(has.Where(c => whole.Contains(c.Id)));
            else Visit(root);
        }
        return result;
    }

    /// <summary>The boxes that are ticked for what is stored: each category, all under one that counts its subcategories, and what stands over a ticked one (the box of a row that holds others is sent while one of them is ticked).</summary>
    private static HashSet<Guid> Ticks(IReadOnlyList<ChoiceCategory> offered, IReadOnlyList<ScopeCategory> has)
    {
        var byId = offered.ToDictionary(c => c.Id);
        var (_, under) = Tree(offered);
        var ticks = new HashSet<Guid>();
        void All(Guid id) { ticks.Add(id); foreach (var k in under[id]) All(k); }
        foreach (var c in has.Where(c => byId.ContainsKey(c.Id)))
        {
            if (c.IncludeChildren) All(c.Id); else ticks.Add(c.Id);
            for (var (at, deep) = (byId[c.Id], 0); deep < 16 && at.ParentId is { } p && byId.TryGetValue(p, out var up); (at, deep) = (up, deep + 1)) ticks.Add(p);
        }
        return ticks;
    }

    private static (IEnumerable<Guid> Roots, ILookup<Guid, Guid> Under) Tree(IReadOnlyList<ChoiceCategory> offered)
    {
        var known = offered.Select(c => c.Id).ToHashSet();
        bool Stands(ChoiceCategory c) => c.ParentId is { } p && known.Contains(p);
        return (offered.Where(c => !Stands(c)).Select(c => c.Id), offered.Where(Stands).ToLookup(c => c.ParentId!.Value, c => c.Id));
    }

    private static Guid[] Posted(FormData form, string name, IReadOnlySet<Guid> offered, List<(string Field, string Code)> wrong)
    {
        var ids = new List<Guid>();
        foreach (var text in form.GetAll(name).Where(t => t.Length > 0))
        {
            if (Guid.TryParse(text, out var id) && offered.Contains(id)) ids.Add(id);
            else { wrong.Add((name, Validator.NotValid)); break; }
        }
        return [.. ids.Distinct()];
    }
}
