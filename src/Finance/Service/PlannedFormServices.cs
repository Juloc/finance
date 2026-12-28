using System.Text.Json;
using Base.Core;
using Base.Service;
using Base.Web.Settings;

namespace Finance.Services;

/// <summary>Which version of the form of a planned payment the person sees (1 or 2). Only an administrator can choose; everybody else has version 1.</summary>
public static class PlannedFormVersion
{
    public const string Key = "planned.form";

    /// <summary>1 or 2, for a form, the service and a restore; anything else is no value.</summary>
    public static string? Normalize(JsonElement value) => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) && n is 1 or 2 ? value.GetRawText() : null;
}

public sealed record PlannedFormChoice(int Version);

[NoTool("how a form of the page looks, chosen by an administrator")]
public sealed class ReadPlannedForm(SettingRules rules) : Service<None, PlannedFormChoice>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Admin);

    protected override async ValueTask<Result<PlannedFormChoice>> Run(Call<None> c) =>
        new PlannedFormChoice((await c.Sql.PersonAsync(rules, c.UserId, c.Ct)).GetValueOrDefault(PlannedFormVersion.Key) == "2" ? 2 : 1);
}

[NoTool("how a form of the page looks, chosen by an administrator")]
public sealed class ChoosePlannedForm : Service<PlannedFormChoice, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Admin) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<PlannedFormChoice> c)
    {
        await c.Tx.ExecAsync("insert into user_settings (user_id, key, value) values ($1, $2, $3::text::jsonb) on conflict (user_id, key) do update set value = excluded.value, updated_at = now()", c.Ct,
            c.UserId, PlannedFormVersion.Key, c.In.Version == 2 ? "2" : "1");
        return new None();
    }
}
