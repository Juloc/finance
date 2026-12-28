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

/// <summary>"Frei bis zum Gehalt" with everything that is taken off. Three trips: the choice with the goals and the transfers for saving, then the plan of the forecast.</summary>
[NoTool("the calculation as a page draws it; the tools read the accounts, the contracts, the budgets and the forecast it is made of")]
public sealed class ReadFree(ForecastService forecast, SettingRules rules, TimeProvider time) : Service<None, FreeView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<FreeView>> Run(Call<None> c)
    {
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var batch = c.Sql.Batch();
        var goals = FreeGoals.Add(batch, c.UserId, today);
        await batch.RunAsync(c.Ct);
        var choice = FreeChoice.Read((await c.Sql.PersonAsync(rules, c.UserId, c.Ct)).GetValueOrDefault(FreeChoice.Key));
        var plan = await forecast.PlanAsync(c.Sql, c.UserId, new(today.AddDays(FreeMoney.SalaryDays), null, null, null, "day", null, AllLiquid: true), c.Ct);
        return new FreeView(FreeMoney.Of(plan, goals.Items(today), goals.Transfers(today), choice), choice);
    }
}

/// <param name="Accounts">Whether each account counts; none when the person changed nothing about them, so they go on following the rule.</param>
public sealed record FreeChange(FreeChoice Choice, IReadOnlyList<(Guid Id, bool On)> Accounts);

/// <summary>Keeps how "Frei" is worked out. An account that is not the person's is refused.</summary>
[NoTool("the person sets on the page what their own figure counts")]
public sealed class SaveFree(TimeProvider time) : Service<FreeChange, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(FreeChange change)
    {
        var input = change.Choice;
        var v = new Validator();
        v.OneOf("until", input.Until, FreeChoice.Ends);
        if (input.Day is < 1 or > 31) v.Fail("day", Validator.OutOfRange);
        if (input.Keep < 0 || input.Keep > Money.Limit) v.Fail("keep", Validator.OutOfRange);
        if (input.Off is { Count: > FreeChoice.MostOff }) v.Fail("off", Validator.OutOfRange);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<FreeChange> c)
    {
        foreach (var (id, on) in c.In.Accounts)
            if (await AccountsWrite.SetCountsAsync(c.Tx, time, c.UserId, id, AccountCounting.Column(AccountCounting.Free)!, on, c.Ct) is null) return Error.NotFound();
        var json = c.In.Choice.Write();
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
