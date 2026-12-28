using System.Globalization;
using System.Text.Json;
using Finance.Forecast;

namespace Finance.Notices;

/// <summary>What a person wants to be told about (<c>notices.choice</c>): the kinds that are switched off, from which amount a debit is a large one (the report currency), how long before
/// a cancellation is reminded of (<see cref="Reminders"/>), whether what the money must reach for is told as soon as the salary is there, and how many days before it is told (again).</summary>
public sealed record NoticeChoice(IReadOnlyList<string>? Off = null, decimal Large = NoticeChoice.UsualLarge, IReadOnlyList<int>? Remind = null, bool Early = true, int NearDays = 3)
{
    public const string Key = "notices.choice";
    public const decimal UsualLarge = 500m;
    public const int MostNearDays = 14;

    /// <summary>The months before the last day to cancel on which it can be said, the earliest first; <see cref="TwoWeeks"/> is the last call.</summary>
    public const int TwoWeeks = 0;
    public static readonly int[] Reminders = [3, 2, 1, TwoWeeks];
    private static readonly int[] UsualReminders = [3, 2, 1];

    public IReadOnlyList<int> Reminded => Remind ?? UsualReminders;

    /// <summary>The first day a reminder is due.</summary>
    public static DateOnly From(DateOnly deadline, int reminder) => reminder == TwoWeeks ? deadline.AddDays(-14) : deadline.AddMonths(-reminder);

    /// <summary>The kinds with a switch of their own, in the order of the page.</summary>
    public const string Short = "short", Debit = "debit", Budget = "budget", Owed = "owed", Contract = "contract", Price = "price", Bank = "bank";
    public static readonly string[] Kinds = [Short, Debit, Budget, Owed, Contract, Price, Bank];

    public static readonly NoticeChoice Usual = new();

    public bool Wants(string kind) => Off is null || !Off.Contains(kind);

    public static string? Normalize(JsonElement value) => Check(value)?.Write();

    /// <summary>A stored choice; one that is not there or not valid is the usual one.</summary>
    public static NoticeChoice Read(string? json)
    {
        if (json is null) return Usual;
        try { using var d = JsonDocument.Parse(json); return Check(d.RootElement) ?? Usual; }
        catch (JsonException) { return Usual; }
    }

    private static NoticeChoice? Check(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) return null;
        var c = Usual;
        foreach (var p in value.EnumerateObject())
            switch (p.Name)
            {
                case "off":
                    if (p.Value.ValueKind != JsonValueKind.Array || p.Value.GetArrayLength() > Kinds.Length) return null;
                    var off = new List<string>();
                    foreach (var x in p.Value.EnumerateArray()) { if (x.ValueKind != JsonValueKind.String || !Kinds.Contains(x.GetString())) return null; off.Add(x.GetString()!); }
                    c = c with { Off = off.Count == 0 ? null : [.. off.Distinct(StringComparer.Ordinal)] };
                    break;
                case "large":
                    if (p.Value.ValueKind != JsonValueKind.String || ForecastPlay.Figure(p.Value.GetString()!) is not { } large || large <= 0) return null;
                    c = c with { Large = large };
                    break;
                case "remind":
                    if (p.Value.ValueKind != JsonValueKind.Array || p.Value.GetArrayLength() > Reminders.Length) return null;
                    var remind = new List<int>();
                    foreach (var x in p.Value.EnumerateArray()) { if (x.ValueKind != JsonValueKind.Number || !x.TryGetInt32(out var m) || !Reminders.Contains(m)) return null; remind.Add(m); }
                    c = c with { Remind = [.. Reminders.Where(remind.Contains)] };
                    break;
                case "early":
                    if (p.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
                    c = c with { Early = p.Value.GetBoolean() };
                    break;
                case "owed":
                    if (Days(p.Value, MostNearDays) is not { } near) return null;
                    c = c with { NearDays = near };
                    break;
                case "cancel": break;      // the one number of days there was before the reminders
                default: return null;
            }
        return c;
    }

    private static int? Days(JsonElement value, int most) => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) && n >= 1 && n <= most ? n : null;

    public string Write() => JsonSerializer.Serialize(new Dictionary<string, object> { ["off"] = Off ?? [], ["large"] = Large.ToString(CultureInfo.InvariantCulture), ["remind"] = Reminded, ["early"] = Early, ["owed"] = NearDays });
}
