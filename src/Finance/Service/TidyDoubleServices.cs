using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web.Settings;
using Finance.Hints;

namespace Finance.Services;

/// <summary>One question "is this the same payment?" with what tells the two apart; <see cref="Answer"/>: what the person said (<c>done</c>: the same), null while it is open.</summary>
public sealed record TidyDouble(SamePaymentView Pair, string Account, IReadOnlyList<string> Purposes, string? Answer);

public sealed record TidyDoublesView(IReadOnlyList<TidyDouble> Open, IReadOnlyList<TidyDouble> Answered, int Version);

/// <summary>"Doppelte": every pair of bookings that may be one payment, the newest first, and the last answers. Three trips.</summary>
[NoTool("feeds the page; a tool reads one pair with ReadSamePayment")]
public sealed class ReadTidyDoubles(SettingRules rules, TimeProvider time) : Service<None, TidyDoublesView>
{
    public const int MostAnswered = 5;

    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<TidyDoublesView>> Run(Call<None> c)
    {
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var batch = c.Sql.Batch();
        var rows = SamePaymentStore.Add(batch, c.UserId, today);
        var answers = batch.Add($"select key, answer from hint_answers where user_id = $1 and key like '{SamePayment.Prefix}%' order by answered_at desc, key", r => (Key: r.GetString(0), Answer: r.GetString(1)), c.UserId);
        await batch.RunAsync(c.Ct);

        var byId = rows.Items.ToDictionary(r => r.Id);
        var open = SamePayment.Pairs(rows.Items, answers.Items.Select(a => a.Key).ToHashSet(StringComparer.Ordinal), today, SamePayment.MostListed);
        var answered = answers.Items.Select(a => SamePayment.TryKey(a.Key, out var x, out var y) && byId.TryGetValue(x, out var older) && byId.TryGetValue(y, out var younger) ? (Pair: new PaymentPair(older, younger), a.Answer) : default)
            .Where(a => a.Pair is not null).Take(MostAnswered).ToList();
        var ids = open.Concat(answered.Select(a => a.Pair)).SelectMany(p => new[] { p.Older.Id, p.Younger.Id }).Distinct().ToArray();
        var facts = (await c.Sql.QueryAsync("select b.id, b.purpose, a.name from bookings b join accounts a on a.user_id = $1 and a.id = b.account_id where b.user_id = $1 and b.id = any($2)",
            r => (Id: r.GetGuid(0), Purpose: r.GetString(1), Account: r.GetString(2)), c.Ct, c.UserId, ids)).ToDictionary(f => f.Id);
        TidyDouble Of(PaymentPair p, string? answer) => new(SamePaymentView.Of(p), facts[p.Older.Id].Account, [facts[p.Older.Id].Purpose, facts[p.Younger.Id].Purpose], answer);
        var version = (await c.Sql.PersonAsync(rules, c.UserId, c.Ct)).GetValueOrDefault(TidyVersion.Key) == "2" ? 2 : 1;
        return new TidyDoublesView([.. open.Select(p => Of(p, null))], [.. answered.Select(a => Of(a.Pair, a.Answer))], version);
    }
}
