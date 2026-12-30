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
/// the income and the folded ended ones. Everything is in the address and works without script; a choice, a filter and the search load the page with that address (his rule 43). Every figure is a figure of the services.
/// </summary>
internal sealed class ContractsScreen(ContractsView view, ContractsQuery query, bool allNeeds, bool write, DateOnly today, Finance.Banks.BankPictures pictures) : IComponent
{
    public const int NeedsShown = 2;

    private readonly Dictionary<Guid, ContractRow> _rows = view.Page.All.ToDictionary(c => c.Id);
    private IReadOnlyDictionary<Guid, ContractCategory> Categories => view.Page.Categories;

    public void Write(ref Html h)
    {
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
        var lines = new ContractHintLines(_rows, view.PriceChanges, view.Proposals, Categories, ContractsAddress.Href(query, allNeeds), today);
        var hints = view.Hints.Where(x => lines.Shows(x.Key)).ToList();
        if (hints.Count == 0) return;
        var all = allNeeds || hints.Count <= NeedsShown;
        h.Open(Tag.Section); h.Class("vt-grp"u8); h.Class("vt-needs"u8);
        h.Open(Tag.Header);
        h.Open(Tag.H2); h.Class("vt-ct"u8); h.T("contracts.needs"); h.Open(Tag.Span); h.Class("vt-count"u8); h.Number(hints.Count); h.Close(Tag.Span); h.Close(Tag.H2);
        if (hints.Count > NeedsShown)
        {
            h.Open(Tag.A); h.Class("btn"u8); h.Class("sm"u8); h.Class("ghost"u8); h.Set(Attr.Href, ContractsAddress.Href(query, !allNeeds));
            h.T(allNeeds ? "contracts.needs_less" : "contracts.needs_all");
            Icon.WriteSmall(ref h, allNeeds ? Ic.Up : Ic.Down);
            h.Close(Tag.A);
        }
        h.Close(Tag.Header);
        lines.Write(ref h, all ? hints : hints.Take(NeedsShown));
        h.Close(Tag.Section);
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
        Pair(ref h, MonthHref(f.ThisMonth.Month, cur), BudgetPieces.Month(h, f.ThisMonth.Month), ContractWords.Money(h, PlanText.Num(f.ThisMonth.Amount), cur),
            open > 0 ? h.Plain("contracts.open").Replace("{amount}", ContractWords.Money(h, open, cur), StringComparison.Ordinal) : h.Plain("contracts.all_paid"));
        var over = PlanText.Num(next.Amount) - average;
        Pair(ref h, MonthHref(next.Month, cur), BudgetPieces.Month(h, next.Month), ContractWords.Money(h, PlanText.Num(next.Amount), cur),
            Math.Abs(over) < 1 ? h.Plain("contracts.as_average") : h.Plain(over > 0 ? "contracts.over_average" : "contracts.under_average").Replace("{amount}", PlanText.Whole(h, Math.Abs(over), cur), StringComparison.Ordinal));
        h.Close(Tag.Div);
        Columns(ref h, months, average, cur);
        Shares(ref h, cur);
        h.Close(Tag.Div);
    }

    private static string MonthHref(DateOnly month, string currency) => "/contracts/month?m=" + month.ToString("yyyy-MM", CultureInfo.InvariantCulture) + "&c=" + currency;

    /// <summary>A month's figure; a tap opens the month's payments, from where every month of the twelve is reached.</summary>
    private static void Pair(ref Html h, string href, string name, string value, string under)
    {
        h.Open(Tag.A); h.Set(Attr.Href, href); h.Flag(Attr.DataDialog);
        h.Open(Tag.Span); h.Text(name); h.Close(Tag.Span);
        h.Open(Tag.B); h.Text(value); h.Close(Tag.B);
        h.Open(Tag.Small); h.Text(under); h.Close(Tag.Small);
        h.Close(Tag.A);
    }

    /// <summary>The twelve months in the base's chart: a month up to the average in one colour, a month above it in another, the average as a line.</summary>
    private static void Columns(ref Html h, List<FixedCostMonth> months, decimal average, string currency)
    {
        var points = new Base.Ui.ChartPoint[months.Count];
        for (var i = 0; i < points.Length; i++)
        {
            var amount = PlanText.Num(months[i].Amount);
            var dear = amount > average + 1;
            var month = BudgetPieces.Month(h, months[i].Month);
            points[i] = new(month.Length > 3 ? month[..3] : month, [dear ? 0 : (double)amount, dear ? (double)amount : 0], month + " " + months[i].Month.Year.ToString(CultureInfo.InvariantCulture));
        }
        var german = h.Texts.Language == "de";
        h.Open(Tag.Div); h.Class("vt-year"u8);
        h.Open(Tag.P); h.Class("vt-says"u8); h.T("contracts.next_year"); h.Close(Tag.P);
        if (average > 0) LineName.Write(ref h, h.Plain("contracts.average_short"));
        new Chart("contracts-year-" + currency, [ChartSeries.Keyed("contracts.bar_average") with { Cat = 0 }, ChartSeries.Keyed("contracts.bar_above") with { Cat = 5 }], points)
        {
            Bare = true, Legend = ChartLegend.None, Kind = ChartKind.BarsStacked, Form = PartForm.B, Height = 110, Targets = average > 0 ? [ChartTarget.Keyed("contracts.average_short", (double)average)] : null,
            Format = v => PlanText.Number(german, (decimal)v, "#,##0"),
        }.Write(ref h);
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
                h.Open(Tag.A); h.Class("vt-cat"u8); h.Class("cat-" + (colour % 10).ToString(CultureInfo.InvariantCulture));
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
        // a phone has the statistics above the list: the way down to what the category leaves
        if (chosen.Length > 0)
        {
            var found = view.Items.Count(c => !c.Ended && c.Direction != "income");
            h.Open(Tag.A); h.Class("btn"u8); h.Class("sm"u8); h.Class("vt-down"u8); h.Set(Attr.Href, "#vt-list");
            Icon.WriteSmall(ref h, Ic.Down);
            h.T(found == 1 ? "contracts.see_one" : "contracts.see_many", "n", found.ToString(CultureInfo.InvariantCulture));
            h.Close(Tag.A);
        }
        h.Close(Tag.Div);
    }

    // ---- the list

    private void List(ref Html h)
    {
        h.Open(Tag.Div); h.Class("vt-list"u8); h.Set(Attr.Id, "vt-list");
        Filters(ref h);
        var ended = view.Items.Where(c => c.Ended).OrderByDescending(c => c.EndsOn).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var running = view.Items.Where(c => !c.Ended).ToList();
        // payments stopped: a group of its own after the running ones, before the income, in no sum; by due day those with no payment ahead stand there too
        var quiet = running.Where(c => c.StoppedSince is not null || c.NextDay is null && query.Group is null or ContractGroups.Due).OrderBy(c => c.StoppedSince ?? DateOnly.MaxValue).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var income = running.Where(c => c.Direction == "income" && !quiet.Contains(c)).ToList();
        var out_ = running.Where(c => c.Direction != "income" && !quiet.Contains(c)).ToList();
        if (running.Count > 0)
        {
            ColumnHead(ref h);
            foreach (var g in Groups(h, out_)) Group(ref h, g.Title, g.Right, g.Items, g.Account);
            if (quiet.Count > 0) Group(ref h, h.Plain("contracts.group.due.none"), null, quiet);
            if (income.Count > 0) Group(ref h, h.Plain("contracts.income"), IncomeSum(h, income), income);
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
                h.Text(" "); h.Open(Tag.A); h.Class("btn"u8); h.Class("sm"u8); h.Set(Attr.Href, ContractsAddress.Path); h.T("contracts.reset"); h.Close(Tag.A);
                h.Close(Tag.P);
            }
        }
        if (view.Shared.Count > 0) new SharedContracts(view.Shared).Write(ref h);
        h.Close(Tag.Div);
    }

    private readonly record struct Grouped(string Title, string? Right, IReadOnlyList<ContractRow> Items, Guid? Account = null);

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
            result.Add(new(title, Average(h, g.Items), g.Items, kind == ContractGroups.Account && Guid.TryParse(g.Key, out var account) ? account : null));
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

    private void Group(ref Html h, string title, string? right, IReadOnlyList<ContractRow> items, Guid? account = null)
    {
        h.Open(Tag.Section); h.Class("vt-grp"u8);
        h.Open(Tag.Header); h.Open(Tag.H2); h.Class("vt-ct"u8);
        // the head of an account's group says which by the bank's sign
        if (account is { } id && view.Page.Accounts.TryGetValue(id, out var face)) new AccountMark(face, pictures) { Named = true }.Write(ref h); else h.Text(title);
        h.Close(Tag.H2); if (right is not null) { h.Open(Tag.Span); h.Text(right); h.Close(Tag.Span); } h.Close(Tag.Header);
        Rows(ref h, items);
        h.Close(Tag.Section);
    }

    private static void ColumnHead(ref Html h)
    {
        h.Open(Tag.Div); h.Class("vt-row"u8); h.Class("vt-colhead"u8); h.Set(Attr.AriaHidden, "true");
        h.Open(Tag.Span); h.Close(Tag.Span);
        Cell(ref h, "vt-g", "contracts.col.contract"); Cell(ref h, "vt-sp vt-mid", "contract.account"); Cell(ref h, "vt-sp vt-mid", "contracts.col.cycle");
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
        // under the head of an account the row does not name it again
        var account = query.Group != ContractGroups.Account && c.AccountId is { } a && view.Page.Accounts.TryGetValue(a, out var found) ? found : null;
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
        h.Open(Tag.Span); h.Class("vt-sign"u8); ContractWords.Sign(ref h, c, Categories); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("vt-g"u8);
        h.Open(Tag.Span); h.Class("vt-rn"u8); h.Text(c.Name); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("vt-rm"u8); h.Class("vt-narrow"u8);
        if (endsText is not null) { h.Open(Tag.B); h.Text(endsText); h.Close(Tag.B); }
        else
        {
            var first = true;
            PlanText.Dot(ref h, ref first); h.Text(rhythm);
            if (account is not null) { PlanText.Dot(ref h, ref first); new AccountMark(account, pictures) { Named = true }.Write(ref h); }
            if (category is not null) { PlanText.Dot(ref h, ref first); h.Text(category); }
        }
        h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("vt-rm"u8); h.Class("vt-wide"u8);
        if (category is not null) h.Text(category); else h.T("contracts.group.category.none");
        h.Open(Tag.Span); h.Class("vt-mo"u8); h.Text(" · " + rhythm); h.Close(Tag.Span);
        h.Close(Tag.Span);
        h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("vt-sp vt-mid"); if (account is not null) new AccountMark(account, pictures) { Named = true }.Write(ref h); h.Close(Tag.Span);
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
            h.Text((diff > 0 ? "+" : "−") + ContractWords.Money(h, Math.Abs(diff), c.Currency));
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
            .Select(id => new Choice(id.ToString("D"), "", Text: string.Join(" · ", new[] { view.Page.Accounts[id].Name, AccountMark.Which(view.Page.Accounts[id]) }.Where(x => x.Length > 0)))).OrderBy(c => c.Text).ToArray();
        var cats = view.Page.All.Where(c => c.CategoryId is { } id && Categories.ContainsKey(id)).Select(c => c.CategoryId!.Value).Distinct()
            .Select(id => Categories[id].Parent is { } up && Categories.ContainsKey(up) ? up : id).Distinct().Select(id => new Choice(id.ToString("D"), "", Text: Categories[id].Name)).OrderBy(c => c.Text).ToArray();
        var kinds = view.Page.All.Select(c => (c.Cycle, c.Interval)).Distinct().OrderByDescending(c => ContractCycle.PeriodsPerYear(c.Cycle, c.Interval)).ToList();
        var cycles = new Choice[kinds.Count];
        for (var i = 0; i < cycles.Length; i++) cycles[i] = new Choice(ContractGroups.CycleKey(kinds[i].Cycle, kinds[i].Interval), "", Text: ContractWords.Capital(ContractWords.Rhythm(h, kinds[i].Cycle, kinds[i].Interval)));
        string[] Chosen(string? v) => v?.Split(',') ?? [];

        List<FilterItem> items = [];
        if (accounts.Length > 0) items.Add(FilterItem.Multi("accountIds", "contracts.all_accounts", accounts, Chosen(query.AccountIds)));
        if (cats.Length > 0) items.Add(FilterItem.Multi("categoryIds", "contracts.all_categories", cats, Chosen(query.CategoryIds)));
        if (cycles.Length > 0) items.Add(FilterItem.Multi("cycles", "contracts.all_cycles", cycles,
            // an address may name a rhythm without its interval ("yearly"): then every interval of it is chosen
            [.. Chosen(query.Cycles), .. cycles.Where(c => Chosen(query.Cycles).Contains(c.Value.Split(':')[0])).Select(c => c.Value)]));
        items.Add(FilterItem.Select("state", "contracts.any_state", [new("", "contracts.any_state"), new("running", "contracts.state.running"), new("cancelled", "contracts.state.cancelled"), new("ended", "contracts.state.ended")], query.State ?? ""));
        var pairs = ContractsAddress.Pairs(query, allNeeds);
        var bar = new FilterBar("contracts.filter", ContractsAddress.Path, [.. items]) { HasSearch = false, Keep = pairs.Where(x => x.Name is "q" or "group" or "needs").ToArray() };

        h.Open(Tag.Div); h.Class("vt-head"u8);
        // the search and the order are a form of their own, because the draft has them on a line above the filters
        h.Open(Tag.Form); h.Class("vt-form"u8); h.Set(Attr.Method, "get"); h.Set(Attr.Action, ContractsAddress.Path);
        h.Set(Attr.Role, "search"); h.AttrT(Attr.AriaLabel, "contracts.search");
        foreach (var (name, value) in pairs.Where(x => x.Name is not ("q" or "group"))) { h.Open(Tag.Input); h.Set(Attr.Type, "hidden"); h.Set(Attr.NameOf, name); h.Set(Attr.Value, value); }
        h.Open(Tag.Div); h.Class("search"u8); h.Class("vt-search"u8);
        Icon.Write(ref h, Ic.Search);
        h.Open(Tag.Input); h.Class("input"u8); h.Set(Attr.Type, "search"); h.Set(Attr.NameOf, "q"); h.Set(Attr.Value, query.Q ?? ""); h.AttrT(Attr.Placeholder, "contracts.search"); h.AttrT(Attr.AriaLabel, "contracts.search"); h.Set(Attr.Autocomplete, "off");
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("vt-sort"u8);
        Icon.WriteSmall(ref h, Ic.Sort);
        new FormSelect("group", "contracts.sort", FormState.Empty, [new Choice("", "contracts.sort.due"), new Choice(ContractGroups.Category, "contracts.sort.category"), new Choice(ContractGroups.Account, "contracts.sort.account"),
            new Choice(ContractGroups.Cycle, "contracts.sort.cycle"), new Choice(ContractGroups.Amount, "contracts.sort.amount"), new Choice(ContractGroups.Year, "contracts.sort.year")], query.Group is null or ContractGroups.Due ? "" : query.Group) { Dropdown = true, HideLabel = true }.Write(ref h);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("vt-apply"u8); new Button("filterbar.apply", ButtonKind.Tonal) { Size = ButtonSize.Small }.Write(ref h); h.Close(Tag.Div);
        h.Close(Tag.Form);
        h.Open(Tag.Div); h.Class("vt-bar"u8); bar.Write(ref h); h.Close(Tag.Div);
        if (bar.Filtered)
        {
            h.Open(Tag.A); h.Class("btn"u8); h.Class("ghost"u8); h.Class("icon-only"u8); h.Class("vt-reset"u8); h.Set(Attr.Href, bar.ResetHref);
            h.AttrT(Attr.AriaLabel, "contracts.reset_filters"); h.AttrT(Attr.Title, "contracts.reset_filters"); Icon.WriteSmall(ref h, Ic.X);
            h.Close(Tag.A);
        }
        h.Close(Tag.Div);
    }
}
