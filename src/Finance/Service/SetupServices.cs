using System.Text.Json;
using Base.Core;
using Base.Service;
using Finance.Banks;
using Finance.Rates;
using Finance.Setup;

namespace Finance.Services;

/// <summary>What the installation says that the first step shows: the address the bank returns to and whether it is https, the rates, whether a FinTS product id is set.</summary>
public sealed record SetupInstall(string RedirectUrl, bool Https, bool RatesOn, bool FintsProduct);

/// <summary>Everything the setup shows, read live in one call: what the person chose, what exists (the checks), the installation and the application's id and state (never the key).</summary>
public sealed record SetupView(SetupMarks Marks, SetupFacts Facts, SetupInstall Install, LegalUrls? Legal, string? AppId, string? Environment, bool? EbActive);

/// <summary>One change of the setup: "way" (with <see cref="Way"/>), "skip" or "confirm" (with <see cref="Step"/>), "dismiss", "reopen" or "start".</summary>
public sealed record SetupChange(string? Do, string? Step = null, string? Way = null);

/// <summary>The guided setup in one read (docs/PAGES.md, Einrichtung): the person's own row and the facts that make a step done, computed from what exists, in one trip. Nothing of a key is read.</summary>
[NoTool("the guided setup is a page for the person")]
public sealed class ReadSetup(BankConfig banks, RatesConfig rates, ILegalLinks legal) : Service<None, SetupView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<SetupView>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var row = batch.Add("select way, marks::text, dismissed from setup_progress where user_id = $1", r => (r.IsDBNull(0) ? null : r.GetString(0), r.GetString(1), r.GetBoolean(2)), c.UserId);
        var profile = batch.Add("select app_id, environment, active from bank_profiles where user_id = $1", r => (r.GetString(0), r.GetString(1), r.GetBoolean(2)), c.UserId);
        var fints = batch.Add("select 1 from bank_connections where user_id = $1 and provider = 'fints' and state not in ('connecting', 'removed') limit 1", r => r.GetInt32(0), c.UserId);
        var bank = batch.Add(
            """
            select 1 from bank_connections c where c.user_id = $1 and c.state not in ('connecting', 'removed')
              and exists (select 1 from bank_accounts a where a.user_id = c.user_id and a.connection_id = c.id and a.account_id is not null) limit 1
            """, r => r.GetInt32(0), c.UserId);
        var import = batch.Add("select 1 from import_runs where user_id = $1 and state = 'applied' limit 1", r => r.GetInt32(0), c.UserId);
        await batch.RunAsync(c.Ct);

        var marks = SetupMarks.None;
        if (row.Items.Count > 0)
        {
            var (way, json, dismissed) = row.Items[0];
            marks = new SetupMarks(way, JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [], dismissed, true);
        }
        var redirect = await banks.RedirectUrlAsync(c.Ct);
        var urls = await legal.ForAsync(c.UserId, c.Ct);
        var (appId, environment, active) = profile.Items.Count > 0 ? (profile.Items[0].Item1, profile.Items[0].Item2, (bool?)profile.Items[0].Item3) : (null, null, null);
        var facts = new SetupFacts(urls is not null, profile.Items.Count > 0, active == true, fints.Items.Count > 0, bank.Items.Count > 0, import.Items.Count > 0);
        var install = new SetupInstall(redirect, redirect.StartsWith("https://", StringComparison.Ordinal), await rates.EnabledAsync(c.Ct), (await banks.FintsProductIdAsync(c.Ct)).Length > 0);
        return new SetupView(marks, facts, install, urls, appId, environment, active);
    }
}

/// <summary>Writes the person's own row of the setup: the way, a step marked "skipped" or "confirmed", the reminder dismissed or brought back. Only the person's own row (DATA-03).</summary>
[NoTool("the guided setup is a page for the person")]
public sealed class SaveSetup(TimeProvider time) : Service<SetupChange, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write);

    protected override Error? Validate(SetupChange input)
    {
        var v = new Validator();
        switch (input.Do)
        {
            case "start" or "dismiss" or "reopen": break;
            case "way": v.OneOf("way", input.Way, [.. SetupSteps.Ways]); break;
            case "skip" or "confirm": if (!SetupSteps.Known(input.Step) || input.Step == SetupSteps.End) v.Fail("step", Validator.NotValid); break;
            default: v.Fail("do", Validator.NotValid); break;
        }
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<SetupChange> c)
    {
        var now = time.GetUtcNow();
        await c.Tx.ExecAsync("insert into setup_progress (user_id, created_at, updated_at) values ($1, $2, $2) on conflict (user_id) do nothing", c.Ct, c.UserId, now);
        var (set, args) = c.In.Do switch
        {
            "way" => ("way = $3", new object?[] { c.UserId, now, c.In.Way }),
            "skip" => ("marks = marks || jsonb_build_object($3::text, 'skipped')", [c.UserId, now, c.In.Step]),
            "confirm" => ("marks = marks || jsonb_build_object($3::text, 'confirmed')", [c.UserId, now, c.In.Step]),
            "dismiss" => ("dismissed = true", [c.UserId, now]),
            "reopen" => ("dismissed = false", [c.UserId, now]),
            _ => ("dismissed = dismissed", [c.UserId, now]),
        };
        await c.Tx.ExecAsync($"update setup_progress set {set}, updated_at = $2 where user_id = $1", c.Ct, args);
        return new None();
    }
}
