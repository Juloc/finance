namespace Finance.Setup;

/// <summary>The steps of the guided setup, in their order (docs/PAGES.md, Einrichtung).</summary>
public static class SetupSteps
{
    public const string Hi = "hi", Way = "way", Legal = "legal", Eb = "eb", Fints = "fints", Bank = "bank", Accounts = "accounts", Import = "import", End = "end";

    public static readonly IReadOnlyList<string> All = [Hi, Way, Legal, Eb, Fints, Bank, Accounts, Import, End];

    public static readonly IReadOnlyList<string> Ways = ["eb", "fints", "both"];

    public static bool Known(string? step) => step is not null && All.Contains(step);
}

/// <summary>What the person chose and marked (the one stored row): the way, the marks "skipped" and "confirmed" by step, and whether the reminder on Start was dismissed. <see cref="Started"/> is false while there is no row.</summary>
public sealed record SetupMarks(string? Way, IReadOnlyDictionary<string, string> Marks, bool Dismissed, bool Started)
{
    public static readonly SetupMarks None = new(null, new Dictionary<string, string>(), false, false);
}

/// <summary>What exists, read live: each fact is the check of one step (nothing here is stored).</summary>
public sealed record SetupFacts(bool LegalDone, bool EbSaved, bool EbActive, bool FintsConnection, bool BankConnected, bool ImportApplied);

public enum StepState { Open, Done, Skipped }

/// <summary>The one place that knows which steps a way shows, when a step is done and where to go on (pure, so it is tested without a page).</summary>
public static class SetupPlan
{
    /// <summary>The steps this way shows: without Enable Banking there is no Datenschutz and no Enable Banking step; without FinTS there is no FinTS step. No way chosen yet is the suggestion (Enable Banking).</summary>
    public static IReadOnlyList<string> Visible(string? way) =>
        [.. SetupSteps.All.Where(s => s switch
        {
            SetupSteps.Legal or SetupSteps.Eb => way is not "fints",
            SetupSteps.Fints => way is "fints" or "both",
            _ => true,
        })];

    /// <summary>A step without a check of its own is done when the person confirmed it (Bevor es losgeht, Konten prüfen); the others are done by what exists.</summary>
    public static StepState State(string step, SetupMarks marks, SetupFacts facts)
    {
        var done = step switch
        {
            SetupSteps.Hi => Marked(marks, step, "confirmed"),
            SetupSteps.Way => marks.Way is not null,
            SetupSteps.Legal => facts.LegalDone,
            SetupSteps.Eb => facts.EbSaved && facts.EbActive,
            SetupSteps.Fints => facts.FintsConnection,
            SetupSteps.Bank => facts.BankConnected,
            SetupSteps.Accounts => Marked(marks, step, "confirmed"),
            SetupSteps.Import => facts.ImportApplied,
            _ => false,
        };
        return done ? StepState.Done : Marked(marks, step, "skipped") ? StepState.Skipped : StepState.Open;
    }

    private static bool Marked(SetupMarks marks, string step, string what) => marks.Marks.TryGetValue(step, out var v) && v == what;

    /// <summary>Whether Weiter works on a step: the steps with a check need it ok; the others (Bevor es losgeht, Wie, Konten prüfen, Ältere Buchungen, Fertig) always.</summary>
    public static bool HasCheck(string step) => step is SetupSteps.Legal or SetupSteps.Eb or SetupSteps.Fints or SetupSteps.Bank;

    public static bool Optional(string step) => step is SetupSteps.Import;

    /// <summary>The steps that count toward "N von M": all shown ones but the last.</summary>
    public static IReadOnlyList<string> Counted(string? way) => [.. Visible(way).Where(s => s != SetupSteps.End)];

    public static int DoneCount(SetupMarks marks, SetupFacts facts) => Counted(marks.Way).Count(s => State(s, marks, facts) == StepState.Done);

    /// <summary>Finished when every shown step but the optional ones and the last is done.</summary>
    public static bool Finished(SetupMarks marks, SetupFacts facts) =>
        Counted(marks.Way).Where(s => !Optional(s)).All(s => State(s, marks, facts) == StepState.Done);

    /// <summary>
    /// The step after <paramref name="current"/> that is not done yet (a step that is done is passed over; the list still opens it); the last step when nothing is left. Used by Weiter and by Später, so a skipped step comes back at the end of the list, not at once.
    /// </summary>
    public static string Next(string current, SetupMarks marks, SetupFacts facts)
    {
        var order = Visible(marks.Way);
        var from = order.ToList().IndexOf(current);
        for (var i = from + 1; i < order.Count; i++)
            if (order[i] == SetupSteps.End || State(order[i], marks, facts) != StepState.Done) return order[i];
        return SetupSteps.End;
    }

    /// <summary>The step before <paramref name="current"/> in the shown order; the same one when it is the first.</summary>
    public static string Previous(string current, string? way)
    {
        var order = Visible(way);
        var at = order.ToList().IndexOf(current);
        return at > 0 ? order[at - 1] : current;
    }

    /// <summary>Where "Weitermachen" leads: the first step that is open, else the first skipped one, else the last step.</summary>
    public static string Resume(SetupMarks marks, SetupFacts facts)
    {
        var order = Visible(marks.Way).Where(s => s != SetupSteps.End).ToList();
        return order.FirstOrDefault(s => State(s, marks, facts) == StepState.Open)
            ?? order.FirstOrDefault(s => State(s, marks, facts) == StepState.Skipped)
            ?? SetupSteps.End;
    }

    /// <summary>The plain-German reason-free way to say what the file name of the key must be: the application id is the file's name without ".pem", a UUID.</summary>
    public static string? AppIdOfFile(string? fileName)
    {
        if (fileName is null) return null;
        var name = Path.GetFileName(fileName.Replace('\\', '/'));
        if (!name.EndsWith(".pem", StringComparison.OrdinalIgnoreCase)) return null;
        var stem = name[..^4];
        return Guid.TryParseExact(stem, "D", out var id) ? id.ToString("D") : null;
    }
}
