using Base.Core;
using Base.Service;
using Finance.Banks;
using Finance.Rates;
using Finance.Setup;

namespace Finance.Services;

/// <summary>What the installation says that the first step shows: the address the bank returns to and whether it is https, the rates, whether a FinTS product id is set.</summary>
public sealed record SetupInstall(string RedirectUrl, bool Https, bool RatesOn, bool FintsProduct);

/// <summary>Everything the setup pages show, read live in one call: the way the person chose, what exists (the checks), the installation and the application's id and state (never the key).</summary>
public sealed record SetupView(string? Way, SetupFacts Facts, SetupInstall Install, LegalUrls? Legal, string? AppId, string? Environment, bool? EbActive);

/// <summary>The guided setup in one read (docs/PAGES.md, Einrichtung): the person's chosen way and the facts that make a step done, computed from what exists, in one trip; the input says whether the installation is read too (the page of the first step) or only the facts (the checks of the frame). Nothing of a key is read.</summary>
[NoTool("the guided setup is a page for the person")]
public sealed class ReadSetup(BankConfig banks, RatesConfig rates, ILegalLinks legal) : Service<bool, SetupView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<SetupView>> Run(Call<bool> c)
    {
        var batch = c.Sql.Batch();
        var row = batch.Add("select way from setup_progress where user_id = $1", r => r.IsDBNull(0) ? null : r.GetString(0), c.UserId);
        var profile = batch.Add("select app_id, environment, active from bank_profiles where user_id = $1", r => (r.GetString(0), r.GetString(1), r.GetBoolean(2)), c.UserId);
        var fints = batch.Add("select 1 from bank_connections where user_id = $1 and provider = 'fints' and state not in ('connecting', 'removed') limit 1", r => r.GetInt32(0), c.UserId);
        var bank = batch.Add(
            """
            select 1 from bank_connections c where c.user_id = $1 and c.state not in ('connecting', 'removed')
              and exists (select 1 from bank_accounts a where a.user_id = c.user_id and a.connection_id = c.id and a.account_id is not null) limit 1
            """, r => r.GetInt32(0), c.UserId);
        var import = batch.Add("select 1 from import_runs where user_id = $1 and state = 'applied' limit 1", r => r.GetInt32(0), c.UserId);
        await batch.RunAsync(c.Ct);

        var way = row.Items.Count > 0 ? row.Items[0] : null;
        var urls = await legal.ForAsync(c.UserId, c.Ct);
        var (appId, environment, active) = profile.Items.Count > 0 ? (profile.Items[0].Item1, profile.Items[0].Item2, (bool?)profile.Items[0].Item3) : (null, null, null);
        var facts = new SetupFacts(urls is not null, profile.Items.Count > 0, active == true, fints.Items.Count > 0, bank.Items.Count > 0, import.Items.Count > 0);
        // the checks of the frame ask only for the facts (every step asks, several times a view); the page of the first step also wants the installation
        var install = !c.In ? new SetupInstall("", false, false, false) : await InstallAsync(c.Ct);
        return new SetupView(way, facts, install, urls, appId, environment, active);
    }

    private async ValueTask<SetupInstall> InstallAsync(CancellationToken ct)
    {
        var redirect = await banks.RedirectUrlAsync(ct);
        return new SetupInstall(redirect, redirect.StartsWith("https://", StringComparison.Ordinal), await rates.EnabledAsync(ct), (await banks.FintsProductIdAsync(ct)).Length > 0);
    }
}

/// <summary>Saves the way the person chose (Enable Banking, FinTS or both) in their own row (DATA-03). The old marks (skipped, confirmed, dismissed) are no longer written: the base's frame keeps them.</summary>
[NoTool("the guided setup is a page for the person")]
public sealed class SaveSetupWay(TimeProvider time) : Service<string?, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write);

    protected override Error? Validate(string? input)
    {
        var v = new Validator();
        v.OneOf("way", input, [.. SetupSteps.Ways]);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<string?> c)
    {
        var now = time.GetUtcNow();
        await c.Tx.ExecAsync("insert into setup_progress (user_id, way, created_at, updated_at) values ($1, $3, $2, $2) on conflict (user_id) do update set way = excluded.way, updated_at = excluded.updated_at", c.Ct, c.UserId, now, c.In);
        return new None();
    }
}
