using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web.Settings;
using Finance.Hints;
using Finance.Merges;

namespace Finance.Services;

/// <summary>One question "is this the same payment?" with what tells the two apart.</summary>
public sealed record TidyDouble(SamePaymentView Pair, string Account, IReadOnlyList<string> Purposes)
{
    [System.Text.Json.Serialization.JsonIgnore] public Finance.Accounts.AccountFace? Face { get; init; }
}

/// <summary>The clear pairs of one account: how many payments are there twice and what that adds to the spending.</summary>
public sealed record ClearDouble(Guid Account, string Name, int Count, IReadOnlyList<DoubleSum> TooMuch)
{
    [System.Text.Json.Serialization.JsonIgnore] public Finance.Accounts.AccountFace? Face { get; init; }
}

/// <summary>What "Doppelte" shows: the accounts that are probably one, the clear pairs by account, and the single questions.</summary>
public sealed record TidyDoubles(IReadOnlyList<DoubleAccountsView> Accounts, IReadOnlyList<ClearDouble> Clear, IReadOnlyList<TidyDouble> Single);

/// <summary>"Doppelte": what is here twice. A payment of a clear pair is not asked about on its own.</summary>
[NoTool("feeds the page; a tool reads one pair with ReadSamePayment")]
public sealed class ReadTidyDoubles(PersonDay days) : Service<None, TidyDoubles>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<TidyDoubles>> Run(Call<None> c)
    {
        var today = days.Today;
        SqlBatch.Rows<PaymentRow> rows = null!;
        SqlBatch.Rows<string> answers = null!;
        var state = await DoubleStore.ReadAsync(c.Sql, c.UserId, c.Ct, batch =>
        {
            rows = SamePaymentStore.Add(batch, c.UserId, today);
            answers = batch.Add($"select key from hint_answers where user_id = $1 and key like '{SamePayment.Prefix}%'", r => r.GetString(0), c.UserId);
        });
        var accounts = new List<DoubleAccountsView>(state.Accounts.Count);
        foreach (var two in state.Accounts)
            if (await MergeReads.AccountsAsync(c.Sql, c.UserId, new(two.File.Id, two.Bank.Id), c.Ct, state) is { } found) accounts.Add(found.View);
        var clear = new List<ClearDouble>();
        if (state.Pairs.Count > 0)
        {
            var names = (await c.Sql.QueryAsync("select id, name from accounts where user_id = $1", r => (Id: r.GetGuid(0), Name: r.GetString(1)), c.Ct, c.UserId)).ToDictionary(a => a.Id, a => a.Name);
            var faces = await MergeReads.FacesAsync(c.Sql, c.UserId, c.Ct);
            foreach (var mine in state.Pairs.GroupBy(p => p.File.AccountId))
                clear.Add(new(mine.Key, names[mine.Key], mine.Count(), await MergeReads.TooMuchAsync(c.Sql, c.UserId, [.. mine], c.Ct)) { Face = faces.GetValueOrDefault(mine.Key) });
        }

        var open = SamePayment.Pairs(rows.Items, answers.Items.ToHashSet(StringComparer.Ordinal), today, SamePayment.MostListed, state.Taken());
        var ids = open.SelectMany(p => new[] { p.Older.Id, p.Younger.Id }).Distinct().ToArray();
        // what every single question needs, for all of them in one trip
        var second = c.Sql.Batch();
        var factRows = second.Add("select b.id, b.purpose, a.name, a.institution, a.kind, a.iban_last4 from bookings b join accounts a on a.user_id = $1 and a.id = b.account_id where b.user_id = $1 and b.id = any($2)",
            r => (Id: r.GetGuid(0), Purpose: r.GetString(1), Account: r.GetString(2),
                Face: new Finance.Accounts.AccountFace(Finance.Accounts.AccountFaces.Bare(r.GetString(2), r.IsDBNull(5) ? null : r.GetString(5)), r.IsDBNull(3) ? "" : r.GetString(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5))), c.UserId, ids);
        var paid = SamePaymentStore.AddByIds(second, c.UserId, ids);
        var doubled = second.Add(DoubleStore.ByIdSql, DoubleStore.ReadRow, c.UserId, ids);
        if (open.Count > 0) await second.RunAsync(c.Ct);
        var facts = factRows.Items.ToDictionary(f => f.Id);
        var single = new List<TidyDouble>(open.Count);
        var mergeable = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in open.Where(p => SamePayment.OriginOf(p.Older.Key) != SamePayment.OriginOf(p.Younger.Key)))
            if (SamePaymentStore.Found(paid.Items, p.Older.Id, p.Younger.Id) is { } both && MergeReads.Single(both, doubled.Items, today) is not null) mergeable.Add(SamePayment.Key(p.Older.Id, p.Younger.Id));
        foreach (var p in open)
        {
            var view = SamePaymentView.Of(p);
            single.Add(new TidyDouble(view with { Merges = mergeable.Contains(view.Key) }, facts[p.Older.Id].Account, [facts[p.Older.Id].Purpose, facts[p.Younger.Id].Purpose]) { Face = facts[p.Older.Id].Face });
        }
        return new TidyDoubles(accounts, clear, single);
    }
}
