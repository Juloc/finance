using Base.Data;
using Finance.Bookings;
using Finance.Imports;
using Npgsql;

namespace Finance.Merges;

/// <summary>What the pages, the hint and the merge read to know what is here twice. Every statement names the person (DATA-03).</summary>
public static class DoubleStore
{
    public const string BankKeys = "'^(er|fp|fints):'", FileKeys = "'^(file|card|finanzguru):'";

    private static readonly string Columns =
        $"""
         n.id, n.account_id, n.key, n.day, n.booking_day, n.value_day, n.amount, trim(n.currency), n.counterparty, n.counterparty_norm, n.purpose, n.updated_at, n.note, n.category_id, n.category_source, n.contract_id, n.contract_source,
           n.merchant_id, n.merchant_source, n.transfer_id, n.transfer_source, n.refund_of_id, n.shown_day, n.shown_purpose,
           exists (select 1 from booking_lines l where l.user_id = $1 and l.booking_id = n.id),
           (select g.rating from booking_ratings g where g.user_id = $1 and g.booking_id = n.id),
           exists (select 1 from planned_payments p where p.user_id = $1 and p.booking_id = n.id),
           exists (select 1 from depot_trades d where d.user_id = $1 and d.booking_id = n.id),
           {Bookings.BookingStore.DecidedCase("n")},
           (select count(*)::int from booking_collections m where m.user_id = $1 and m.booking_id = n.id)
         """;

    /// <summary>The hint on Start; put away for a while like any other.</summary>
    public const string HintKey = "doubles";

    /// <summary>The bookings that have one of the other origin with the same amount a few days away, in any account of the person: all a pair can be made of.</summary>
    public static readonly string RowsSql =
        $"""
         with f as materialized (select id, amount, currency from bookings where user_id = $1 and status = 'booked' and not is_ignored and day is not null and key ~ {FileKeys}),
           b as materialized (select id, amount, currency from bookings where user_id = $1 and status = 'booked' and not is_ignored and day is not null and key ~ {BankKeys}),
           want as (select id from f where (amount, currency) in (select amount, currency from b) union all select id from b where (amount, currency) in (select amount, currency from f))
         select {Columns} from want w join bookings n on n.id = w.id and n.user_id = $1 order by n.id
         """;

    /// <summary>Two bookings by their ids, the person's and booked.</summary>
    public static readonly string ByIdSql = $"select {Columns} from bookings n where n.user_id = $1 and n.id = any($2) and n.day is not null and n.status = 'booked'";

    public static DoubleRow ReadRow(NpgsqlDataReader r)
    {
        DateOnly? Day(int i) => r.IsDBNull(i) ? null : r.GetFieldValue<DateOnly>(i);
        Guid? Id(int i) => r.IsDBNull(i) ? null : r.GetGuid(i);
        return new(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetFieldValue<DateOnly>(3), Day(4), Day(5), r.GetDecimal(6), r.GetString(7), r.GetString(8), r.GetString(9), Ingest.PurposeNorm(r.GetString(10)), r.Time(11),
            r.GetString(12), Id(13), r.TextOrNull(14), Id(15), r.TextOrNull(16), Id(17), r.TextOrNull(18), Id(19), r.TextOrNull(20), Id(21), Day(22), r.TextOrNull(23), r.GetBoolean(24), r.TextOrNull(25), r.GetBoolean(26), r.GetBoolean(27), r.GetBoolean(28), r.GetInt32(29));
    }

    public const string AccountsSql =
        $"""
         select a.id, a.name, a.kind, trim(a.currency), a.iban_token, a.source,
           exists (select 1 from bank_accounts x where x.user_id = $1 and x.account_id = a.id),
           exists (select 1 from bookings y where y.user_id = $1 and y.account_id = a.id and y.key ~ {BankKeys}),
           (select count(*)::int from bookings y where y.user_id = $1 and y.account_id = a.id and y.status = 'booked'),
           (select min(y.day) from bookings y where y.user_id = $1 and y.account_id = a.id and y.status = 'booked'),
           (select max(y.day) from bookings y where y.user_id = $1 and y.account_id = a.id and y.status = 'booked')
         from accounts a where a.user_id = $1 order by a.name, a.id
         """;

    public static DoubleAccount ReadAccount(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetFieldValue<byte[]>(4), r.GetString(5), r.GetBoolean(6), r.GetBoolean(7), r.GetInt32(8),
        r.IsDBNull(9) ? null : r.GetFieldValue<DateOnly>(9), r.IsDBNull(10) ? null : r.GetFieldValue<DateOnly>(10));

    /// <summary>The person's answers "two": two payments, and two accounts.</summary>
    public static readonly string AnsweredSql = $"select key from hint_answers where user_id = $1 and answer = 'ignored' and (key like '{Hints.SamePayment.Prefix}%' or key like '{Doubles.TwoPrefix}%')";

    public sealed record State(IReadOnlyList<DoublePair> Pairs, IReadOnlyList<DoubleAccounts> Accounts)
    {
        /// <summary>The bookings that are in a clear pair or in a pair of two accounts: they are not asked about one by one.</summary>
        public HashSet<Guid> Taken() => [.. Pairs.Concat(Accounts.SelectMany(a => a.Pairs.Where(p => p.Clear))).SelectMany(p => new[] { p.File.Id, p.Bank.Id })];

        /// <summary>How many payments are here twice.</summary>
        public int Count => Pairs.Count + Accounts.Sum(a => a.Pairs.Count(p => p.Clear));
    }

    /// <param name="with">Reads of the caller that travel in the same trip.</param>
    public static async Task<State> ReadAsync(ISqlRead db, Guid userId, CancellationToken ct, Action<SqlBatch>? with = null)
    {
        var batch = db.Batch();
        var rows = batch.Add(RowsSql, ReadRow, userId);
        var accounts = batch.Add(AccountsSql, ReadAccount, userId);
        var answered = batch.Add(AnsweredSql, r => r.GetString(0), userId);
        with?.Invoke(batch);
        await batch.RunAsync(ct);
        return await FindAsync(rows.Items, accounts.Items, answered.Items.ToHashSet(StringComparer.Ordinal), async (file, bank, from, to) => (await db.QueryAsync(SpanSql, ReadSpan, ct, userId, file, bank, from, to))[0]);
    }

    /// <summary>Of two accounts: their bookings between two days, and whether money was moved between them by hand.</summary>
    public const string SpanSql =
        """
        select count(*) filter (where account_id = $2 and day between $4 and $5)::int, count(*) filter (where account_id = $3 and day between $4 and $5)::int,
          exists (select 1 from bookings x join bookings y on y.user_id = $1 and y.transfer_id = x.transfer_id and y.account_id = $3 where x.user_id = $1 and x.account_id = $2 and x.transfer_source = 'manual')
        from bookings where user_id = $1 and account_id in ($2, $3) and status = 'booked'
        """;

    public static (int File, int Bank, bool Moved) ReadSpan(NpgsqlDataReader r) => (r.GetInt32(0), r.GetInt32(1), r.GetBoolean(2));

    public static async Task<State> FindAsync(IReadOnlyList<DoubleRow> rows, IReadOnlyList<DoubleAccount> accounts, IReadOnlySet<string> answered, Func<Guid, Guid, DateOnly, DateOnly, Task<(int File, int Bank, bool Moved)>> spanOf)
    {
        if (rows.Count == 0) return new([], []);
        var own = accounts.Select(a => Counterparty.Normalise(a.Name)).Where(n => n.Length >= 3).ToHashSet(StringComparer.Ordinal);
        var byAccount = rows.ToLookup(r => r.AccountId);
        var found = new List<DoubleAccounts>();
        foreach (var file in accounts)
            foreach (var bank in accounts.Where(b => Doubles.MayBeOne(file, b) && !answered.Contains(Doubles.TwoKey(file.Id, b.Id))))
            {
                var pairs = Doubles.Match([.. byAccount[file.Id].Where(r => r.Origin == Hints.PaymentOrigin.File)], [.. byAccount[bank.Id].Where(r => r.Origin == Hints.PaymentOrigin.Bank)], own, answered);
                var known = Doubles.SameNumber(file, bank) == true;
                if (!known && pairs.Count < Doubles.LeastPairs) continue;
                DateOnly from = file.First > bank.First ? file.First!.Value : bank.First ?? DateOnly.MinValue, to = file.Last < bank.Last ? file.Last!.Value : bank.Last ?? DateOnly.MaxValue;
                var span = await spanOf(file.Id, bank.Id, from, to);
                // money moved between the two by hand: the person knows them as two
                if (span.Moved || !known && !Doubles.MostPair(pairs.Count, span.File, span.Bank)) continue;
                found.Add(new(file, bank, [.. pairs.OrderByDescending(p => p.Bank.Day).ThenBy(p => p.Bank.Id)]));
            }
        // one account is one half of one question at a time
        var used = new HashSet<Guid>();
        var one = found.OrderByDescending(f => Doubles.SameNumber(f.File, f.Bank) == true).ThenByDescending(f => f.Pairs.Count).Where(f => !used.Contains(f.File.Id) && !used.Contains(f.Bank.Id) && used.Add(f.File.Id) && used.Add(f.Bank.Id)).ToList();
        var split = one.SelectMany(a => new[] { a.File.Id }).ToHashSet();
        return new(Doubles.Clear(rows.Where(r => !split.Contains(r.AccountId)), own, answered), one);
    }
}
