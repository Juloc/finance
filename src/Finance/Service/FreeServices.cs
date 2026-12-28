using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web.Settings;
using Finance.Accounts;
using Finance.Forecast;
using Finance.Free;

namespace Finance.Services;

/// <summary>Which version of "Frei" the person sees on Start (1 or 2). Only an administrator can choose; everybody else has version 1.</summary>
public static class FreeVersion
{
    public const string Key = "free.version";

    public static int Of(string? json) => json == "2" ? 2 : 1;
}

/// <summary>"Frei" with its calculation, and the choice it was worked out with; <see cref="Money"/> null: no account that counts has a balance.</summary>
public sealed record FreeView(FreeMoney? Money, FreeChoice Choice);

/// <summary>"Frei bis zum Gehalt" with everything that is taken off. Three trips: the choice with the goals, then the plan of the forecast.</summary>
[NoTool("the calculation as a page draws it; the tools read the accounts, the contracts, the budgets and the forecast it is made of")]
public sealed class ReadFree(ForecastService forecast, SettingRules rules, TimeProvider time) : Service<None, FreeView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<FreeView>> Run(Call<None> c)
    {
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var batch = c.Sql.Batch();
        var goals = FreeGoals.Add(batch, c.UserId);
        await batch.RunAsync(c.Ct);
        var choice = FreeChoice.Read((await c.Sql.PersonAsync(rules, c.UserId, c.Ct)).GetValueOrDefault(FreeChoice.Key));
        var plan = await forecast.PlanAsync(c.Sql, c.UserId, new(today.AddDays(FreeMoney.SalaryDays), null, null, null, "day", null), c.Ct);
        return new FreeView(FreeMoney.Of(plan, goals.Items(today), choice), choice);
    }
}

/// <summary>Keeps how "Frei" is worked out. An account that is not the person's is refused.</summary>
[NoTool("the person sets on the page what their own figure counts")]
public sealed class SaveFree : Service<FreeChoice, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(FreeChoice input)
    {
        var v = new Validator();
        v.OneOf("until", input.Until, FreeChoice.Ends);
        if (input.Day is < 1 or > 31) v.Fail("day", Validator.OutOfRange);
        if (input.Keep < 0 || input.Keep > Money.Limit) v.Fail("keep", Validator.OutOfRange);
        if (input.Accounts is { Count: > FreeChoice.MostAccounts }) v.Fail("accounts", Validator.OutOfRange);
        if (input.Off is { Count: > FreeChoice.MostOff }) v.Fail("off", Validator.OutOfRange);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<FreeChoice> c)
    {
        if (c.In.Accounts is { Count: > 0 } ids)
        {
            var own = await c.Tx.QueryAsync($"select {AccountStore.Columns} from accounts where user_id = $1 and id = any($2)", AccountStore.Read, c.Ct, c.UserId, ids.ToArray());
            if (ids.Distinct().Any(id => own.All(a => a.Id != id || !ForecastService.Liquid(a)))) return Error.NotFound();
        }
        var json = c.In.Write();
        // what is stored is read by the same rule as everywhere, so nothing goes in that would not come out
        using (var d = System.Text.Json.JsonDocument.Parse(json)) if (FreeChoice.Normalize(d.RootElement) is null) return Error.Invalid("invalid", "The choice is not valid.");
        await c.Tx.ExecAsync("insert into user_settings (user_id, key, value) values ($1, $2, $3::text::jsonb) on conflict (user_id, key) do update set value = excluded.value, updated_at = now()", c.Ct, c.UserId, FreeChoice.Key, json);
        return new None();
    }
}

public sealed record FreeVersionChoice(int Version);

[NoTool("how a page looks, chosen by an administrator")]
public sealed class ChooseFreeVersion : Service<FreeVersionChoice, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Admin) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<FreeVersionChoice> c)
    {
        await c.Tx.ExecAsync("insert into user_settings (user_id, key, value) values ($1, $2, $3::text::jsonb) on conflict (user_id, key) do update set value = excluded.value, updated_at = now()", c.Ct,
            c.UserId, FreeVersion.Key, c.In.Version == 2 ? "2" : "1");
        return new None();
    }
}
