using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Base.Ui;
using Finance.Contracts;
using Finance.Expected;
using Finance.Hints;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Planung › Verträge as the accepted draft "Verträge A" draws it (PAGES.md): at the right of a computer (on top of a phone) the fixed costs, at the left what needs the person, then the search, the order, the filters and the list in groups,
/// the income and the folded ended ones. Everything is in the address and works without script; with script (<c>ContractsPage.js</c>) it changes in place. Every figure is a figure of the services.
/// </summary>
internal sealed class ContractsScreen(ContractsView view, ContractsQuery query, bool allNeeds, bool write, DateOnly today) : IComponent
{
    public const int NeedsShown = 2;

    private readonly Dictionary<Guid, ContractRow> _rows = view.Page.All.ToDictionary(c => c.Id);
    private IReadOnlyDictionary<Guid, ContractCategory> Categories => view.Page.Categories;

    public void Write(ref Html h)
    {
        h.Use("p/BudgetPages.css");      // the heights of the columns
        h.Use(ContractWords.Css);
        h.Use("p/ContractsPage.js");
        h.Use("c/DialogHost.js");
        h.Open(Tag.Div); h.Class("vt"u8); h.Set(Swap.PartAttr, "vt");
        h.Open(Tag.Div); h.Class("vt-grid"u8);
        h.Open(Tag.Div); h.Class("vt-side"u8);
        if (view.FixedCosts.Count > 0) Costs(ref h);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("vt-main"u8);
        if (write) Needs(ref h);
        List(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    // ---- what needs the person

    /// <summary>What names an answered hint in an address without saying anything about it: the first 16 hex digits of its key's hash.</summary>
    internal static string Token(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];

    private void Needs(ref Html h)
    {
        var hints = view.Hints.Where(x => Shows(x.Key)).ToList();
        if (hints.Count == 0) return;
        var all = allNeeds || hints.Count <= NeedsShown;
        h.Open(Tag.Section); h.Class("vt-grp"u8); h.Class("vt-needs"u8);
        h.Open(Tag.Header);
        h.Open(Tag.H2); h.Class("vt-ct"u8); h.T("contracts.needs"); h.Open(Tag.Span); h.Class("vt-count"u8); h.Number(hints.Count); h.Close(Tag.Span); h.Close(Tag.H2);
        if (hints.Count > NeedsShown)
        {
            h.Open(Tag.A); h.Class("btn"u8); h.Class("sm"u8); h.Class("ghost"u8); h.Set(Attr.Data("vt"), "1"); h.Set(Attr.Href, ContractsAddress.Href(query, !allNeeds));
            h.T(allNeeds ? "contracts.needs_less" : "contracts.needs_all");
            Icon.WriteSmall(ref h, allNeeds ? Ic.Up : Ic.Down);
            h.Close(Tag.A);
        }
        h.Close(Tag.Header);
        h.Open(Tag.Ul); h.Class("vt-tray"u8);
        foreach (var hint in all ? hints : hints.Take(NeedsShown)) { h.Open(Tag.Li); h.Class("vt-hint"u8); Line(ref h, hint); h.Close(Tag.Li); }
        h.Close(Tag.Ul);
        h.Close(Tag.Section);
    }

    private bool Shows(string key) => Read(key) is not null;

    private sealed record Say(string Icon, int Colour, string Title, Draw Sub, HintKey Yes, HintKey No, string Href)
    {
        /// <summary>The other name, of the question whether two contracts are one.</summary>
        public string Old { get; init; } = "";
    }

    private delegate void Draw(ref Html h);

    private Say? Read(string key)
    {
        var here = ContractsAddress.Href(query, allNeeds);
        if (ContractHints.Proposal(key) is { } p)
        {
            var found = view.Proposals.FirstOrDefault(x => x.ProviderKey == p.ProviderKey && x.Currency == p.Currency && x.Direction == p.Direction && x.Cycle == p.Cycle && x.Interval == p.Interval);
            if (found is null) return null;
            var view_ = "/contracts/proposal/view?" + ProposalList.Query(found);
            return new("tag", found.CategoryId is { } id && Categories.TryGetValue(id, out var cat) && cat.Color is { } c ? c % 10 : (found.ProviderKey.Length % 10), found.Name,
                (ref Html w) => { w.T("contracts.hint.new", ("amount", ContractWords.Money(w, PlanText.Num(found.Amount), found.Currency)), ("cycle", ContractWords.Rhythm(w, found.Cycle, found.Interval))); },
                new HintKey("contract.proposal_yes", Ic.Plus, Href: view_), new HintKey("contracts.hint.no_contract", Ic.X, here, [("do", "answer"), ("key", key)]), view_);
        }
        var parts = key.Split(':');
        if (parts is ["rename", var from_, var into] && Guid.TryParse(from_, out var oldId) && Guid.TryParse(into, out var newId) && _rows.TryGetValue(oldId, out var older) && _rows.TryGetValue(newId, out var newer))
            return new("link", 4, newer.Name, (ref Html w) => w.T("contracts.hint.renamed_sub"),
                new HintKey("contracts.hint.merge", Ic.Check, Href: "/contracts/merge?survivor=" + newer.Id.ToString("D") + "&absorbed=" + older.Id.ToString("D")),
                new HintKey("contracts.hint.two", Ic.X, here, [("do", "answer"), ("key", key)]), "/contracts/" + newer.Id.ToString("D")) { Old = older.Name };
        if (parts is ["price", var change] && Guid.TryParse(change, out var changeId) && view.PriceChanges.FirstOrDefault(x => x.Id == changeId) is { } price)
        {
            var (from, to) = (PlanText.Num(price.OldAmount), PlanText.Num(price.NewAmount));
            return new("up", 5, price.ContractName,
                (ref Html w) => { w.T("contracts.hint.price_sub", ("to", ContractWords.Money(w, to, price.Currency)), ("from", ContractWords.Money(w, from, price.Currency)), ("month", BudgetPieces.Month(w, price.DetectedOn))); },
                new HintKey("contracts.hint.right", Ic.Check, here, [("do", "price_confirm"), ("id", price.Id.ToString("D"))]), new HintKey("contracts.hint.wrong", Ic.X, here, [("do", "price_ignore"), ("id", price.Id.ToString("D"))]), "/contracts/" + price.ContractId.ToString("D"));
        }
        if (parts is not ["contract", var idText, _, var kind] || !Guid.TryParse(idText, out var contract) || !_rows.TryGetValue(contract, out var row)) return null;
        var href = "/contracts/" + row.Id.ToString("D");
        if (kind == "deadline" && row.CancelBy is { } by)
        {
            var days = by.DayNumber - today.DayNumber;
            return new("calendar", 5, row.Name, (ref Html w) =>
            {
                w.Open(Tag.B); w.Class("vt-warn"u8); w.T(days == 1 ? "contracts.hint.day_left" : "contracts.hint.days_left", "n", days.ToString(CultureInfo.InvariantCulture)); w.Close(Tag.B);
                var end = ContractTerm.SuggestedEnd(row.MinTermEndsOn, row.NoticeValue, row.NoticeUnit, row.AutoRenews, row.Cycle, row.Interval, row.DueAnchor, today, today);
                if (ContractFigures.NextEnd(end, row.AutoRenews, row.Cycle, row.Interval) is { } later) { w.Text(", "); w.T("contracts.hint.else_until", "month", BudgetPieces.Month(w, later) + " " + later.Year.ToString(CultureInfo.InvariantCulture)); }
            }, new HintKey("contracts.hint.cancelled", Ic.Check, here, [("do", "cancel"), ("id", row.Id.ToString("D"))]), new HintKey("contracts.hint.goes_on", Ic.Repeat, here, [("do", "answer"), ("key", key)]), href);
        }
        if (kind == "missing" && row.StoppedSince is { } since)
            return new("clock", 5, row.Name, (ref Html w) => w.T("contracts.hint.stopped_sub", ("month", ContractWords.Month(w, since, today)), ("amount", ContractWords.Money(w, PlanText.Num(row.Amount), row.Currency)), ("cycle", ContractWords.Rhythm(w, row.Cycle, row.Interval))),
                new HintKey("contracts.hint.ended", Ic.Check, here, [("do", "stop"), ("id", row.Id.ToString("D"))]), new HintKey("contracts.hint.still_comes", Ic.Clock, here, [("do", "answer"), ("key", key)]), href);
        if (kind == "missing")
            return new("clock", 5, row.Name, (ref Html w) =>
            {
                var amount = ContractWords.Money(w, PlanText.Num(row.Amount), row.Currency);
                if (row.Cycle == "weekly") w.T("contracts.hint.missing_week", ("amount", amount), ("cycle", ContractWords.Rhythm(w, row.Cycle, row.Interval)));
                else w.T("contracts.hint.missing_day", ("amount", amount), ("day", row.DueAnchor.Day.ToString(CultureInfo.InvariantCulture)));
            }, new HintKey("contracts.hint.ended", Ic.Check, here, [("do", "end"), ("id", row.Id.ToString("D"))]), new HintKey("contracts.hint.still_comes", Ic.Clock, here, [("do", "answer"), ("key", key)]), href);
        return null;
    }

    private void Line(ref Html h, Finance.Hints.Hint hint)
    {
        var say = Read(hint.Key)!;
        var title = hint.Code switch
        {
            "hint.contract.deadline" => "contracts.hint.cancel_q",
            "hint.contract.missing" => "contracts.hint.missing_t",
            "hint.contract.stopped" => "contracts.hint.stopped_t",
            "hint.contract.price" => "contracts.hint.dearer",
            "hint.contract.price_down" => "contracts.hint.cheaper",
            _ => null,
        };
        h.Open(Tag.A); h.Class("vt-what"u8); h.Set(Attr.Href, say.Href);
        new Avatar(say.Title) { IconName = say.Icon, Cat = say.Colour }.Write(ref h);
        h.Open(Tag.Span); h.Class("vt-g"u8);
        h.Open(Tag.Span); h.Class("vt-rn"u8); if (hint.Code == "hint.contract.renamed") h.T("contracts.hint.renamed_t", ("old", say.Old), ("new", say.Title)); else if (title is null) h.Text(say.Title); else h.T(title, "name", say.Title); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("vt-rm"u8); say.Sub(ref h); h.Close(Tag.Span);
        h.Close(Tag.Span);
        h.Close(Tag.A);
        new HintAnswerKeys(say.Yes, say.No).Write(ref h);
    }

    // ---- the fixed costs

    private void Costs(ref Html h)
    {
        h.Open(Tag.Section); h.Class("vt-grp"u8);
        h.Open(Tag.Header); h.Open(Tag.H2); h.Class("vt-ct"u8); h.T("contract.numbers"); h.Close(Tag.H2); h.Close(Tag.Header);
        foreach (var f in view.FixedCosts) Box(ref h, f);
        h.Close(Tag.Section);
    }

    private void Box(ref Html h, FixedCosts f)
    {
        var cur = f.Currency;
        var (average, year) = (PlanText.Num(f.PerMonth), PlanText.Num(f.PerYear));
        var next = f.Ahead[0];
        var months = new List<FixedCostMonth> { f.ThisMonth };
        months.AddRange(f.Ahead.Take(FixedCostPlan.Months - 1));
        h.Open(Tag.Div); h.Class("vt-box"u8);
        h.Open(Tag.Div); h.Class("vt-z"u8);
        h.Open(Tag.Div); h.Class("vt-big"u8);
        h.Open(Tag.Span); h.T("contracts.average"); h.Close(Tag.Span);
        h.Open(Tag.B); h.Text(ContractWords.Money(h, average, cur)); h.Close(Tag.B);
        h.Open(Tag.Small); h.T(f.Contracts == 1 ? "contracts.year_one" : "contracts.year_many", ("amount", ContractWords.Money(h, year, cur)), ("n", f.Contracts.ToString(CultureInfo.InvariantCulture))); h.Close(Tag.Small);
        h.Close(Tag.Div);
        var open = PlanText.Num(f.ThisMonth.Open);
        Pair(ref h, BudgetPieces.Month(h, f.ThisMonth.Month), ContractWords.Money(h, PlanText.Num(f.ThisMonth.Amount), cur),
            open > 0 ? h.Plain("contracts.open").Replace("{amount}", ContractWords.Money(h, open, cur), StringComparison.Ordinal) : h.Plain("contracts.all_paid"));
        var over = PlanText.Num(next.Amount) - average;
        Pair(ref h, BudgetPieces.Month(h, next.Month), ContractWords.Money(h, PlanText.Num(next.Amount), cur),
            Math.Abs(over) < 1 ? h.Plain("contracts.as_average") : h.Plain(over > 0 ? "contracts.over_average" : "contracts.under_average").Replace("{amount}", PlanText.Whole(h, Math.Abs(over), cur), StringComparison.Ordinal));
        h.Close(Tag.Div);
        Columns(ref h, months, average, cur);
        Shares(ref h, cur);
        h.Close(Tag.Div);
    }

    private static void Pair(ref Html h, string name, string value, string under)
    {
        h.Open(Tag.Div);
        h.Open(Tag.Span); h.Text(name); h.Close(Tag.Span);
        h.Open(Tag.B); h.Text(value); h.Close(Tag.B);
        h.Open(Tag.Small); h.Text(under); h.Close(Tag.Small);
        h.Close(Tag.Div);
    }

    private static void Columns(ref Html h, List<FixedCostMonth> months, decimal average, string currency)
    {
        var top = months.Max(m => PlanText.Num(m.Amount)) * 1.04m;
        h.Open(Tag.Div); h.Class("vt-year"u8);
        h.Open(Tag.P); h.Class("vt-says"u8); h.Set(Attr.AriaLive, "polite");
        h.Open(Tag.Span); h.T("contracts.next_year"); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Open(Tag.I); h.Close(Tag.I); h.T("contracts.average_short"); h.Close(Tag.Span);
        h.Close(Tag.P);
        h.Open(Tag.Div); h.Class("vt-cols"u8);
        foreach (var m in months)
        {
            var amount = PlanText.Num(m.Amount);
            var label = BudgetPieces.Month(h, m.Month) + " " + m.Month.Year.ToString(CultureInfo.InvariantCulture);
            h.Open(Tag.A); h.Class("vt-col"u8); if (amount > average + 1) h.Class("vt-dear"u8);
            h.Set(Attr.Href, "/contracts/month?m=" + m.Month.ToString("yyyy-MM", CultureInfo.InvariantCulture) + "&c=" + currency); h.Flag(Attr.DataDialog);
            h.Set(Attr.Data("name"), label); h.Set(Attr.Data("value"), ContractWords.Money(h, amount, currency));
            h.Set(Attr.AriaLabel, label + ": " + ContractWords.Money(h, amount, currency));
            h.Open(Tag.Span); h.Open(Tag.I); h.Class(BudgetPieces.Height(amount, top)); h.Close(Tag.I); h.Close(Tag.Span);
            var month = BudgetPieces.Month(h, m.Month);
            h.Open(Tag.Small); h.Text(month.Length > 3 ? month[..3] : month); h.Close(Tag.Small);
            h.Close(Tag.A);
        }
        if (top > 0 && average > 0) { h.Open(Tag.Div); h.Class("vt-scale"u8); h.Open(Tag.Span); h.Class(BudgetPieces.Bottom(average, top)); h.Close(Tag.Span); h.Close(Tag.Div); }
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    private void Shares(ref Html h, string currency)
    {
        var shares = ContractFigures.Shares(view.Page.All, Categories).Where(s => s.Currency == currency).ToList();
        if (shares.Count == 0) return;
        var chosen = query.CategoryIds?.Split(',') ?? [];
        h.Open(Tag.Div); h.Class("vt-cats"u8);
        h.Open(Tag.H3); h.T("contracts.by_category"); h.Close(Tag.H3);
        h.Open(Tag.Ul);
        foreach (var s in shares)
        {
            var cat = s.Category is { } id && Categories.TryGetValue(id, out var found) ? found : null;
            var colour = cat?.Color ?? (s.Category is { } g ? (g.GetHashCode() & 0x7fffffff) % 10 : 9);
            var pressed = s.Category is { } pick && chosen.Contains(pick.ToString("D"));
            h.Open(Tag.Li);
            if (s.Category is { } key)
            {
                h.Open(Tag.A); h.Class("vt-cat"u8); h.Class("cat-" + (colour % 10).ToString(CultureInfo.InvariantCulture)); h.Set(Attr.Data("vt"), "1");
                if (pressed) h.Set(Attr.Of("aria-current"), "true");
                h.Set(Attr.Href, ContractsAddress.Href(query with { CategoryIds = pressed ? null : key.ToString("D") }, allNeeds));
            }
            // no category is grey, a colour none of them has
            else { h.Open(Tag.Span); h.Class("vt-cat"u8); h.Class("vt-nocat"u8); }
            h.Open(Tag.I); h.Close(Tag.I);
            h.Open(Tag.Span); if (cat is not null) h.Text(cat.Name); else h.T("contracts.group.category.none"); h.Close(Tag.Span);
            h.Open(Tag.B); h.Text(ContractWords.Money(h, s.PerMonth, currency)); h.Close(Tag.B);
            h.Close(s.Category is null ? Tag.Span : Tag.A);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        h.Close(Tag.Div);
    }

    // ---- the list

    private void List(ref Html h)
    {
        h.Open(Tag.Div); h.Class("vt-list"u8);
        Filters(ref h);
        var ended = view.Items.Where(c => c.Ended).OrderByDescending(c => c.EndsOn).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var running = view.Items.Where(c => !c.Ended).ToList();
        // payments stopped: a group of its own at the end of the running ones, in no sum; by due day those with no payment ahead stand there too
        var quiet = running.Where(c => c.StoppedSince is not null || c.NextDay is null && query.Group is null or ContractGroups.Due).OrderBy(c => c.StoppedSince ?? DateOnly.MaxValue).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var income = running.Where(c => c.Direction == "income" && !quiet.Contains(c)).ToList();
        var out_ = running.Where(c => c.Direction != "income" && !quiet.Contains(c)).ToList();
        if (running.Count > 0)
        {
            ColumnHead(ref h);
            foreach (var g in Groups(h, out_)) Group(ref h, g.Title, g.Right, g.Items);
            if (income.Count > 0) Group(ref h, h.Plain("contracts.income"), IncomeSum(h, income), income);
            if (quiet.Count > 0) Group(ref h, h.Plain("contracts.group.due.none"), null, quiet);
        }
        if (ended.Count > 0)
        {
            h.Open(Tag.Details); h.Class("vt-ended"u8); if (query.State == "ended" || query.Q is not null) h.Flag(Attr.Open);
            h.Open(Tag.Summary); Icon.WriteSmall(ref h, Ic.Right); h.Open(Tag.Span); h.Class("vt-ct"u8); h.T("contracts.state.ended"); h.Close(Tag.Span); h.Open(Tag.Span); h.Class("vt-count"u8); h.Number(ended.Count); h.Close(Tag.Span); h.Close(Tag.Summary);
            Rows(ref h, ended);
            h.Close(Tag.Details);
        }
        if (view.Items.Count == 0 && view.Shared.Count == 0)
        {
            if (view.Page.All.Count == 0) new EmptyState(Ic.Clock, "contracts.empty.title", "contracts.empty.text", write ? "/contracts/new" : null, "contract.new").Write(ref h);
            else
            {
                h.Open(Tag.P); h.Class("vt-none"u8); h.T("contract.none_here");
                h.Text(" "); h.Open(Tag.A); h.Class("btn"u8); h.Class("sm"u8); h.Set(Attr.Data("vt"), "1"); h.Set(Attr.Href, ContractsAddress.Path); h.T("contracts.reset"); h.Close(Tag.A);
                h.Close(Tag.P);
            }
        }
        if (view.Shared.Count > 0) new SharedContracts(view.Shared).Write(ref h);
        h.Close(Tag.Div);
    }

    private readonly record struct Grouped(string Title, string? Right, IReadOnlyList<ContractRow> Items);

    private IEnumerable<Grouped> Groups(Html h, List<ContractRow> items)
    {
        var result = new List<Grouped>();
        if (items.Count == 0) return result;
        var byDay = items.OrderBy(c => c.NextDay ?? DateOnly.MaxValue).ThenByDescending(c => PlanText.Num(c.Amount)).ToList();
        if (query.Group is ContractGroups.Amount)
            return [new(h.Plain("contracts.sort.amount_head"), Average(h, items), [.. byDay.OrderByDescending(c => PlanText.Num(c.Amount))])];
        if (query.Group is ContractGroups.Year)
        {
            var costs = new List<string>();
            foreach (var s in ContractFigures.Average(items)) costs.Add(ContractWords.Money(h, s.PerMonth * 12m, s.Currency));
            return [new(h.Plain("contracts.sort.year_head"), h.Plain("contracts.group.a_year").Replace("{amount}", string.Join(" · ", costs), StringComparison.Ordinal), [.. byDay.OrderByDescending(ContractFigures.Yearly)])];
        }
        var kind = query.Group ?? ContractGroups.Due;
        var groups = view.Groups.Select(g => (g.Key, g.Name, Items: byDay.Where(c => g.Ids.Contains(c.Id)).ToList())).Where(g => g.Items.Count > 0);
        if (kind is ContractGroups.Category or ContractGroups.Account) groups = groups.OrderByDescending(g => ContractFigures.Average(g.Items).Sum(s => s.PerMonth));
        foreach (var g in groups)
        {
            var title = g.Name ?? Name(h, kind, g.Key);
            result.Add(new(title, Average(h, g.Items), g.Items));
        }
        return result;
    }

    private string Name(in Html h, string kind, string key)
    {
        if (kind == ContractGroups.Due)
        {
            var month = new DateOnly(today.Year, today.Month, 1);
            return key switch
            {
                "month" => h.Plain("contracts.group.due.month").Replace("{month}", BudgetPieces.Month(h, month), StringComparison.Ordinal),
                "next_month" => h.Plain("contracts.group.due.next_month").Replace("{month}", BudgetPieces.Month(h, month.AddMonths(1)), StringComparison.Ordinal),
                _ => h.Plain("contracts.group.due." + key),
            };
        }
        if (key == ContractGroups.None) return h.Plain("contracts.group." + kind + ".none");
        var p = key.Split(':');
        return ContractWords.Capital(ContractWords.Rhythm(h, p[0], int.Parse(p[1], CultureInfo.InvariantCulture)));
    }

    private static string Average(in Html h, IReadOnlyList<ContractRow> items)
    {
        var parts = new List<string>();
        foreach (var s in ContractFigures.Average(items)) parts.Add(PlanText.Whole(h, s.PerMonth, s.Currency));
        return h.Plain("contracts.average_group").Replace("{amount}", string.Join(" · ", parts), StringComparison.Ordinal);
    }

    private static string IncomeSum(in Html h, IReadOnlyList<ContractRow> items)
    {
        var parts = new List<string>();
        foreach (var s in ContractFigures.Average(items)) parts.Add(ContractWords.Plus(h, s.PerMonth, s.Currency));
        return h.Plain("contracts.group.a_month").Replace("{amount}", string.Join(" · ", parts), StringComparison.Ordinal);
    }

    private void Group(ref Html h, string title, string? right, IReadOnlyList<ContractRow> items)
    {
        h.Open(Tag.Section); h.Class("vt-grp"u8);
        h.Open(Tag.Header); h.Open(Tag.H2); h.Class("vt-ct"u8); h.Text(title); h.Close(Tag.H2); if (right is not null) { h.Open(Tag.Span); h.Text(right); h.Close(Tag.Span); } h.Close(Tag.Header);
        Rows(ref h, items);
        h.Close(Tag.Section);
    }

    private static void ColumnHead(ref Html h)
    {
        h.Open(Tag.Div); h.Class("vt-row"u8); h.Class("vt-colhead"u8); h.Set(Attr.AriaHidden, "true");
        h.Open(Tag.Span); h.Close(Tag.Span);
        Cell(ref h, "vt-g", "contracts.col.contract"); Cell(ref h, "vt-sp vt-mid", "contract.account"); Cell(ref h, "vt-sp vt-mid", "contract.cycle");
        Cell(ref h, "vt-sp vt-wide", "contract.next_payment"); Cell(ref h, "vt-sp vt-wide", "contract.cancel_until"); Cell(ref h, "vt-sp vt-far", "contracts.col.price"); Cell(ref h, "vt-sp vt-mid vt-right", "contracts.col.year"); Cell(ref h, "vt-num", "contract.amount");
        h.Close(Tag.Div);
    }

    private static void Cell(ref Html h, string classes, string key) { h.Open(Tag.Span); h.Class(classes); h.T(key); h.Close(Tag.Span); }

    private void Rows(ref Html h, IReadOnlyList<ContractRow> items)
    {
        h.Open(Tag.Ul); h.Class("vt-tray"u8); h.Class("vt-contracts"u8);
        foreach (var c in items) { h.Open(Tag.Li); Row(ref h, c); h.Close(Tag.Li); }
        h.Close(Tag.Ul);
    }

    private void Row(ref Html h, ContractRow c)
    {
        var income = c.Direction == "income";
        var account = c.AccountId is { } a && view.Page.Accounts.TryGetValue(a, out var found) ? found : null;
        var category = c.CategoryId is { } k && Categories.TryGetValue(k, out var cat) ? cat.Name : null;
        var rhythm = ContractWords.Rhythm(h, c.Cycle, c.Interval);
        var ends = c.EndsOn is { } e && (c.Ended || c.Cancelled) ? e : (DateOnly?)null;
        var endsText = c.StoppedSince is { } since ? h.Plain("contracts.since_nothing").Replace("{month}", ContractWords.Month(h, since, today), StringComparison.Ordinal)
            : ends is { } end ? h.Plain(c.Ended ? "contracts.ended_on" : "contracts.ends_on").Replace("{day}", ContractWords.Short(h, end, today), StringComparison.Ordinal)
            : c.Ended ? h.Plain("contract.ended") : null;
        var next = c.Ended ? (DateOnly?)null : c.NextDay;
        var by = c.Ended ? null : c.CancelBy;
        var soon = by is { } d && HintRules.DeadlineSoon(d, today);
        var amount = income ? ContractWords.Plus(h, PlanText.Num(c.Amount), c.Currency) : ContractWords.Money(h, PlanText.Num(c.Amount), c.Currency);
        var perYear = !income && !c.Ended && query.Group == ContractGroups.Year;

        h.Open(Tag.A); h.Class("vt-row"u8); h.SetUrl(Attr.Href, "/contracts/", c.Id);
        ContractWords.Sign(ref h, c, Categories);
        h.Open(Tag.Span); h.Class("vt-g"u8);
        h.Open(Tag.Span); h.Class("vt-rn"u8); h.Text(c.Name); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("vt-rm"u8); h.Class("vt-narrow"u8);
        if (endsText is not null) { h.Open(Tag.B); h.Text(endsText); h.Close(Tag.B); }
        else
        {
            var first = true;
            PlanText.Dot(ref h, ref first); h.Text(rhythm);
            if (account is not null) { PlanText.Dot(ref h, ref first); h.Text(account.Name); if (account.Institution.Length > 0) { PlanText.Dot(ref h, ref first); h.Text(account.Institution); } }
        }
        h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("vt-rm"u8); h.Class("vt-wide"u8);
        if (category is not null) h.Text(category); else h.T("contracts.group.category.none");
        h.Open(Tag.Span); h.Class("vt-mo"u8); h.Text(" · " + rhythm); h.Close(Tag.Span);
        h.Close(Tag.Span);
        h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("vt-sp vt-mid"); if (account is not null) { h.Text(account.Name); h.Open(Tag.Small); h.Text(account.Institution); h.Close(Tag.Small); } h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("vt-sp vt-mid"); h.Text(ContractWords.Capital(rhythm)); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("vt-sp vt-wide"); if (next is { } n) h.Text(ContractWords.Short(h, n, today)); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("vt-sp vt-wide");
        if (endsText is not null) { h.Open(Tag.B); h.Text(endsText); h.Close(Tag.B); }
        else if (by is { } day) { h.Open(Tag.Span); if (soon) h.Class("vt-warn"u8); h.Text(ContractWords.Short(h, day, today)); h.Close(Tag.Span); }
        h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("vt-sp vt-far");
        if (!c.Ended && c.StoppedSince is null && view.Page.Moves.TryGetValue(c.Id, out var move))
        {
            var diff = move.New - move.Old;
            h.Text((diff > 0 ? "+" : "-") + ContractWords.Money(h, Math.Abs(diff), c.Currency));
            h.Open(Tag.Small); h.T("contracts.since", "day", ContractWords.MonthYear(h, move.Since)); h.Close(Tag.Small);
        }
        h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("vt-sp vt-mid vt-right");
        if (!income && !c.Ended && c.StoppedSince is null)
        {
            if (!c.Cancelled) h.Text(ContractWords.Money(h, PlanText.Num(c.PerYear), c.Currency));
            else if (Left(c) is > 0 and var left) h.T("contracts.left", "amount", ContractWords.Money(h, left, c.Currency));
        }
        h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("vt-num"u8);
        h.Open(Tag.B); if (income) h.Class("vt-in"u8);
        if (perYear) { h.Open(Tag.Span); h.Class("vt-mo"u8); h.Text(ContractWords.Money(h, PlanText.Num(c.PerYear), c.Currency)); h.Close(Tag.Span); h.Open(Tag.Span); h.Class("vt-mid"u8); h.Text(amount); h.Close(Tag.Span); }
        else h.Text(amount);
        h.Close(Tag.B);
        h.Open(Tag.Span); h.Class("vt-rm"u8); h.Class("vt-narrow"u8);
        if (perYear) h.T("contracts.per_year_short");
        else if (next is { } m && endsText is null) h.Text(ContractWords.Short(h, m, today));
        else h.Text(rhythm);
        h.Close(Tag.Span);
        h.Close(Tag.Span);
        h.Close(Tag.A);
    }

    /// <summary>What a cancelled contract still costs before it ends, from the months ahead.</summary>
    private decimal Left(ContractRow c) => view.FixedCosts.Where(f => f.Currency == c.Currency).SelectMany(f => f.Ahead.Prepend(f.ThisMonth)).SelectMany(m => m.Items).Where(i => i.Contract == c.Id && !i.Paid).Sum(i => i.Amount);

    // ---- search, order and filters

    private void Filters(ref Html h)
    {
        var accounts = view.Page.All.Where(c => c.AccountId is { } id && view.Page.Accounts.ContainsKey(id)).Select(c => c.AccountId!.Value).Distinct()
            .Select(id => new Choice(id.ToString("D"), "", Text: view.Page.Accounts[id].Name + (view.Page.Accounts[id].Institution.Length > 0 ? " · " + view.Page.Accounts[id].Institution : ""))).OrderBy(c => c.Text).ToArray();
        var cats = view.Page.All.Where(c => c.CategoryId is { } id && Categories.ContainsKey(id)).Select(c => c.CategoryId!.Value).Distinct()
            .Select(id => Categories[id].Parent is { } up && Categories.ContainsKey(up) ? up : id).Distinct().Select(id => new Choice(id.ToString("D"), "", Text: Categories[id].Name)).OrderBy(c => c.Text).ToArray();
        var kinds = view.Page.All.Select(c => (c.Cycle, c.Interval)).Distinct().OrderByDescending(c => ContractCycle.PeriodsPerYear(c.Cycle, c.Interval)).ToList();
        var cycles = new Choice[kinds.Count];
        for (var i = 0; i < cycles.Length; i++) cycles[i] = new Choice(ContractGroups.CycleKey(kinds[i].Cycle, kinds[i].Interval), "", Text: ContractWords.Capital(ContractWords.Rhythm(h, kinds[i].Cycle, kinds[i].Interval)));
        string[] Chosen(string? v) => v?.Split(',') ?? [];

        h.Open(Tag.Form); h.Class("vt-head"u8); h.Set(Attr.Method, "get"); h.Set(Attr.Action, ContractsAddress.Path);
        h.Set(Attr.Role, "search"); h.AttrT(Attr.AriaLabel, "contracts.filter");
        if (allNeeds) { h.Open(Tag.Input); h.Set(Attr.Type, "hidden"); h.Set(Attr.NameOf, "needs"); h.Set(Attr.Value, "all"); }
        h.Open(Tag.Div); h.Class("search"u8); h.Class("vt-search"u8);
        Icon.Write(ref h, Ic.Search);
        h.Open(Tag.Input); h.Class("input"u8); h.Set(Attr.Type, "search"); h.Set(Attr.NameOf, "q"); h.Set(Attr.Value, query.Q ?? ""); h.AttrT(Attr.Placeholder, "contracts.search"); h.AttrT(Attr.AriaLabel, "contracts.search"); h.Set(Attr.Autocomplete, "off");
        h.Close(Tag.Div);
        h.Open(Tag.A); h.Class("btn"u8); h.Class("vt-filter"u8); h.Set(Attr.Href, FilterSheet.Opener("vt-filter")); h.AttrT(Attr.AriaLabel, "filterbar.title"); Icon.Write(ref h, Ic.Filter); h.Close(Tag.A);
        h.Open(Tag.Div); h.Class("vt-sort"u8);
        Icon.WriteSmall(ref h, Ic.Sort);
        new FormSelect("group", "contracts.sort", FormState.Empty, [new Choice("", "contracts.sort.due"), new Choice(ContractGroups.Category, "contracts.sort.category"), new Choice(ContractGroups.Account, "contracts.sort.account"),
            new Choice(ContractGroups.Cycle, "contracts.sort.cycle"), new Choice(ContractGroups.Amount, "contracts.sort.amount"), new Choice(ContractGroups.Year, "contracts.sort.year")], query.Group is null or ContractGroups.Due ? "" : query.Group) { Dropdown = true, HideLabel = true }.Write(ref h);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("vt-filters"u8);
        Several(ref h, "accountIds", "contract.account", accounts, Chosen(query.AccountIds));
        Several(ref h, "categoryIds", "contract.category", cats, Chosen(query.CategoryIds));
        Several(ref h, "cycles", "contract.cycle", cycles, Chosen(query.Cycles));
        new FormSelect("state", "contracts.state", FormState.Empty, [new Choice("", "contracts.any_state"), new Choice("running", "contracts.state.running"), new Choice("cancelled", "contracts.state.cancelled"), new Choice("ended", "contracts.state.ended")], query.State ?? "") { Dropdown = true, HideLabel = true }.Write(ref h);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("vt-apply"u8); new Button("filterbar.apply", ButtonKind.Tonal) { Size = ButtonSize.Small }.Write(ref h); h.Close(Tag.Div);
        h.Close(Tag.Form);

        var chips = new List<(string Text, ContractsQuery Without)>();
        void Add(string? value, IEnumerable<Choice> names, Func<string?, ContractsQuery> with)
        {
            foreach (var v in Chosen(value))
                if (names.FirstOrDefault(x => x.Value == v) is { Text: { } text }) { var rest = Chosen(value).Where(x => x != v).ToArray(); chips.Add((text, with(rest.Length == 0 ? null : string.Join(',', rest)))); }
        }
        Add(query.AccountIds, accounts, v => query with { AccountIds = v });
        Add(query.CategoryIds, cats, v => query with { CategoryIds = v });
        Add(query.Cycles, cycles, v => query with { Cycles = v });
        if (query.State is { } state) chips.Add((h.Plain("contracts.state." + state), query with { State = null }));
        if (chips.Count > 0)
        {
            h.Open(Tag.Div); h.Class("chips"u8); h.Class("wraps"u8); h.Class("vt-chips"u8);
            foreach (var c in chips)
            {
                h.Open(Tag.A); h.Class("chip"u8); h.Class("on"u8); h.Set(Attr.Data("vt"), "1"); h.Set(Attr.Href, ContractsAddress.Href(c.Without, allNeeds)); h.Set(Attr.AriaLabel, h.Plain("filterbar.clear").Replace("{name}", c.Text, StringComparison.Ordinal));
                h.Text(c.Text); Icon.WriteSmall(ref h, Ic.X);
                h.Close(Tag.A);
            }
            h.Close(Tag.Div);
        }

        FilterOption[] Options(Choice[] list, string? value) => [.. list.Select(c => new FilterOption(c.Value, null, Chosen(value).Contains(c.Value), c.Text))];
        List<FilterGroup> groups = [];
        if (accounts.Length > 0) groups.Add(new("accountIds", "contract.account", Options(accounts, query.AccountIds), Multi: true));
        if (cats.Length > 0) groups.Add(new("categoryIds", "contract.category", Options(cats, query.CategoryIds), Multi: true));
        if (cycles.Length > 0) groups.Add(new("cycles", "contract.cycle", Options(cycles, query.Cycles), Multi: true));
        groups.Add(new("state", "contracts.state", [new("running", "contracts.state.running", query.State == "running"), new("cancelled", "contracts.state.cancelled", query.State == "cancelled"), new("ended", "contracts.state.ended", query.State == "ended")], AnyKey: "contracts.any_state"));
        var keep = ContractsAddress.Pairs(query, allNeeds).Where(x => x.Name is "q" or "group" or "needs").ToArray();
        new FilterSheet("vt-filter", "contracts.filter", ContractsAddress.Path, [.. groups]) { Keep = keep, ResetHref = ContractsAddress.Href(query with { AccountIds = null, CategoryIds = null, Cycles = null, State = null }, allNeeds), Count = view.Items.Count }.Write(ref h);
    }

    private static void Several(ref Html h, string name, string labelKey, Choice[] choices, string[] chosen)
    {
        if (choices.Length > 0) new FormSelect(name, labelKey, FormState.Empty, choices) { Dropdown = true, Multiple = true, Chosen = chosen, LabelInside = true, HideLabel = true, Search = choices.Length >= 8 }.Write(ref h);
    }
}
