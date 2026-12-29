using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web.Settings;
using Finance.Hints;

namespace Finance.Services;

/// <summary>One question "is this the same payment?" with what tells the two apart.</summary>
public sealed record TidyDouble(SamePaymentView Pair, string Account, IReadOnlyList<string> Purposes)
{
    [System.Text.Json.Serialization.JsonIgnore] public Finance.Accounts.AccountFace? Face { get; init; }
}

/// <summary>"Doppelte": every pair of bookings that may be one payment, the newest first. Three trips.</summary>
[NoTool("feeds the page; a tool reads one pair with ReadSamePayment")]
public sealed class ReadTidyDoubles(TimeProvider time) : Service<None, IReadOnlyList<TidyDouble>>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<IReadOnlyList<TidyDouble>>> Run(Call<None> c)
    {
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var batch = c.Sql.Batch();
        var rows = SamePaymentStore.Add(batch, c.UserId, today);
        var answers = batch.Add($"select key from hint_answers where user_id = $1 and key like '{SamePayment.Prefix}%'", r => r.GetString(0), c.UserId);
        await batch.RunAsync(c.Ct);

        var open = SamePayment.Pairs(rows.Items, answers.Items.ToHashSet(StringComparer.Ordinal), today, SamePayment.MostListed);
        var ids = open.SelectMany(p => new[] { p.Older.Id, p.Younger.Id }).Distinct().ToArray();
        var facts = (await c.Sql.QueryAsync("select b.id, b.purpose, a.name, a.institution, a.kind, a.iban_last4 from bookings b join accounts a on a.user_id = $1 and a.id = b.account_id where b.user_id = $1 and b.id = any($2)",
            r => (Id: r.GetGuid(0), Purpose: r.GetString(1), Account: r.GetString(2),
                Face: new Finance.Accounts.AccountFace(Finance.Accounts.AccountFaces.Bare(r.GetString(2), r.IsDBNull(5) ? null : r.GetString(5)), r.IsDBNull(3) ? "" : r.GetString(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5))), c.Ct, c.UserId, ids)).ToDictionary(f => f.Id);
        return open.Select(p => new TidyDouble(SamePaymentView.Of(p), facts[p.Older.Id].Account, [facts[p.Older.Id].Purpose, facts[p.Younger.Id].Purpose]) { Face = facts[p.Older.Id].Face }).ToArray();
    }
}
