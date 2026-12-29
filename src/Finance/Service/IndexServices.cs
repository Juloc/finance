using Base.Core;
using Base.Service;
using Finance.Accounts;
using Finance.Depot;
using Finance.Logic;
using Finance.Rates;

namespace Finance.Services;

public sealed record IndexQuery(Guid Id);
/// <summary>Why the figures of the index are not there yet: its prices are being fetched, or the source is switched off, or it answered with this code.</summary>
public sealed record IndexView(Guid AccountId, string Name, string Currency, IndexFund? Fund, IndexComparison? Comparison, bool Fetching = false, bool SourceOff = false, string? PriceError = null);
public sealed record IndexChoiceInput(string? Fund);

/// <summary>What a depot would be worth if the same money had gone into the index fund the person chose. An account that is no depot of theirs is "not found"; without a choice there are no figures.</summary>
// stopgap (move to base 1.0): see ReadDepots
[NoTool("feeds the comparison page; the depot and its returns have their own tools")]
public sealed class ReadIndexCompare(AccountStore accounts, DepotService depots, SecurityStore securities, PriceConfig config, ReportCurrency report) : StoreRead<IndexQuery, IndexView>
{
    protected override async ValueTask<Result<IndexView>> Run(Call<IndexQuery> c)
    {
        if (await accounts.FindAsync(c.UserId, c.In.Id, c.Ct) is not { Kind: "depot" } account) return Error.NotFound();
        // without a choice nothing else is read: the depot's page asks on every visit
        if (await config.IndexFundAsync(c.UserId, c.Ct) is not { } fund) return new IndexView(account.Id, account.Name, account.Currency, null, null);
        var currency = await report.ResolveAsync(c.UserId, null, c.Ct);
        var comparison = await depots.CompareAsync(c.UserId, account.Id, fund, currency, c.Ct);
        var view = new IndexView(account.Id, account.Name, currency, fund, comparison);
        if (comparison.Reason is not (IndexCompare.NoPrice or IndexCompare.PriceGap)) return view;
        if (await config.SourceAsync(c.Ct) == PriceSettings.None || !await config.PersonWantsAsync(c.UserId, c.Ct)) return view with { SourceOff = true };
        var security = (await securities.ListAsync(c.UserId, c.Ct)).FirstOrDefault(s => s.Isin == fund.Isin);
        if (security?.PriceError is { } error) return view with { PriceError = error };
        return view with { Fetching = security is null || await securities.OldestMarketDayAsync(c.UserId, security.Id, c.Ct) is null };
    }
}

/// <summary>Chooses the index fund to compare with (or none). The fund gets a security of the person's own, which holds its prices and is no holding.</summary>
[NoTool("the person chooses on the page what their depot is compared with")]
public sealed class SaveIndexChoice(SecurityStore securities) : Service<IndexChoiceInput, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(IndexChoiceInput input)
    {
        var v = new Validator();
        v.OneOf("fund", input.Fund, [IndexFunds.None, .. IndexFunds.All.Select(f => f.Key)]);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<IndexChoiceInput> c)
    {
        if (IndexFunds.Find(c.In.Fund) is { } fund)
        {
            var w = new TxDb(c.Tx);
            await PersonLock.TakeAsync(w, c.UserId, c.Ct);
            var made = await securities.FindOrCreateAsync(w, c.UserId, fund.Isin, null, fund.Product, c.Ct);
            if (!made.Ok) return made.Error!;
        }
        var json = System.Text.Json.JsonSerializer.Serialize(c.In.Fund);
        await c.Tx.ExecAsync("insert into user_settings (user_id, key, value) values ($1, $2, $3::text::jsonb) on conflict (user_id, key) do update set value = excluded.value, updated_at = now()", c.Ct, c.UserId, IndexFunds.Setting, json);
        return new None();
    }
}
