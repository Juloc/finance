using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Services;

namespace Finance.Pages;

internal static class MergeWords
{
    public const string PairsAddress = "/tidy/double/pairs/", AccountsAddress = "/tidy/double/accounts/";

    public static string Sums(in Html h, IReadOnlyList<DoubleSum> sums)
    {
        var parts = new List<string>(sums.Count);
        foreach (var s in sums) parts.Add(PlanText.Money(h, s.Amount, s.Currency));
        return string.Join(" + ", parts);
    }

    /// <summary>The message after a merge, with its way back.</summary>
    public static PageResult Done(Merged m) => PageResult.Redirect(TidyDoublesPage.Address, "merge.done", [("n", m.Count)], Undo(m.Id));

    public static HintAction Undo(Guid merge) => new(TidyDoublesPage.Address + "?unmerge=" + merge.ToString("D"), "common.undo", Post: true);

    public static IComponent Line(string key, params (string Name, string Value)[] values) => new Piece((ref Html h) => { h.Open(Tag.P); h.T(key, values); h.Close(Tag.P); });

    public static IComponent Count(string key, int n) => new Piece((ref Html h) => { h.Open(Tag.P); h.Plural(key, n); h.Close(Tag.P); });
}

/// <summary>
/// The clear pairs of one account, a window over Aufräumen: every payment with a tick (all ticked), month by month, and "37 zusammenlegen". The press shows the numbers of what is ticked and asks once more; the second press sends the
/// fingerprint of those numbers, and when something changed since, the new numbers are shown and asked again (C-33).
/// </summary>
[Page(MergeWords.PairsAddress + "{account:guid}", FinanzenHost.Perm.Write, MaxBody = 4 * 1024 * 1024)]
public sealed class DoublePairsPage(ReadDoublePairs read, MergeDoublePairs merge) : Page
{
    private PairsView _view = null!;
    private Guid[] _leave = [];
    private bool _confirm, _changed;

    private static string Here(Guid account) => MergeWords.PairsAddress + account.ToString("D");

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new PairsAsk(c.RouteGuid("account") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var account = c.RouteGuid("account") ?? Guid.Empty;
        // a post loads nothing on its own
        var all = await c.Run(read, new PairsAsk(account));
        if (!all.Ok) return PageResult.Fail(all.Error!);
        _view = all.Value;
        if (form.Get("do") == "check")
        {
            var ticked = form.GetAll("pair").ToHashSet(StringComparer.Ordinal);
            _leave = [.. _view.Lines.Select(l => l.File).Where(id => !ticked.Contains(id.ToString("N")))];
        }
        else _leave = [.. form.Get("leave").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => Guid.TryParseExact(s, "N", out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty)];
        if (form.Get("do") == "merge")
        {
            var done = await c.Run(merge, new MergePairsInput(account, _leave, form.Get("print")));
            if (done.Ok) return MergeWords.Done(done.Value);
            if (done.Error!.Code != "merge.changed") return PageResult.Fail(done.Error);
            _changed = true;
        }
        var chosen = await c.Run(read, new PairsAsk(account, _leave));
        if (!chosen.Ok) return PageResult.Redirect(TidyDoublesPage.Address, "tidyup.doubles_gone");
        _view = chosen.Value;
        _confirm = true;
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        page.Title("merge.title");
        var back = TidyDoublesPage.Address;
        var cancel = new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X };
        if (_view.Lines.Count == 0 || _confirm && _view.Count == 0)
        {
            page.AddDialog(new DialogCard("merge.title", back, [new Notice("", new Say("merge.nothing"))], [], [cancel], 's'));
            return;
        }
        var here = Here(_view.Account);
        if (_confirm)
        {
            var content = new List<IComponent>();
            if (_changed) content.Add(new Notice("warn", new Say("err.merge.changed")));
            content.Add(MergeWords.Count("merge.confirm", _view.Count));
            if (_view.TooMuch.Count > 0) content.Add(new Piece((ref Html h) => { h.Open(Tag.P); h.T("merge.less", "sum", MergeWords.Sums(h, _view.TooMuch)); h.Close(Tag.P); }));
            if (_view.Lines.Count > _view.Count) content.Add(MergeWords.Count("merge.left", _view.Lines.Count - _view.Count));
            content.Add(MergeWords.Line("merge.keeps"));
            content.Add(new Form(here, new HiddenField("do", "merge"), new HiddenField("print", _view.Fingerprint), new HiddenField("leave", string.Join(',', _leave.Select(l => l.ToString("N"))))) { Id = "merge-yes" });
            page.AddDialog(new DialogCard("merge.title", back, [.. content], [], [cancel, new Button("merge.do", ButtonKind.Primary) { IconName = Ic.Check, FormId = "merge-yes" }], 'm'));
            return;
        }
        var list = new List<IComponent> { MergeWords.Line("merge.list_intro") };
        foreach (var month in _view.Lines.GroupBy(l => new DateOnly(l.Day.Year, l.Day.Month, 1))) list.Add(Month(month.Key, [.. month]));
        var count = _view.Lines.Count.ToString(CultureInfo.InvariantCulture);
        page.AddDialog(new DialogCard("merge.title", back, [new Form(here, [new HiddenField("do", "check"), .. list]) { Id = "merge-list", Layout = "stack" }], [],
            [cancel, new Button("merge.n_do", ButtonKind.Primary) { IconName = Ic.Check, FormId = "merge-list", Words = [("n", count)] }], 'l'));
    }

    private static IComponent Month(DateOnly month, DoubleLine[] lines)
    {
        var rows = new Piece((ref Html h) =>
        {
            h.Use(TidyShell.Css); h.Use(TidyShell.Js);
            h.Open(Tag.Div); h.Class("tu-list"u8);
            h.Open(Tag.Ul);
            foreach (var l in lines)
            {
                h.Open(Tag.Li);
                h.Open(Tag.Label); h.Class("tu-who"u8);
                h.Open(Tag.Input); h.Set(Attr.Type, "checkbox"); h.Set(Attr.NameOf, "pair"); h.Set(Attr.Value, l.File.ToString("N")); h.Flag(Attr.Data("picked")); h.Flag(Attr.Checked);
                h.Open(Tag.Span); h.Class("tu-what"u8);
                h.Open(Tag.B); h.Text(l.BankName.Length > 0 ? l.BankName : "–"); h.Close(Tag.B);
                h.Open(Tag.Small); h.Text(TidyShell.Line(AnalysisWords.Day(h, l.Day), l.FileName)); h.Close(Tag.Small);
                h.Close(Tag.Span);
                h.Close(Tag.Label);
                h.Open(Tag.B); h.Text(PlanText.Money(h, l.Amount, l.Currency)); h.Close(Tag.B);
                h.Close(Tag.Li);
            }
            h.Close(Tag.Ul);
            h.Close(Tag.Div);
        });
        var title = new Piece((ref Html h) => { h.Text(BudgetPieces.Month(h, month)); h.Text(" "); h.Number(month.Year); h.Text(" · "); h.Number(lines.Length); });
        return new Section(title, rows);
    }

    /// <summary>A month that can be folded away.</summary>
    private sealed class Section(IComponent title, IComponent body) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Details); h.Flag(Attr.Open);
            h.Open(Tag.Summary); title.Write(ref h); h.Close(Tag.Summary);
            body.Write(ref h);
            h.Close(Tag.Details);
        }
    }
}

/// <summary>Two accounts that are one, a window over Aufräumen with the numbers; "Zusammenlegen" sends their fingerprint, and a change since shows the new ones and asks again (C-33).</summary>
[Page(MergeWords.AccountsAddress + "{file:guid}/{bank:guid}", FinanzenHost.Perm.Write)]
public sealed class DoubleAccountsPage(ReadDoubleAccounts read, MergeDoubleAccounts merge) : Page
{
    private DoubleAccountsView _view = null!;
    private bool _changed;

    private static AccountsAsk Ask(PageContext c) => new(c.RouteGuid("file") ?? Guid.Empty, c.RouteGuid("bank") ?? Guid.Empty);

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, Ask(c));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var ask = Ask(c);
        var done = await c.Run(merge, new MergeAccountsInput(ask.File, ask.Bank, form.Get("print")));
        if (done.Ok) return MergeWords.Done(done.Value);
        if (done.Error!.Code != "merge.changed") return PageResult.Fail(done.Error);
        var now = await c.Run(read, ask);
        if (!now.Ok) return PageResult.Redirect(TidyDoublesPage.Address, "tidyup.doubles_gone");
        _view = now.Value;
        _changed = true;
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        page.Title("merge.accounts_title");
        var back = TidyDoublesPage.Address;
        var here = MergeWords.AccountsAddress + _view.File.ToString("D") + "/" + _view.Bank.ToString("D");
        var content = new List<IComponent>();
        if (_changed) content.Add(new Notice("warn", new Say("err.merge.changed")));
        content.AddRange(Numbers(_view));
        content.Add(MergeWords.Line("merge.name_stays", ("name", _view.FileName)));
        content.Add(new Form(here, new HiddenField("print", _view.Fingerprint)) { Id = "merge-yes" });
        page.AddDialog(new DialogCard("merge.accounts_title", back, [.. content], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("merge.do", ButtonKind.Primary) { IconName = Ic.Check, FormId = "merge-yes" }], 'm'));
    }

    /// <summary>The numbers of the two, the same on the card and in the window.</summary>
    public static IEnumerable<IComponent> Numbers(DoubleAccountsView v)
    {
        yield return MergeWords.Line("merge.same_account", ("file", v.FileName), ("bank", v.BankName));
        yield return new Piece((ref Html h) =>
        {
            h.Open(Tag.Ul); h.Class("muted"u8);
            Item(ref h, "merge.file_has", v.FileBookings);
            Item(ref h, "merge.bank_has", v.BankBookings);
            Item(ref h, "merge.match", v.Pairs);
            Item(ref h, "merge.only_file", v.OnlyFile);
            if (v.Kept > 0) Item(ref h, "merge.kept", v.Kept);
            if (v.WorthNow is { } now && v.WorthAfter is { } after) { h.Open(Tag.Li); h.T("merge.worth", ("now", PlanText.Money(h, now, v.Currency)), ("after", PlanText.Money(h, after, v.Currency))); h.Close(Tag.Li); }
            h.Open(Tag.Li); h.T("merge.spending", ("now", PlanText.Money(h, v.SpendingNow, v.Currency)), ("after", PlanText.Money(h, v.SpendingAfter, v.Currency))); h.Close(Tag.Li);
            if (v.Shares > 0) Item(ref h, "merge.shares", v.Shares);
            h.Close(Tag.Ul);
        });
    }

    private static void Item(ref Html h, string key, int n) { h.Open(Tag.Li); h.Plural(key, n); h.Close(Tag.Li); }
}
