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
[Page("/ask", FinanzenHost.Perm.Read)]
[Budget(Calls = 3, Trips = 20)]
public sealed class AskPage(ReadAsk read, AskInWords start, ForgetAsk forget, AnswerAsk answer, ReadJob readJob) : Page
{
    /// <summary>The questions the conversation shows with their answers; earlier ones are rows above it.</summary>
    public const int Talked = 5;

    private AskState _state = null!;
    private string _look = "a";
    private bool _write;
    private (Guid Id, JobView? View)? _job;
    private readonly List<Shown> _answers = [];
    private Shown? _chosen;
    private string? _chosenKey;

    /// <summary>One question with its answer: of the person (<see cref="Entry"/>) or ready (<see cref="Ready"/>).</summary>
    internal sealed record Shown(string? Entry, string? Ready, string? Question, AskAnswer Answer);

    public static string Href(string look, string? entry = null, string? ready = null, Guid? job = null)
    {
        string?[] parts = [look == "a" ? null : "look=" + look, entry is null ? null : "q=" + Uri.EscapeDataString(entry), ready is null ? null : "ready=" + Uri.EscapeDataString(ready), job is { } j ? "job=" + j.ToString("D") : null];
        return parts.All(p => p is null) ? "/ask" : "/ask?" + string.Join('&', parts.Where(p => p is not null));
    }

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

        var chosen = c.Query("q") is { } id && _state.History.Find(id) is { } entry ? (Entry: entry.Id, Ready: (string?)null, Question: (string?)entry.Question, entry.Plan)
            : c.Query("ready") is { } key && _state.Ready.FirstOrDefault(x => x.Key == key) is { } ready ? (Entry: (string?)null, Ready: (string?)ready.Key, Question: (string?)null, ready.Plan)
            : ((string? Entry, string? Ready, string? Question, AskPlan Plan)?)null;
        List<(string? Entry, string? Ready, string? Question, AskPlan Plan)> wanted = [];
        if (_look == "b") wanted.AddRange(_state.History.Entries.Take(Talked).Reverse().Select(e => ((string?)e.Id, (string?)null, (string?)e.Question, e.Plan)));
        if (_look == "c") wanted.AddRange(_state.Ready.Select(x => ((string?)null, (string?)x.Key, (string?)null, x.Plan)));
        _chosenKey = chosen is { } one ? one.Entry ?? one.Ready : null;
        // in the conversation a chosen one that stands there already is not said twice
        if (chosen is { } want && !(_look == "b" && wanted.Any(w => w.Entry is not null && w.Entry == want.Entry))) wanted.Add(want);
        if (wanted.Count == 0) return;
        var answers = await c.Run(answer, new AskPlans([.. wanted.Select(w => w.Plan)]));
        if (!answers.Ok) { c.Fail(answers.Error!); return; }
        _answers.AddRange(wanted.Select((w, i) => new Shown(w.Entry, w.Ready, w.Question, answers.Value[i])));
        _chosen = chosen is null || _look == "b" ? null : _answers[^1];
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var here = Href(_look);
        switch (form.Get("do"))
        {
            case "forget":
            {
                var done = await c.Run(forget, new AskForget(form.Get("id")));
                return done.Ok ? PageResult.Redirect(here, "ask.forgotten") : PageResult.Fail(done.Error!);
            }
            case "forgetall":
            {
                var done = await c.Run(forget, new AskForget(null));
                return done.Ok ? PageResult.Redirect(here, "ask.forgotten_all") : PageResult.Fail(done.Error!);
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
            new Button("ask.send", ButtonKind.Primary) { IconName = Ic.Right });
        var earlier = _state.History.Entries;
        if (_write && earlier.Count > 0) page.Add(new ActionBar(null, null, new PostButton(Href(_look), "ask.forget_all") { IconName = Ic.Trash, Kind = ButtonKind.QuietDanger, Fields = [("do", "forgetall")] }));
        var running = _job is { } j ? JobAddress.Region(j.Id, j.View, Href(_look), Href(_look)) : null;
        if (_look == "b") Conversation(page, field, running);
        else
        {
            if (_write) page.Add(field);
            AiLine(page);
            if (running is not null) page.Add(running);
            if (_chosen is { } chosen) page.Add(new AskResult(chosen, "ask-chosen"));
            if (_look == "c") page.Add(new AskTiles(_look, _answers.Where(a => a.Ready is not null).Take(_state.Ready.Count).ToList()));
            else page.Add(Ready());
            if (earlier.Count > 0) { page.Add(new BlockTitle(new T("ask.earlier"))); page.Add(Rows(earlier)); }
        }
    }

    private void Conversation(PageBody page, Form field, IComponent? running)
    {
        var older = _state.History.Entries.Skip(Talked).ToList();
        if (older.Count > 0) { page.Add(new BlockTitle(new T("ask.earlier"))); page.Add(Rows(older)); }
        for (var i = 0; i < _answers.Count; i++) page.Add(new AskResult(_answers[i], "ask-" + i.ToString(CultureInfo.InvariantCulture)) { Key = _write && _answers[i].Entry is { } id ? Forget(id) : null });
        if (running is not null) page.Add(running);
        page.Add(Ready());
        AiLine(page);
        if (_write) page.Add(field);
    }

    private void AiLine(PageBody page)
    {
        if (!_state.Ai) page.Add(new RowList(new ListRow(new Avatar("") { IconName = Ic.Spark, Square = true }, new T("ask.no_ai"), new T("ask.no_ai_sub")) { Href = AiCard.Address + "?next=" + Uri.EscapeDataString(Href(_look)) }) { Variant = ListVariant.Tray });
    }

    private RowList Ready() => new([.. _state.Ready.Select(r => (IComponent)new ListRow(new Avatar("") { IconName = Ic.Spark, Square = true }, new T("ask.ready." + r.Key), null) { Href = Href(_look, ready: r.Key), Current = r.Key == _chosenKey })]) { Variant = ListVariant.Tray, Two = true };

    private IComponent Forget(string id) => new PostButton(Href(_look), "ask.forget") { IconName = Ic.Trash, Kind = ButtonKind.Quiet, Mini = true, Fields = [("do", "forget"), ("id", id)] };

    private RowList Rows(IEnumerable<AskEntry> entries) => new([.. entries.Select(e =>
    {
        IComponent open = new LinkButton(Href(_look, e.Id), "ask.open", ButtonKind.Tonal) { IconName = Ic.Right };
        return (IComponent)new ListRow(null, new Text(e.Question), null, new RowEnd(_write ? [open, Forget(e.Id)] : [open])) { Current = e.Id == _chosenKey };
    })]) { Variant = ListVariant.Tray };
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

    public static string Figure(in Html h, AskAnswer a) => a.Figure is { } f ? PlanText.Money(h, f, a.Currency) : "–";

    public static string Earlier(in Html h, AskAnswer a) => PlanText.Money(h, a.Second, a.Currency);
}

/// <summary>One answer as a large result: the figure, what was understood, its months, the bookings and the way to all of them.</summary>
internal sealed class AskResult(AskPage.Shown shown, string id) : IComponent
{
    /// <summary>A key under the answer (forget this question).</summary>
    public IComponent? Key { get; init; }

    public void Write(ref Html h)
    {
        var a = shown.Answer;
        var question = shown.Question ?? h.Plain("ask.ready." + shown.Ready);
        var sign = new Avatar("") { IconName = Ic.Spark, Square = true };
        if (a.Plan.Kind == AskPlan.Nothing || a.Gone)
        {
            new RowList(new ListRow(sign, new Text(question), new T(a.Gone ? "ask.gone" : "ask.cannot"), Key is null ? [] : [new RowEnd(Key)])) { Variant = ListVariant.Tray }.Write(ref h);
            return;
        }
        var facts = new List<IComponent>();
        var links = new List<IComponent>();
        if (a.Months.Count > 0) facts.Add(new ResultPart("ask.months", Columns(h, a)));
        if (a.Contracts.Count > 1)
        {
            var other = new List<(string, IComponent?)>();
            foreach (var s in a.Contracts.Skip(1)) other.Add(("ask.per_month", new Text(PlanText.Money(h, PlanText.Num(s.PerMonth), s.Currency))));
            facts.Add(new ResultPart("ask.currencies", new ResultFacts(other)));
        }
        if (a.Bookings.Count > 0)
        {
            var rows = new List<ResultRow>();
            foreach (var x in a.Bookings) rows.Add(new ResultRow(null, new Text(x.Who), When(h, x), new Text(PlanText.Money(h, x.Amount, x.Currency)), "/bookings/" + x.Id.ToString("D")));
            facts.Add(new ResultPart(a.Plan.Kind == AskPlan.Largest ? "ask.bookings.largest" : "ask.bookings", new ResultRows(rows)) { Bare = true });
        }
        if (a.Plan.Kind == AskPlan.Contracts) links.Add(new LinkButton("/contracts", "ask.to_contracts", ButtonKind.Quiet) { IconName = Ic.Right });
        if (a.Query is { } query) links.Add(new LinkButton(BookingsAddress.Href("/overview", query), "ask.all", ButtonKind.Quiet) { IconName = Ic.Right });
        if (a.SecondQuery is { } second) links.Add(new LinkButton(BookingsAddress.Href("/overview", second), "ask.all_before", ButtonKind.Quiet) { IconName = Ic.Right });
        if (Key is not null) links.Add(Key);
        new ResultScreen(new ResultHead(sign, question, new Text(AskWords.Understood(h, a)), Figures(h, a)), [.. facts], [.. links]).Write(ref h);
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

    private static ResultFigure[] Figures(in Html h, AskAnswer a)
    {
        static IComponent Say(string text) => new Text(text);
        var label = "ask.figure." + a.Plan.Kind;
        if (a.Figure is null) return [new(label, Say("–"), new T("ask.nothing"))];
        var figure = Say(AskWords.Figure(h, a));
        var count = (int)Math.Min(a.Count, int.MaxValue);
        switch (a.Plan.Kind)
        {
            case AskPlan.Compare:
                var more = Math.Abs(a.Figure.Value) - Math.Abs(a.Second);
                return [new(label, figure), new("ask.figure.before", Say(AskWords.Earlier(h, a))), new(more > 0 ? "ask.figure.more" : "ask.figure.less", Say(PlanText.Money(h, Math.Abs(more), a.Currency)))];
            case AskPlan.AverageMonth:
                return [new(label, figure, Say(h.Plain("ask.average_of").Replace("{total}", PlanText.Money(h, a.Total, a.Currency), StringComparison.Ordinal).Replace("{n}", a.Span.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)))];
            case AskPlan.Largest or AskPlan.Latest:
                var first = a.Bookings[0];
                return [new(label, figure, Say(first.Who + (first.Day is { } day ? " · " + PlanText.Day(day) : "")))];
            case AskPlan.Contracts:
                return [new(label, figure, new Piece((ref Html w) => w.Plural("ask.contracts", count)))];
            default:
                return [new(label, figure, new Piece((ref Html w) => w.Plural("analysis.bookings", count)))];
        }
    }

    private Piece Columns(in Html h, AskAnswer a)
    {
        var points = new BaseChartPoint[a.Months.Count];
        for (var i = 0; i < points.Length; i++)
        {
            var (month, sum) = a.Months[i];
            points[i] = new(BudgetPieces.ShortMonth(h, month), [(double)Math.Abs(sum)], month.ToString("yyyy-MM", CultureInfo.InvariantCulture));
        }
        var language = h.Texts.Language;
        var currency = a.Currency;
        return new Piece((ref Html w) => new Chart(id, [ChartSeries.Keyed("overview.sum", -1, "neutral")], points) { Kind = ChartKind.Bars, Format = v => PlanText.Whole(language, (decimal)v, currency) }.Write(ref w));
    }
}

/// <summary>The ready questions as tiles, each with its answer; a tile opens the large result.</summary>
internal sealed class AskTiles(string look, IReadOnlyList<AskPage.Shown> shown) : IComponent
{
    public void Write(ref Html h)
    {
        var tiles = new List<FigureTile>();
        foreach (var s in shown)
        {
            var sub = s.Answer.Plan.Kind == AskPlan.Compare
                ? h.Plain("ask.before").Replace("{amount}", AskWords.Earlier(h, s.Answer), StringComparison.Ordinal)
                : AskWords.Understood(h, s.Answer);
            tiles.Add(new FigureTile(Ic.Spark, tiles.Count % 8 + 1, h.Plain("ask.ready." + s.Ready), AskWords.Figure(h, s.Answer), sub, AskPage.Href(look, ready: s.Ready)));
        }
        foreach (var row in tiles.Chunk(3)) new FigureTiles(row).Write(ref h);
    }
}
