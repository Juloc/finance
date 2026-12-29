using Base.Core;
using Base.Service;
using Finance.Accounts;
using Finance.Rates;
using Finance.Tips;

namespace Finance.Services;

/// <summary>With <see cref="Contract"/> only the tips about that contract are worked out, without reading the spending.</summary>
public sealed record TipsAsk(Guid? Contract = null);

/// <summary>
/// The tips of one person, the largest first, without the hidden ones, and those in <see cref="Hidden"/>. <see cref="Currency"/> is the one they are summed in; <see cref="LeftOut"/> the currencies with running contracts or spending that are
/// not in any of them. <see cref="Contracts"/> and <see cref="Bookings"/> say what was looked at.
/// </summary>
public sealed record TipsView(IReadOnlyList<Tip> Tips, IReadOnlyList<Tip> Hidden, string Currency, IReadOnlyList<string> LeftOut, int Contracts, int Bookings);

/// <summary>Where the person's own bookings show money going out needlessly, worked out when asked from what is stored (<see cref="TipRules"/>): no advice, no comparison with anything outside.</summary>
[NoTool("the figures of a page")]
public sealed class ReadTips(ReportCurrency currencies, TimeProvider time) : StoreRead<TipsAsk, TipsView>
{
    protected override async ValueTask<Result<TipsView>> Run(Call<TipsAsk> c)
    {
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var currency = await currencies.ResolveAsync(c.UserId, null, c.Ct);
        var data = await TipReads.LoadAsync(c.Sql, c.UserId, today, time.LocalTimeZone, c.In.Contract is null, c.Ct);
        var tips = TipRules.Dearer(data.Contracts, data.Payments, currency, today);
        tips.AddRange(TipRules.Similar(data.Contracts, data.Categories, currency));
        if (c.In.Contract is { } contract) tips = [.. tips.Where(t => t.Contracts.Contains(contract))];
        else
        {
            if (TipRules.Fees(data.Spend, data.Categories, currency, today) is { } fees) tips.Add(fees);
            tips.AddRange(TipRules.Small(data.Spend, data.Categories, currency, today, data.FirstDay));
        }
        var sorted = TipRules.Sorted(tips);
        var running = data.Contracts.Where(x => x.Running).ToList();
        string[] leftOut = [.. running.Select(x => x.Currency).Concat(data.Spend.Select(x => x.Currency)).Where(x => x != currency).Distinct().Order(StringComparer.Ordinal)];
        return new TipsView([.. sorted.Where(t => !data.Hidden.Hides(t.Key, today))], [.. sorted.Where(t => data.Hidden.Hides(t.Key, today))], currency, leftOut,
            running.Count(x => x.Currency == currency), data.Spend.Where(x => x.Currency == currency).Select(x => x.BookingId).Distinct().Count());
    }
}

/// <summary><see cref="Do"/> is <c>hide</c> ("Passt so", for twelve months) or <c>show</c> (taken back); <see cref="Key"/> is the tip's.</summary>
public sealed record TipsEdit(string? Do, string? Key);

/// <summary>Hides a tip or brings it back, in the person's own setting <c>tips.hidden</c>, under the person's lock so two at once lose none.</summary>
[NoTool("a key of the tips page")]
public sealed class EditTips(TimeProvider time) : Service<TipsEdit, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(TipsEdit input)
    {
        var v = new Validator();
        v.OneOf("do", input.Do, ["hide", "show"]);
        if (!TipsHidden.KeyOk(input.Key)) v.Fail("key", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<TipsEdit> c)
    {
        await c.Tx.ExecAsync(PersonLock.Sql, c.Ct, c.UserId);
        var stored = (await c.Tx.QueryAsync("select value::text from user_settings where user_id = $1 and key = $2", r => r.GetString(0), c.Ct, c.UserId, TipsHidden.Key)).FirstOrDefault();
        var hidden = TipsHidden.Read(stored);
        var next = c.In.Do == "hide" ? hidden.Hide(c.In.Key!, DateOnly.FromDateTime(time.GetLocalNow().DateTime)) : hidden.Show(c.In.Key!);
        await c.Tx.ExecAsync("insert into user_settings (user_id, key, value) values ($1, $2, $3::text::jsonb) on conflict (user_id, key) do update set value = excluded.value, updated_at = now()", c.Ct, c.UserId, TipsHidden.Key, next.Write());
        return new None();
    }
}
