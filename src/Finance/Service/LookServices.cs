using System.Text.Json;
using Base.Core;
using Base.Service;
using Base.Web.Settings;

namespace Finance.Services;

/// <summary>
/// The looks A, B and C a page or a card is offered in until the owner has chosen one (PAGES.md). Only an administrator sees the switch and can choose; everybody else has A. One setting holds the choice of every page:
/// <c>{"free": "b"}</c>. When a look is chosen for good, its name goes out of <see cref="All"/>; what is still stored for it is then ignored.
/// </summary>
public static class Looks
{
    public const string Key = "looks";
    public const char First = 'a';

    public const string FreeCard = "free-card", Free = "free", OwedCard = "owed-card", Owed = "owed", BudgetForm = "budget-form", PlannedForm = "planned-form", Counting = "counting", Tidy = "tidy", TidyList = "tidy-list", History = "history", Ai = "ai", BudgetOffers = "budget-offers", Notices = "notices";

    /// <summary>What is offered in more than one look now.</summary>
    public static readonly string[] All = [FreeCard, Free, OwedCard, Owed, BudgetForm, PlannedForm, Counting, Tidy, TidyList, History, Ai, BudgetOffers, Notices];

    public static bool Valid(string? look) => look is "a" or "b" or "c";

    /// <summary>The rule of the setting: an object of names and looks, or null when it is not valid. A name that is no longer offered stays valid, so an old backup can be read.</summary>
    public static string? Normalize(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) return null;
        var n = 0;
        foreach (var p in value.EnumerateObject())
            if (++n > 40 || p.Name.Length is 0 or > 30 || p.Value.ValueKind != JsonValueKind.String || !Valid(p.Value.GetString())) return null;
        return value.GetRawText();
    }

    /// <summary>The look of one page or card in the stored setting; A when nothing is stored.</summary>
    public static char Of(string? json, string what)
    {
        if (json is null) return First;
        try { using var d = JsonDocument.Parse(json); return d.RootElement.ValueKind == JsonValueKind.Object && d.RootElement.TryGetProperty(what, out var v) && v.ValueKind == JsonValueKind.String && Valid(v.GetString()) ? v.GetString()![0] : First; }
        catch (JsonException) { return First; }
    }
}

/// <summary>The stored looks of an administrator.</summary>
public sealed record LookSet(string? Json)
{
    public char this[string what] => Looks.Of(Json, what);
}

[NoTool("how a page looks, chosen by an administrator")]
public sealed class ReadLooks(SettingRules rules) : Service<None, LookSet>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Admin);

    protected override async ValueTask<Result<LookSet>> Run(Call<None> c) => new LookSet((await c.Sql.PersonAsync(rules, c.UserId, c.Ct)).GetValueOrDefault(Looks.Key));
}

public sealed record LookChoice(string What, string Look);

[NoTool("how a page looks, chosen by an administrator")]
public sealed class ChooseLook : Service<LookChoice, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Admin) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<LookChoice> c)
    {
        if (!Looks.All.Contains(c.In.What) || !Looks.Valid(c.In.Look)) return Error.Invalid("invalid", "Unknown look.");
        await c.Tx.ExecAsync("insert into user_settings (user_id, key, value) values ($1, $2, jsonb_build_object($3::text, $4::text)) on conflict (user_id, key) do update set value = user_settings.value || excluded.value, updated_at = now()", c.Ct,
            c.UserId, Looks.Key, c.In.What, c.In.Look);
        return new None();
    }
}
