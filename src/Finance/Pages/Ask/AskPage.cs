using System.Globalization;
using Base.Core;
using Base.Web;
using Base.Service;
using Base.Ui;
using Base.Web.Pages;
using Finance.Ask;
using Finance.Jobs;
using Finance.Services;
using BaseChartPoint = Base.Ui.ChartPoint;

namespace Finance.Pages;

/// <summary>
/// "Fragen" (PAGES.md): a person asks about their money in their own words and gets a figure the app worked out. The question goes by POST and never stands in an address; an answer is opened by the id of its question or by
/// the key of a ready one, and is worked out anew every time. Three looks by <c>?look=</c>: <c>a</c> the field and one large answer, <c>b</c> a conversation, <c>c</c> the ready questions as tiles with their answers.
/// </summary>
// every answer shown (the ready ones too: one without a figure is not offered) takes one or two trips of its own, the loan payments one more; the conversation shows ten
[Page("/ask", FinanzenHost.Perm.Read)]
[Budget(Calls = 3, Trips = 40)]
public sealed class AskPage(ReadAsk read, AskInWords start, ForgetAsk forget, AnswerAsk answer, ReadJob readJob) : Page
{
    /// <summary>The questions the conversation shows with their answers.</summary>
    public const int Talked = 10;

    public const string Css = "p/AskPage.css";

    private AskState _state = null!;
    private string _look = "a";
    private bool _write;
    private (Guid Id, JobView? View)? _job;
    private readonly List<Shown> _talk = [], _ready = [];
    private Shown? _chosen;

    /// <summary>One question with its answer: of the person (<see cref="Entry"/>) or ready (<see cref="Ready"/>).</summary>
    internal sealed record Shown(string? Entry, string? Ready, string? Question, AskAnswer Answer);

    public static string Href(string look, string? entry = null, string? ready = null, Guid? job = null)
    {
        string?[] parts = [look == "a" ? null : "look=" + look, entry is null ? null : "q=" + Uri.EscapeDataString(entry), ready is null ? null : "ready=" + Uri.EscapeDataString(ready), job is { } j ? "job=" + j.ToString("D") : null];
        return parts.All(p => p is null) ? "/ask" : "/ask?" + string.Join('&', parts.Where(p => p is not null));
    }

    /// <summary>The sign and colour of a ready question; a question of the person's own has the spark.</summary>
    internal static (string Icon, int Cat) Sign(string? ready) => ready switch
    {
        "largest" => ("trend-up", 0),
        "compare" => (Sym.Arrows, 1),
        "groceries" => ("cart", 2),
        "contracts" => ("repeat", 3),
        "salary" => (Sym.Briefcase, 4),
        "year" => (Ic.Calendar, 5),
        _ => (Ic.Spark, 6),
    };

    public override async ValueTask Load(PageContext c)
    {
        _look = c.Query("look") is "b" or "c" ? c.Query("look")! : "a";
        _write = c.Allows(FinanzenHost.Perm.Write);
        if (c.QueryGuid("job") is { } job)
        {
            var found = await c.Run(readJob, new ById(job)) is { Ok: true } r ? r.Value : null;
            if (found is { State: "done", Result: Asked asked }) { c.Redirect(Href(_look, asked.Id)); return; }
            _job = (job, found);
        }
        var state = await c.Run(read, new None());
        if (!state.Ok) { c.Fail(state.Error!); return; }
        _state = state.Value;

        List<(string? Entry, string? Ready, string? Question, AskPlan Plan)> wanted = [.. _state.Ready.Select(x => ((string?)null, (string?)x.Key, (string?)null, x.Plan))];
        var readyCount = wanted.Count;
        if (_look == "b") wanted.AddRange(_state.History.Entries.Take(Talked).Reverse().Select(e => ((string?)e.Id, (string?)null, (string?)e.Question, e.Plan)));
        var chosen = -1;
        if (c.Query("q") is { } id && _state.History.Find(id) is { } entry)
        {
            chosen = wanted.FindIndex(w => w.Entry == entry.Id);
            if (chosen < 0) { chosen = wanted.Count; wanted.Add((entry.Id, null, entry.Question, entry.Plan)); }
        }
        else if (c.Query("ready") is { } key) chosen = wanted.FindIndex(w => w.Ready == key);
        var answers = await c.Run(answer, new AskPlans([.. wanted.Select(w => w.Plan)]));
        if (!answers.Ok) { c.Fail(answers.Error!); return; }
        var all = wanted.Select((w, i) => new Shown(w.Entry, w.Ready, w.Question, answers.Value[i])).ToList();
        // a ready question without a figure is not offered
        _ready.AddRange(all.Take(readyCount).Where(a => a.Answer.Figure is not null));
        _chosen = chosen < 0 ? null : all[chosen];
        if (_look != "b") return;
        _talk.AddRange(all.Skip(readyCount));
        // a ready one that was tapped is the newest turn of the conversation
        if (chosen >= 0 && chosen < readyCount) _talk.Add(all[chosen]);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _look = c.Query("look") is "b" or "c" ? c.Query("look")! : "a";
        var here = Href(_look);
        if (c.Query("undo") is not null)
        {
            var undone = await c.Run(forget, new AskForget(null, Undo: true));
            return undone.Ok ? PageResult.Redirect(here, "ask.restored") : PageResult.Fail(undone.Error!);
        }
        var undo = new HintAction(here + (here.Contains('?') ? "&" : "?") + "undo=1", "common.undo", Post: true);
        switch (form.Get("do"))
        {
            case "forget":
            {
                var done = await c.Run(forget, new AskForget(form.Get("id")));
                return done.Ok ? PageResult.Redirect(here, "ask.forgotten", action: undo) : PageResult.Fail(done.Error!);
            }
            case "forgetall":
            {
                var done = await c.Run(forget, new AskForget(null));
                return done.Ok ? PageResult.Redirect(here, "ask.forgotten_all", action: undo) : PageResult.Fail(done.Error!);
            }
        }
        var started = await c.Run(start, new AskQuestion(form.Get("question")));
        if (started.Ok) return PageResult.Redirect(Href(_look, started.Value.Entry, job: started.Value.Job));
        // off for the person, or no AI is connected: the page of the AI says which and holds the switch
        return started.Error!.Code == AiCodes.Off ? PageResult.Redirect(AiCard.Address + "?next=" + Uri.EscapeDataString(here), "ask.ai_off") : PageResult.From(started.Error);
    }

    public override void Define(PageBody page)
    {
        page.Title("ask.title").Back("/analysis").Layout("stack");
        var field = new Form(Href(_look), new FormControl("question", "ask.field", Form, maxLength: AskPrompt.MaxQuestion).LabelHidden("ask.placeholder").Hints("off"),
            new Button("ask.send", ButtonKind.Primary) { IconName = Ic.Right }) { Layout = "line" };
        var running = _job is { } j ? JobAddress.Region(j.Id, j.View, Href(_look), Href(_look)) : null;
        if (_look == "b") Conversation(page, field, running);
        else
        {
            if (_write) page.Add(field);
            AiLine(page);
            if (running is not null) page.Add(running);
            if (_chosen is { } chosen) page.Add(new AskResult(chosen, "ask-chosen"));
            if (_look == "c") page.Add(new AskTiles(_look, _ready));
            else if (_ready.Count > 0) page.Add(ReadyRows());
            Earlier(page);
        }
    }

    private void Conversation(PageBody page, Form field, IComponent? running)
    {
        if (_write && _state.History.Entries.Count > 0) page.Add(new Piece((ref Html h) => { h.Use(Css); h.Open(Tag.Div); h.Class("ask-clear"u8); ForgetAll().Write(ref h); h.Close(Tag.Div); }));
        for (var i = 0; i < _talk.Count; i++) page.Add(new AskTurn(_talk[i], _write && _talk[i].Entry is { } id ? Forget(id) : null));
        if (running is not null) page.Add(running);
        if (_ready.Count > 0) page.Add(ReadyChips());
        AiLine(page);
        if (_write) page.Add(field);
    }

    private void AiLine(PageBody page)
    {
        if (!_state.Ai) page.Add(new RowList(new ListRow(new Avatar("") { IconName = Ic.Spark, Square = true }, new T("ask.no_ai"), new T("ask.no_ai_sub")) { Href = AiCard.Address + "?next=" + Uri.EscapeDataString(Href(_look)) }) { Variant = ListVariant.Tray });
    }

    private Chips ReadyChips() => new("ask.ready_label", [.. _ready.Select(r => new Chip(Href(_look, ready: r.Ready), "ask.ready." + r.Ready, r.Ready == _chosen?.Ready, IconName: Sign(r.Ready).Icon, Cat: Sign(r.Ready).Cat))]) { Wrap = true };

    /// <summary>The ready questions as rows; with an answer shown they fold away behind one row.</summary>
    private RowList ReadyRows()
    {
        if (_chosen is not null)
            return new RowList(new ListRow(new Avatar("") { IconName = Ic.Spark, Square = true }, new T("ask.ready_label"), null) { Fold = [ReadyChips()] }) { Variant = ListVariant.Tray };
        return new([.. _ready.Select(r => (IComponent)new ListRow(new Avatar("") { IconName = Sign(r.Ready).Icon, Cat = Sign(r.Ready).Cat, Square = true }, new T("ask.ready." + r.Ready), null) { Href = Href(_look, ready: r.Ready) })]) { Variant = ListVariant.Tray, Two = true };
    }

    private void Earlier(PageBody page)
    {
        var entries = _state.History.Entries;
        if (entries.Count == 0) return;
        page.Add(new Piece((ref Html h) =>
        {
            h.Use(Css);
            h.Open(Tag.Div); h.Class("card-head"u8);
            new BlockTitle(new T("ask.earlier")).Write(ref h);
            if (_write) { h.Open(Tag.Div); h.Class("ask-end"u8); ForgetAll().Write(ref h); h.Close(Tag.Div); }
            h.Close(Tag.Div);
        }));
        page.Add(new RowList([.. entries.Select(e => (IComponent)new AskPast(Href(_look, e.Id), e, e.Id == _chosen?.Entry, _write ? Forget(e.Id) : null))]) { Variant = ListVariant.Tray });
    }

    private PostButton ForgetAll() => new(Href(_look), "ask.forget_all") { IconName = Ic.Trash, Kind = ButtonKind.Quiet, Mini = true, Fields = [("do", "forgetall")] };

    private PostButton Forget(string id) => new(Href(_look), "ask.forget") { IconName = Ic.X, IconOnly = true, Kind = ButtonKind.Quiet, Mini = true, Fields = [("do", "forget"), ("id", id)] };
}

/// <summary>An earlier question: the whole row opens it (the link lies over the row), the small key at its end removes it. A base row cannot hold a key inside its link.</summary>
internal sealed class AskPast(string href, AskEntry entry, bool current, IComponent? remove) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use(AskPage.Css);
        h.Open(Tag.Li);
        h.Open(Tag.Div); h.Class("row"u8); h.Class("ask-past"u8);
        h.Open(Tag.Div); h.Class("ask-name"u8);
        h.Open(Tag.A); h.Class("ask-open"u8); h.Set(Attr.Href, href); if (current) h.Set(Attr.AriaCurrent, "true"); h.Text(entry.Question); h.Close(Tag.A);
        h.Close(Tag.Div);
        if (remove is not null) { h.Open(Tag.Div); h.Class("ask-end"u8); remove.Write(ref h); h.Close(Tag.Div); }
        h.Close(Tag.Div);
        h.Close(Tag.Li);
    }
}

/// <summary>What an answer says in words: what was understood and the figure.</summary>
internal static class AskWords
{
    /// <summary>A day with its year when it is another one than this.</summary>
    private static string Day(in Html h, DateOnly day, bool year) => AnalysisWords.Day(h, day) + (year ? " " + day.Year.ToString(CultureInfo.InvariantCulture) : "");

    private static string Period(in Html h, DateOnly? from, DateOnly? to)
    {
        if (from is null && to is null) return h.Plain("ask.all_time");
        var year = (from ?? to)!.Value.Year != DateTime.Today.Year || (to ?? from)!.Value.Year != DateTime.Today.Year;
        if (from is { } f && to is { } t) return h.Plain("ask.period").Replace("{from}", Day(h, f, year), StringComparison.Ordinal).Replace("{to}", Day(h, t, year), StringComparison.Ordinal);
        return from is { } since ? h.Plain("ask.since").Replace("{day}", Day(h, since, year), StringComparison.Ordinal) : h.Plain("ask.until").Replace("{day}", Day(h, to!.Value, year), StringComparison.Ordinal);
    }

    /// <summary>"Ausgaben · Lebensmittel · 1. Jan. bis 29. Dez.": so that a misunderstanding is seen.</summary>
    public static string Understood(in Html h, AskAnswer a)
    {
        var p = a.Plan;
        if (p.Kind == AskPlan.Contracts) return h.Plain("ask.kind.contracts");
        var parts = new List<string> { h.Plain(p.Direction == "in" ? "ask.in" : "ask.out") };
        if (p.Kind != AskPlan.Sum) parts.Add(h.Plain("ask.kind." + p.Kind));
        parts.AddRange(a.Categories);
        if (p.Text is { } text) parts.Add(h.Plain("ask.text").Replace("{text}", text, StringComparison.Ordinal));
        if (p.Min is { } min) parts.Add(h.Plain("ask.min").Replace("{amount}", PlanText.Money(h, min, a.Currency), StringComparison.Ordinal));
        if (p.Max is { } max) parts.Add(h.Plain("ask.max").Replace("{amount}", PlanText.Money(h, max, a.Currency), StringComparison.Ordinal));
        parts.Add(p.Kind == AskPlan.Compare ? Period(h, p.From, p.To) + " " + h.Plain("ask.against") + " " + Period(h, p.CompareFrom, p.CompareTo) : Period(h, p.From, p.To));
        return string.Join(" · ", parts);
    }

    /// <summary>A sum of spending says "Ausgaben" in words and has no minus; a single booking keeps its sign.</summary>
    public static decimal Spent(AskAnswer a, decimal sum) => a.Plan.Direction == "out" && a.Plan.Kind is AskPlan.Sum or AskPlan.AverageMonth or AskPlan.Compare ? -sum : sum;

    public static string Money(in Html h, AskAnswer a, decimal sum) => PlanText.Money(h, Spent(a, sum), a.Currency);

    public static string Figure(in Html h, AskAnswer a) => a.Figure is { } f ? Money(h, a, f) : "–";

    /// <summary>Who and when a single booking was, and what a loan payment leaves out.</summary>
    public static string Who(in Html h, AskBooking x)
    {
        var text = x.Who + (x.Day is { } day ? " · " + PlanText.Day(day) : "");
        return x.Repaid is { } repaid ? text + " · " + h.Plain("booking.repaid").Replace("{principal}", PlanText.Money(h, repaid, x.Currency), StringComparison.Ordinal) : text;
    }

    public static string Count(in Html h, string key, int n) => h.Plain(key + (n == 1 ? ".one" : ".other")).Replace("{n}", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    public static bool Unanswered(AskAnswer a) => a.Plan.Kind == AskPlan.Nothing || a.Gone;
}

/// <summary>One turn of the conversation: the question at the right, under it at the left the answer in one sentence, what was understood and the way to its bookings.</summary>
internal sealed class AskTurn(AskPage.Shown shown, IComponent? remove) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use(AskPage.Css);
        var a = shown.Answer;
        h.Open(Tag.Div); h.Class("ask-turn"u8);
        h.Open(Tag.P); h.Class("card"u8); h.Class("pad"u8); h.Class("ask-said"u8);
        if (shown.Question is { } question) h.Text(question); else h.T("ask.ready." + shown.Ready);
        h.Close(Tag.P);
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("ask-reply"u8);
        h.Open(Tag.Div); h.Class("ask-text"u8);
        if (AskWords.Unanswered(a)) { h.Open(Tag.P); h.T(a.Gone ? "ask.gone" : "ask.cannot"); h.Close(Tag.P); }
        else
        {
            Sentence(ref h, a);
            new Muted(new Text(AskWords.Understood(h, a))).Write(ref h);
        }
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("ask-ways"u8);
        if (!AskWords.Unanswered(a))
        {
            if (a.Plan.Kind == AskPlan.Contracts) new MoreLink("/contracts", "ask.to_contracts").Write(ref h);
            if (a.Query is { } query) new MoreLink(BookingsAddress.Href("/overview", query), "ask.all").Write(ref h);
        }
        if (remove is not null) { h.Open(Tag.Div); h.Class("ask-end"u8); remove.Write(ref h); h.Close(Tag.Div); }
        h.Close(Tag.Div);
        h.Close(Tag.Section);
        h.Close(Tag.Div);
    }

    /// <summary>One sentence; the figure stands bold where the text has <c>{figure}</c>.</summary>
    private static void Sentence(ref Html h, AskAnswer a)
    {
        h.Open(Tag.P);
        if (a.Figure is null) h.T("ask.nothing");
        else
        {
            var text = h.Plain("ask.say." + a.Plan.Kind);
            if (a.Plan.Kind is AskPlan.Largest or AskPlan.Latest) text = text.Replace("{who}", AskWords.Who(h, a.Bookings[0]), StringComparison.Ordinal);
            if (a.Plan.Kind == AskPlan.Compare) text = text.Replace("{before}", AskWords.Money(h, a, a.Second), StringComparison.Ordinal);
            var at = text.IndexOf("{figure}", StringComparison.Ordinal);
            h.Text(text[..at]);
            h.Open(Tag.B); h.Text(AskWords.Figure(h, a)); h.Close(Tag.B);
            h.Text(text[(at + "{figure}".Length)..]);
        }
        h.Close(Tag.P);
    }
}

/// <summary>One answer as a large result: the question, what was understood and the figure; under it the months beside the bookings, with the way to all of them.</summary>
internal sealed class AskResult(AskPage.Shown shown, string id) : IComponent
{
    public void Write(ref Html h)
    {
        var a = shown.Answer;
        var question = shown.Question ?? h.Plain("ask.ready." + shown.Ready);
        var (icon, cat) = AskPage.Sign(shown.Ready);
        if (AskWords.Unanswered(a))
        {
            new RowList(new ListRow(new Avatar("") { IconName = icon, Cat = cat, Square = true }, new Text(question), new T(a.Gone ? "ask.gone" : "ask.cannot"))) { Variant = ListVariant.Tray }.Write(ref h);
            return;
        }
        var left = new List<IComponent>();
        var right = new List<IComponent>();
        if (a.Months.Count > 0) left.Add(new ResultPart("ask.months", Columns(h, a, cat)));
        if (a.Contracts.Count > 1)
        {
            var other = new List<(string, IComponent?)>();
            foreach (var s in a.Contracts.Skip(1)) other.Add(("ask.per_month", new Text(PlanText.Money(h, PlanText.Num(s.PerMonth), s.Currency))));
            left.Add(new ResultPart("ask.currencies", new ResultFacts(other)));
        }
        var rows = new List<ResultRow>();
        foreach (var x in a.Bookings) rows.Add(new ResultRow(null, new Text(x.Who), When(h, x), new Text(PlanText.Money(h, x.Amount, x.Currency)), "/bookings/" + x.Id.ToString("D")));
        // the ways to all of them are the last rows
        static ResultRow Way(string href, string key) => new(null, new T(key), null, null, href);
        if (a.Plan.Kind == AskPlan.Contracts) rows.Add(Way("/contracts", "ask.to_contracts"));
        if (a.Query is { } query) rows.Add(Way(BookingsAddress.Href("/overview", query), "ask.all"));
        if (a.SecondQuery is { } second) rows.Add(Way(BookingsAddress.Href("/overview", second), "ask.all_before"));
        if (a.Bookings.Count > 0) right.Add(new ResultPart(a.Plan.Kind == AskPlan.Largest ? "ask.bookings.largest" : "ask.bookings", new ResultRows(rows)) { Bare = true });
        else right.Add(new ResultRows(rows));

        var label = "ask.figure." + a.Plan.Kind;
        var figure = AskWords.Figure(h, a);
        var under = Under(h, a);
        var head = new Piece((ref Html w) =>
        {
            w.Use(AskPage.Css);
            w.Open(Tag.Section); w.Class("card"u8); w.Class("pad"u8); w.Class("ask-answer"u8);
            w.Open(Tag.Div); w.Class("ask-text"u8);
            w.Open(Tag.H2); w.Text(question); w.Close(Tag.H2);
            new Muted(new Text(AskWords.Understood(w, a))).Write(ref w);
            w.Close(Tag.Div);
            new FigureHead(icon, cat, w.Plain(label), figure, under).Write(ref w);
            w.Close(Tag.Section);
        });
        new ResultScreen(head, [.. left], [.. right]).Write(ref h);
        if (a.Others > 0)
        {
            var others = (int)Math.Min(a.Others, int.MaxValue);
            new Muted(new Piece((ref Html w) => w.Plural("overview.other_currencies", others))).Write(ref h);
        }
    }

    private static IComponent? When(in Html h, AskBooking x)
    {
        var day = x.Day is { } d ? PlanText.Day(d) : "";
        if (x.Repaid is not { } repaid) return day.Length == 0 ? null : new Text(day);
        var why = h.Plain("booking.repaid").Replace("{principal}", PlanText.Money(h, repaid, x.Currency), StringComparison.Ordinal);
        return new Text(day.Length == 0 ? why : day + " · " + why);
    }

    /// <summary>The words under the figure.</summary>
    private static string Under(in Html h, AskAnswer a)
    {
        if (a.Figure is null) return h.Plain("ask.nothing");
        var count = (int)Math.Min(a.Count, int.MaxValue);
        switch (a.Plan.Kind)
        {
            case AskPlan.Compare:
                var more = AskWords.Spent(a, a.Figure.Value) - AskWords.Spent(a, a.Second);
                return h.Plain("ask.before").Replace("{amount}", AskWords.Money(h, a, a.Second), StringComparison.Ordinal) + " · "
                    + h.Plain(more > 0 ? "ask.more_by" : "ask.less_by").Replace("{amount}", PlanText.Money(h, Math.Abs(more), a.Currency), StringComparison.Ordinal);
            case AskPlan.AverageMonth:
                return h.Plain("ask.average_of").Replace("{total}", AskWords.Money(h, a, a.Total), StringComparison.Ordinal).Replace("{n}", a.Span.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            case AskPlan.Largest or AskPlan.Latest:
                return AskWords.Who(h, a.Bookings[0]);
            case AskPlan.Contracts:
                return AskWords.Count(h, "ask.contracts", count);
            default:
                return AskWords.Count(h, "analysis.bookings", count);
        }
    }

    private Piece Columns(in Html h, AskAnswer a, int cat)
    {
        var points = new BaseChartPoint[a.Months.Count];
        for (var i = 0; i < points.Length; i++)
        {
            var (month, sum) = a.Months[i];
            points[i] = new(BudgetPieces.ShortMonth(h, month), [(double)Math.Abs(sum)], month.ToString("yyyy-MM", CultureInfo.InvariantCulture));
        }
        var language = h.Texts.Language;
        var currency = a.Currency;
        return new Piece((ref Html w) => new Chart(id, [ChartSeries.Keyed("overview.sum") with { Cat = cat }], points) { Kind = ChartKind.Bars, Format = v => PlanText.Whole(language, (decimal)v, currency) }.Write(ref w));
    }
}

/// <summary>The ready questions as tiles, each with its figure and one line that says something more; a tile opens the large result.</summary>
internal sealed class AskTiles(string look, IReadOnlyList<AskPage.Shown> shown) : IComponent
{
    public void Write(ref Html h)
    {
        var tiles = new List<FigureTile>();
        foreach (var s in shown)
        {
            var a = s.Answer;
            var (icon, cat) = AskPage.Sign(s.Ready);
            var (line, tone, arrow) = Line(h, a);
            tiles.Add(new FigureTile(icon, cat, h.Plain("ask.ready." + s.Ready), AskWords.Figure(h, a), line, AskPage.Href(look, ready: s.Ready)) { Tone = tone, Arrow = arrow });
        }
        foreach (var row in tiles.Chunk(3)) new FigureTiles(row).Write(ref h);
    }

    private static (string Line, string Tone, int Arrow) Line(in Html h, AskAnswer a)
    {
        switch (a.Plan.Kind)
        {
            case AskPlan.Largest or AskPlan.Latest:
                return (AskWords.Who(h, a.Bookings[0]), "", 0);
            case AskPlan.Compare:
                var more = AskWords.Spent(a, a.Figure!.Value) - AskWords.Spent(a, a.Second);
                var before = h.Plain("ask.tile.before").Replace("{day}", AnalysisWords.Day(h, a.Plan.CompareTo!.Value), StringComparison.Ordinal)
                    .Replace("{amount}", PlanText.Whole(h.Texts.Language, AskWords.Spent(a, a.Second), a.Currency), StringComparison.Ordinal);
                return (before, more > 0 ? "danger" : more < 0 ? "ok" : "", Math.Sign(more));
            case AskPlan.AverageMonth:
                return (AskWords.Count(h, "ask.tile.average", a.Span), "", 0);
            case AskPlan.Contracts:
                return (AskWords.Count(h, "ask.contracts", (int)Math.Min(a.Count, int.MaxValue)), "", 0);
            default:
                return (h.Plain("ask.tile.year"), "", 0);
        }
    }
}
