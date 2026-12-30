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
        // the script posts what was unticked in one field: a list of thousands stays within the form's limit; without it every tick is posted
        if (form.Get("do") == "check" && form.Get("joined") != "1")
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
            var view = _view;
            content.Add(new Facts(
                ("merge.q_pairs", new Piece((ref Html h) => h.Number(view.Count))),
                ("merge.q_less", new Piece((ref Html h) => h.Text(view.TooMuch.Count > 0 ? MergeWords.Sums(h, view.TooMuch) : PlanText.Money(h, 0m, view.Lines[0].Currency)))),
                ("merge.q_left", new Piece((ref Html h) => h.Number(view.Lines.Count - view.Count)))));
            content.Add(MergeWords.Line("merge.keeps"));
            content.Add(new Form(here, new HiddenField("do", "merge"), new HiddenField("print", _view.Fingerprint), new HiddenField("leave", string.Join(',', _leave.Select(l => l.ToString("N"))))) { Id = "merge-yes" });
            page.AddDialog(new DialogCard("merge.title", back, [.. content], [], [cancel, new Button("merge.do", ButtonKind.Primary) { IconName = Ic.Check, FormId = "merge-yes" }], 'm'));
            return;
        }
        var list = new List<IComponent> { MergeWords.Line("merge.list_intro"), Left };
        list.AddRange(_view.Lines.GroupBy(l => new DateOnly(l.Day.Year, l.Day.Month, 1)).Select(m => Month(m.Key, [.. m])));
        page.AddDialog(new DialogCard("merge.title", back, [new Form(here, [new HiddenField("do", "check"), .. list]) { Id = "merge-list", Layout = "stack" }], [],
            [cancel, new Button("common.next", ButtonKind.Primary) { IconName = Ic.Check, FormId = "merge-list" }], 'l'));
    }

    /// <summary>Where the script writes what is unticked (TidyPage.js).</summary>
    private static readonly IComponent Left = new Piece((ref Html h) =>
    {
        h.Use(TidyShell.Js);
        foreach (var name in new[] { "leave", "joined" })
        {
            h.Open(Tag.Input); h.Set(Attr.Type, "hidden"); h.Set(Attr.NameOf, name); h.Set(Attr.Value, ""); h.Flag(Attr.Data(name == "leave" ? "left" : "joined"));
            // what the key says with script
            if (name == "leave") h.Set(Attr.Data("say"), h.Plain("merge.n_do"));
            h.Close(Tag.Input);
        }
    });

    /// <summary>
    /// A month that can be folded away (its name large, how many under it), a row per pair: its tick, the name, the day (both where they differ) and the amount. The rows are the base's (<c>check pick</c>); its <c>CheckList</c> would say its label in every month,
    /// so the group is named here for a screen reader only.
    /// </summary>
    private static IComponent Month(DateOnly month, DoubleLine[] lines) => new Piece((ref Html h) =>
    {
        var count = h.Plain(lines.Length == 1 ? "merge.payments.one" : "merge.payments.other").Replace("{n}", lines.Length.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        new FoldCard("merge.pairs", new Piece((ref Html r) =>
        {
            r.Use("c/CheckList.css");
            r.Open(Tag.Div); r.Class("check-rows"u8); r.Set(Attr.Role, "group"); r.AttrT(Attr.AriaLabel, "merge.pairs");
            foreach (var l in lines) Pair(ref r, l);
            r.Close(Tag.Div);
        })) { TitleText = BudgetPieces.Month(h, month) + " " + month.Year.ToString(CultureInfo.InvariantCulture), SubText = count, Open = true }.Write(ref h);
    });

    private static void Pair(ref Html h, DoubleLine l)
    {
        var day = l.Day == l.FileDay ? AnalysisWords.Day(h, l.Day)
            : h.Plain("merge.day_file").Replace("{day}", AnalysisWords.Day(h, l.FileDay), StringComparison.Ordinal) + ", " + h.Plain("merge.day_bank").Replace("{day}", AnalysisWords.Day(h, l.Day), StringComparison.Ordinal);
        var name = l.BankName.Length > 0 ? l.BankName : l.FileName.Length > 0 ? l.FileName : "–";
        var other = string.Equals(l.FileName.Trim(), name.Trim(), StringComparison.CurrentCultureIgnoreCase) ? "" : l.FileName;
        h.Open(Tag.Label); h.Class("check"u8); h.Class("pick"u8);
        h.Open(Tag.Input); h.Set(Attr.Type, "checkbox"); h.Set(Attr.NameOf, "pair"); h.Set(Attr.Value, l.File.ToString("N")); h.Flag(Attr.Checked);
        h.Open(Tag.Span); h.Class("g"u8);
        h.Open(Tag.Span); h.Class("rn"u8); h.Text(name); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("rm"u8); h.Text(TidyShell.Line(day, other)); h.Close(Tag.Span);
        h.Close(Tag.Span);
        Base.Ui.Money.Write(ref h, PlanText.Money(h, l.Amount, l.Currency));
        h.Close(Tag.Label);
    }
}

/// <summary>Two accounts that are one, a window over Aufräumen with the numbers; "Zusammenlegen" sends their fingerprint, and a change since shows the new ones and asks again (C-33).</summary>
[Page(MergeWords.AccountsAddress + "{file:guid}/{bank:guid}", FinanzenHost.Perm.Write)]
public sealed class DoubleAccountsPage(ReadDoubleAccounts read, MergeDoubleAccounts merge, Finance.Banks.BankPictures pictures) : Page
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
        content.Add(Numbers(_view, pictures));
        content.Add(MergeWords.Line("merge.name_stays", ("name", _view.FileName)));
        content.Add(new Form(here, new HiddenField("print", _view.Fingerprint)) { Id = "merge-yes" });
        page.AddDialog(new DialogCard("merge.accounts_title", back, [.. content], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("merge.do", ButtonKind.Primary) { IconName = Ic.Check, FormId = "merge-yes" }], 'm'));
    }

    /// <summary>The two and their numbers now and after, the same on the card and in the window.</summary>
    public static IComponent Numbers(DoubleAccountsView v, Finance.Banks.BankPictures pictures) => new Piece((ref Html h) =>
    {
        IComponent Row(Finance.Accounts.AccountFace? face, string name, string from, int bookings)
        {
            var sub = new Piece((ref Html w) => { w.T(from); w.Text(" · "); w.Plural("merge.bookings", bookings); });
            return new ListRow(face is null ? null : new AccountMark(face, pictures), new Text(name), sub, []);
        }
        new RowList(Row(v.FileFace, v.FileName, "merge.from_file", v.FileBookings), Row(v.BankFace, v.BankName, "merge.from_bank", v.BankBookings)) { Variant = ListVariant.Tray }.Write(ref h);
        h.Open(Tag.Table); h.Class("table"u8); h.Class("rich"u8);
        h.Open(Tag.Thead); h.Open(Tag.Tr);
        h.Open(Tag.Th); h.Close(Tag.Th);
        foreach (var key in new[] { "merge.col_now", "merge.col_after" }) { h.Open(Tag.Th); h.Class("r"u8); h.T(key); h.Close(Tag.Th); }
        h.Close(Tag.Tr); h.Close(Tag.Thead);
        h.Open(Tag.Tbody);
        var all = v.FileBookings + v.BankBookings;
        Line(ref h, "merge.row_bookings", all.ToString(CultureInfo.InvariantCulture), (all - v.Pairs).ToString(CultureInfo.InvariantCulture));
        Line(ref h, "merge.row_spending", PlanText.Money(h, v.SpendingNow, v.Currency), PlanText.Money(h, v.SpendingAfter, v.Currency));
        if (v.WorthNow is { } now && v.WorthAfter is { } after) Line(ref h, "merge.row_worth", PlanText.Money(h, now, v.Currency), PlanText.Money(h, after, v.Currency));
        h.Close(Tag.Tbody); h.Close(Tag.Table);
        if (v.OnlyFile > 0) { h.Open(Tag.P); h.Plural(v.OnlyOlder ? "merge.older" : "merge.more", v.OnlyFile); h.Close(Tag.P); }
        if (v.Kept > 0) { h.Open(Tag.P); h.Class("muted"u8); h.Plural("merge.kept", v.Kept); h.Close(Tag.P); }
        if (v.Shares > 0) { h.Open(Tag.P); h.Class("muted"u8); h.Plural("merge.shares", v.Shares); h.Close(Tag.P); }
        if (v.LostRules.Count == 1) { h.Open(Tag.P); h.T("merge.rule_lost", "name", v.LostRules[0]); h.Close(Tag.P); }
        else if (v.LostRules.Count > 1)
            new FoldCard("merge.rule_lost", new Text(string.Join(", ", v.LostRules.Distinct(StringComparer.CurrentCultureIgnoreCase))))
                { Quiet = true, TitleText = h.Plain("merge.rules_lost").Replace("{n}", v.LostRules.Count.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) }.Write(ref h);
    });

    private static void Line(ref Html h, string key, string now, string after)
    {
        h.Open(Tag.Tr);
        h.Open(Tag.Td); h.T(key); h.Close(Tag.Td);
        foreach (var value in new[] { now, after }) { h.Open(Tag.Td); h.Class("r"u8); h.Text(value); h.Close(Tag.Td); }
        h.Close(Tag.Tr);
    }
}
