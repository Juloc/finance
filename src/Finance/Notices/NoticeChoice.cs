using System.Globalization;
using System.Text.Json;
using Finance.Forecast;
using Finance.Rates;

namespace Finance.Notices;

/// <summary>What a person wants to be told about (<c>notices.choice</c>): the kinds that are switched off, from which amount a debit is a large one (the report currency; <see cref="Larges"/> says it for other currencies in their own money), how long before
/// a cancellation is reminded of (<see cref="Reminders"/>), whether what the money must reach for is told as soon as the salary is there, and how many days before it is told (again).</summary>
public sealed record NoticeChoice(IReadOnlyList<string>? Off = null, decimal Large = NoticeChoice.UsualLarge, IReadOnlyList<int>? Remind = null, bool Early = true, int NearDays = 3,
    IReadOnlyDictionary<string, decimal>? Larges = null)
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
    public const string Short = "short", Debit = "debit", Budget = "budget", Owed = "owed", Rare = "rare", Contract = "contract", Price = "price", Bank = "bank";
    public static readonly string[] Kinds = [Short, Debit, Budget, Owed, Rare, Contract, Price, Bank];

    public static readonly NoticeChoice Usual = new();

    /// <summary>More currencies than anybody has accounts in.</summary>
    private const int MostCurrencies = 20;

    /// <summary>Whether a debit of <paramref name="amount"/> (above zero) is a large one: by the amount said for its own currency, else by its worth in the report currency; without a rate it is not known and not told.</summary>
    public bool IsLarge(decimal amount, string currency, RateBook book, string report, DateOnly day) =>
        Larges is not null && Larges.TryGetValue(currency, out var own) ? amount >= own : book.Convert(amount, currency, report, day).Value is { } worth && worth.Amount >= Large;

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
                case "larges":
                    if (p.Value.ValueKind != JsonValueKind.Object) return null;
                    var larges = new Dictionary<string, decimal>(StringComparer.Ordinal);
                    foreach (var x in p.Value.EnumerateObject())
                    {
                        if (x.Value.ValueKind != JsonValueKind.String || ForecastPlay.Figure(x.Value.GetString()!) is not { } own || own <= 0 || !Money.Of(own, x.Name).Ok || larges.Count == MostCurrencies) return null;
                        larges[x.Name] = own;
                    }
                    c = c with { Larges = larges.Count == 0 ? null : larges };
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

    public string Write() => JsonSerializer.Serialize(new Dictionary<string, object> { ["off"] = Off ?? [], ["large"] = Large.ToString(CultureInfo.InvariantCulture), ["remind"] = Reminded, ["early"] = Early, ["owed"] = NearDays,
        ["larges"] = (Larges ?? new Dictionary<string, decimal>()).ToDictionary(l => l.Key, l => l.Value.ToString(CultureInfo.InvariantCulture)) });
}
