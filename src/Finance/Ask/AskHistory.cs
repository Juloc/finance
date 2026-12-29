using System.Text.Json;
using System.Text.Json.Nodes;
using Finance.Accounts;
using Finance.Logic;

namespace Finance.Ask;

/// <summary>A question a person asked, with the plan it was understood as. Never a figure: that is worked out anew whenever it is opened.</summary>
public sealed record AskEntry(string Id, string Question, AskPlan Plan);

/// <summary>
/// The last <see cref="Most"/> questions of a person, the newest first (<c>ask.history</c>). One place checks it (<see cref="Normalize"/>): the rule of the setting, a restore and the reading use it.
/// </summary>
public sealed record AskHistory(IReadOnlyList<AskEntry> Entries)
{
    public const string Key = "ask.history";
    public const int Most = 20, MaxId = 32;

    public static readonly AskHistory Empty = new([]);

    /// <summary>What the last removal took away, so it can be taken back; a new question ends that.</summary>
    public IReadOnlyList<AskEntry> Removed { get; init; } = [];

    /// <summary>A question as it is kept and found again: one line, trimmed, at most <see cref="AskPrompt.MaxQuestion"/> characters.</summary>
    public static string Line(string? question)
    {
        var line = new string([.. (question ?? "").ReplaceLineEndings(" ").Select(c => char.IsControl(c) ? ' ' : c)]).Trim();
        return line.Length <= AskPrompt.MaxQuestion ? line : line[..AskPrompt.MaxQuestion].TrimEnd();
    }

    public AskEntry? Find(string id) => Entries.FirstOrDefault(e => e.Id == id);

    public AskEntry? Same(string question) => Entries.FirstOrDefault(e => string.Equals(e.Question, Line(question), StringComparison.OrdinalIgnoreCase));

    /// <summary>The question on top; the same question asked before goes, and the oldest beyond <see cref="Most"/>.</summary>
    public AskHistory Add(AskEntry entry) => new([.. Entries.Where(e => !string.Equals(e.Question, entry.Question, StringComparison.OrdinalIgnoreCase)).Prepend(entry).Take(Most)]);

    public AskHistory Remove(string id) => Find(id) is { } gone ? new([.. Entries.Where(e => e.Id != id)]) { Removed = [gone] } : this;

    public AskHistory Clear() => Entries.Count == 0 ? this : Empty with { Removed = Entries };

    /// <summary>What was removed comes back in its place: an id is made from the time it was asked, so the newest stands first again.</summary>
    public AskHistory Restore() => Removed.Count == 0 ? this
        : new([.. Entries.Concat(Removed.Where(r => Find(r.Id) is null && Same(r.Question) is null)).OrderByDescending(e => e.Id, StringComparer.Ordinal).Take(Most)]);

    /// <summary>One change under the person's lock, in the caller's transaction, so two changes at once do not lose one.</summary>
    public static async Task<AskHistory> ChangeAsync(IWriteDb db, Guid userId, Func<AskHistory, AskHistory> change, CancellationToken ct)
    {
        await PersonLock.TakeAsync(db, userId, ct);
        var stored = (await db.QueryAsync("select value::text from user_settings where user_id = $1 and key = $2", r => r.GetString(0), ct, userId, Key)).FirstOrDefault();
        var next = change(Read(stored));
        await db.ExecAsync("insert into user_settings (user_id, key, value) values ($1, $2, $3::text::jsonb) on conflict (user_id, key) do update set value = excluded.value, updated_at = now()", ct, userId, Key, next.Write());
        return next;
    }

    public string Write()
    {
        var o = new JsonObject { ["asked"] = Json(Entries) };
        if (Removed.Count > 0) o["removed"] = Json(Removed);
        return o.ToJsonString();
    }

    private static JsonArray Json(IReadOnlyList<AskEntry> entries) => new([.. entries.Select(e => (JsonNode?)new JsonObject { ["id"] = e.Id, ["q"] = e.Question, ["plan"] = e.Plan.Json() })]);

    /// <summary>The rule of the setting: the stored form, or null when it is not valid.</summary>
    public static string? Normalize(JsonElement value) => Check(value)?.Write();

    /// <summary>What is stored; nothing or a text that is not valid is no question, never half a list.</summary>
    public static AskHistory Read(string? json)
    {
        if (json is null) return Empty;
        try { using var d = JsonDocument.Parse(json); return Check(d.RootElement) ?? Empty; }
        catch (JsonException) { return Empty; }
    }

    private static AskHistory? Check(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("asked", out var list) || ReadList(list) is not { } asked) return null;
        var fields = value.EnumerateObject().Count();
        if (fields == 1) return new(asked);
        return fields == 2 && value.TryGetProperty("removed", out var gone) && ReadList(gone) is { } removed ? new AskHistory(asked) { Removed = removed } : null;
    }

    private static List<AskEntry>? ReadList(JsonElement list)
    {
        if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > Most) return null;
        var entries = new List<AskEntry>();
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || item.EnumerateObject().Count() != 3
                || !item.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String || id.GetString() is not { Length: > 0 and <= MaxId } key || !key.All(char.IsAsciiLetterOrDigit)
                || !item.TryGetProperty("q", out var q) || q.ValueKind != JsonValueKind.String || q.GetString() is not { Length: > 0 } question || Line(question) != question
                || !item.TryGetProperty("plan", out var p) || AskPlan.Parse(p, c => c.ValueKind == JsonValueKind.String && Guid.TryParseExact(c.GetString(), "D", out var g) ? g : null) is not { } plan
                || entries.Any(e => e.Id == key)) return null;
            entries.Add(new AskEntry(key, question, plan));
        }
        return entries;
    }
}
