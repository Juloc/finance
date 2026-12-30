using Base.Data;
using Finance.Balances;

namespace Finance.Bookings;

/// <summary>
/// The balance at the end of given days (what the head of a day in Buchungen shows), read in one trip for every day at once. The rule is <see cref="BalanceHistory.At"/>: from the nearest measured figure on or after the day it walks
/// back through the booked rows, and where no figure follows it walks on from the latest one before. A measured figure of a past day is therefore what the days before it count from. The rows are summed per day in the
/// database and added up here, so a year of rows never leaves it. A depot is not cash: it is never in the scope, so it neither adds to the balance nor makes it incomplete. A missing figure is never 0: a day with an account that has none is incomplete (<see cref="DayBalance.Complete"/>).
/// </summary>
public static class DayEnds
{
    private static readonly string[] BookedTypes = BalanceStore.BookedTypes;

    /// <summary>Parameters: <c>$1</c> person, <c>$2</c> the accounts looked at or null, <c>$3</c> the currency (the account's, or the one the active accounts count in), <c>$4</c> the days, <c>$5</c> the booked types.</summary>
    private const string Scope =
        $"""
         scope as (select id, currency from accounts where user_id = $1 and kind <> 'depot' and (($2::uuid[] is not null and id = any($2)) or ($2::uuid[] is null and is_active and currency = $3))),
         d as (select unnest($4::date[]) as day),
         fig as (select {BalanceStore.Columns} from balances b where b.user_id = $1 and (b.account_id, b.currency) in (select id, currency from scope)
                   and (b.type = any($5) or not exists (select 1 from balances z where z.user_id = $1 and z.account_id = b.account_id and z.currency = b.currency and z.type = any($5)))),
         anc as (select f.account_id, f.currency, d.day, coalesce(min(f.as_of) filter (where f.as_of >= d.day), max(f.as_of)) as anchor_day from fig f cross join d group by f.account_id, f.currency, d.day)
         """;

    private const string AnchorsSql = $"with {Scope} select anc.day, f.id, f.account_id, f.amount, f.currency, f.type, f.source, f.as_of, f.captured_at from anc join fig f on f.account_id = anc.account_id and f.currency = anc.currency and f.as_of = anc.anchor_day";

    private const string DailySql =
        $"""
         with {Scope}
         select account_id, day, sum(amount) from bookings
         where user_id = $1 and (account_id, currency) in (select id, currency from scope) and status = 'booked' and day is not null
           and day > (select min(least(day, anchor_day)) from anc) and day <= (select max(greatest(day, anchor_day)) from anc)
         group by account_id, day
         """;

    /// <summary>The balance at the end of each of the days, in one trip of its own: the way Buchungen reads the heads of its days, and the one way anything reads them.</summary>
    public static async Task<IReadOnlyList<DayBalance>> ReadAsync(SqlScope sql, Guid userId, Guid? accountId, string currency, IReadOnlyList<DateOnly> days, CancellationToken ct)
    {
        var batch = sql.Batch();
        var pending = AddTo(batch, userId, accountId, currency, days);
        await batch.RunAsync(ct);
        return pending.Compose(currency);
    }

    /// <summary>The same for several chosen accounts, or (null) all that are in use.</summary>
    public static async Task<IReadOnlyList<DayBalance>> ReadAsync(SqlScope sql, Guid userId, Guid[]? accounts, string currency, IReadOnlyList<DateOnly> days, CancellationToken ct)
    {
        var batch = sql.Batch();
        var pending = Add(batch, userId, accounts, currency, days);
        await batch.RunAsync(ct);
        return pending.Compose(currency);
    }

    /// <summary>Adds the statements to a batch of the caller's (the second trip of Buchungen asks for more than the balances); the answer is <see cref="Pending.Compose"/> after the batch ran.</summary>
    public static Pending AddTo(SqlBatch batch, Guid userId, Guid? accountId, string currency, IReadOnlyList<DateOnly> days) => Add(batch, userId, accountId is { } one ? [one] : null, currency, days);

    /// <summary>The same for a list over several chosen accounts: their balances together.</summary>
    public static Pending AddTo(SqlBatch batch, Guid userId, Guid[]? accounts, string currency, IReadOnlyList<DateOnly> days) => Add(batch, userId, accounts, currency, days);

    /// <summary>Adds the three statements to a batch; <see cref="Compose"/> reads their rows after it ran.</summary>
    private static Pending Add(SqlBatch batch, Guid userId, Guid[]? accounts, string currency, IReadOnlyList<DateOnly> days)
    {
        object?[] args = [userId, accounts, currency, days.ToArray(), BookedTypes];
        return new(
            batch.Add("select id, currency from accounts where user_id = $1 and kind <> 'depot' and (($2::uuid[] is not null and id = any($2)) or ($2::uuid[] is null and is_active and currency = $3))", r => (Id: r.GetGuid(0), Currency: r.GetString(1)), userId, accounts, currency),
            batch.Add(AnchorsSql, r => (Day: r.GetFieldValue<DateOnly>(0), Balance: new Balance(r.GetGuid(1), r.GetGuid(2), r.GetDecimal(3), r.GetString(4), r.GetString(5), r.GetString(6), r.GetFieldValue<DateOnly>(7), r.Time(8))), args),
            batch.Add(DailySql, r => (Account: r.GetGuid(0), Day: r.GetFieldValue<DateOnly>(1), Sum: r.GetDecimal(2)), args), days);
    }

    public sealed record Pending(
        SqlBatch.Rows<(Guid Id, string Currency)> Scope, SqlBatch.Rows<(DateOnly Day, Balance Balance)> Anchors, SqlBatch.Rows<(Guid Account, DateOnly Day, decimal Sum)> Daily, IReadOnlyList<DateOnly> Days)
    {
        public IReadOnlyList<DayBalance> Compose(string currency)
        {
            var daily = Daily.Items.ToLookup(x => x.Account);
            var anchors = Anchors.Items.ToLookup(x => x.Day);
            return [.. Days.Select(day =>
            {
                decimal? sum = null;
                var all = Scope.Items.Count > 0;
                foreach (var (account, own) in Scope.Items)
                {
                    // a chosen account in another currency is never added: the day is incomplete
                    if (own != currency) { all = false; continue; }
                    var figure = anchors[day].Where(x => x.Balance.AccountId == account).Select(x => x.Balance).ToArray();
                    if (figure.Length == 0) { all = false; continue; }
                    var anchor = CurrentBalance.Choose(figure, currency).Headline!;
                    var from = anchor.AsOf < day ? anchor.AsOf : day;
                    var to = anchor.AsOf < day ? day : anchor.AsOf;
                    var moved = daily[account].Where(x => x.Day > from && x.Day <= to).Sum(x => x.Sum);
                    sum = (sum ?? 0) + (anchor.AsOf >= day ? anchor.Amount - moved : anchor.Amount + moved);
                }
                return new DayBalance(day, sum, all);
            })];
        }
    }
}
