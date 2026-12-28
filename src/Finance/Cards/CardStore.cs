using System.Security.Cryptography;
using System.Text;
using Base.Core;
using Base.Data;
using Finance.Expected;
using Finance.Imports;
using Finance.Logic;
using Npgsql;

namespace Finance.Cards;

/// <summary>
/// The statements of a person's cards and the instalment purchases made from them (ARCHITECTURE 14.15). Every statement names the person (DATA-03). The plans are written anew from all statements of the account each time one comes or
/// goes (<see cref="RebuildAsync"/>), never moved one by one, so what stands there is always what the statements say.
/// </summary>
public static class CardStore
{
    // ---- writing (the import, its rollback, a restore)

    /// <summary>Keeps what a statement says. One that is there already (the same account and last day) stays as it is.</summary>
    public static async Task SaveAsync(IWriteDb db, Guid userId, Guid account, CardStatement s, Guid runId, DateTimeOffset now, CancellationToken ct)
    {
        var id = IdOf(account, s.To);
        var made = await db.ExecAsync(
            """
            insert into card_statements (id, user_id, account_id, starts_on, ends_on, currency, owed_before, owed_after, debit_on, debit_amount, debit_token, debit_last4, import_run_id, read_at)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14) on conflict do nothing
            """, ct, id, userId, account, s.From, s.To, s.Currency, s.Before, s.After, s.Debit?.Day, s.Debit?.Amount, s.Debit?.Token is { } token ? Convert.FromHexString(token) : null, s.Debit?.Last4, runId, now);
        if (made == 0) return;
        const string Row = "insert into card_statement_rows (user_id, statement_id, sort, kind, merchant, amount, paid, months, day, interest) values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10)";
        var sort = 0;
        foreach (var r in s.Rates) await db.ExecAsync(Row, ct, userId, id, sort++, "rate", r.Merchant, r.Amount, r.Paid, r.Of, null, r.Interest);
        foreach (var r in s.Starts) await db.ExecAsync(Row, ct, userId, id, sort++, "start", r.Merchant, r.Amount, null, r.Months, r.Day, r.Interest);
    }

    /// <summary>The id of a statement comes from its account and last day, so a restore meets the one that is there instead of making a second.</summary>
    private static Guid IdOf(Guid account, DateOnly to)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes($"card_statement|{account:N}|{to:yyyyMMdd}"), hash);
        hash[6] = (byte)(hash[6] & 0x0F | 0x80);
        hash[8] = (byte)(hash[8] & 0x3F | 0x80);
        return new Guid(hash[..16]);
    }

    /// <summary>Takes the statements a run brought away again and makes the plans of the account anew.</summary>
    public static async Task ForgetAsync(IWriteDb db, Guid userId, Guid runId, CancellationToken ct)
    {
        var accounts = await db.QueryAsync("delete from card_statements where user_id = $1 and import_run_id = $2 returning account_id", r => r.GetGuid(0), ct, userId, runId);
        foreach (var account in accounts.Distinct()) await RebuildAsync(db, userId, account, ct);
    }

    /// <summary>The plans of every card of the person that has a statement (after a restore).</summary>
    public static async Task RebuildAllAsync(IWriteDb db, Guid userId, CancellationToken ct)
    {
        foreach (var account in await db.QueryAsync("select distinct account_id from card_statements where user_id = $1", r => r.GetGuid(0), ct, userId)) await RebuildAsync(db, userId, account, ct);
    }

    /// <summary>The plans of one card, made from all its statements.</summary>
    public static async Task RebuildAsync(IWriteDb db, Guid userId, Guid account, CancellationToken ct)
    {
        var statements = await db.QueryAsync("select id, starts_on, ends_on, owed_before, owed_after, currency from card_statements where user_id = $1 and account_id = $2",
            r => (Id: r.GetGuid(0), From: r.GetFieldValue<DateOnly>(1), To: r.GetFieldValue<DateOnly>(2), Before: r.GetDecimal(3), After: r.GetDecimal(4), Currency: r.GetString(5)), ct, userId, account);
        var rows = (await db.QueryAsync(
            """
            select r.statement_id, r.kind, r.merchant, r.amount, r.paid, r.months, r.day, r.interest from card_statement_rows r join card_statements s on s.user_id = r.user_id and s.id = r.statement_id
            where r.user_id = $1 and s.account_id = $2 order by r.statement_id, r.sort
            """, r => (Statement: r.GetGuid(0), Rate: r.GetString(1) == "rate", Merchant: r.GetString(2), Amount: r.GetDecimal(3), Paid: r.IsDBNull(4) ? 0 : r.GetInt32(4), Months: r.GetInt32(5),
                Day: r.IsDBNull(6) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(6), Interest: r.IsDBNull(7) ? (decimal?)null : r.GetDecimal(7)), ct, userId, account)).ToLookup(r => r.Statement);
        var amounts = rows.SelectMany(g => g).Where(r => !r.Rate).Select(r => -r.Amount).Distinct().ToArray();
        var sales = amounts.Length == 0 ? [] : await db.QueryAsync("select id, day, amount, counterparty from bookings where user_id = $1 and account_id = $2 and day is not null and amount = any($3)",
            r => new CardSale(r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetDecimal(2), r.GetString(3)), ct, userId, account, amounts);
        var plans = CardPlans.Of(statements.Select(s => new StatementFacts(s.From, s.To, s.Before, s.After,
            [.. rows[s.Id].Where(r => r.Rate).Select(r => new CardRate(r.Merchant, r.Amount, r.Paid, r.Months, r.Interest))],
            [.. rows[s.Id].Where(r => !r.Rate).Select(r => new CardPlanStart(r.Merchant, r.Amount, r.Months, r.Day!.Value, r.Interest))])), sales);
        await db.ExecAsync("delete from card_plans where user_id = $1 and account_id = $2", ct, userId, account);
        for (var i = 0; i < plans.Count; i++)
            await db.ExecAsync(
                """
                insert into card_plans (id, user_id, account_id, merchant, currency, rate, paid, months, interest, total, first_seen, last_statement, is_open, booking_id, sort)
                values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15)
                """, ct, Ids.New(), userId, account, plans[i].Merchant, statements[0].Currency, plans[i].Rate, plans[i].Paid, plans[i].Months, plans[i].Interest, plans[i].Total, plans[i].FirstSeen, plans[i].LastStatement,
                plans[i].Open, plans[i].BookingId, i);
    }

    // ---- reading

    private const string PlanColumns = "p.merchant, p.rate, p.paid, p.months, p.interest, p.total, p.first_seen, p.last_statement, p.is_open, p.booking_id, p.account_id, p.currency";

    private static CardPlan ReadPlan(NpgsqlDataReader r) => new(r.GetString(0), r.GetDecimal(1), r.GetInt32(2), r.GetInt32(3), r.IsDBNull(4) ? null : r.GetDecimal(4), r.IsDBNull(5) ? null : r.GetDecimal(5),
        r.GetFieldValue<DateOnly>(6), r.GetFieldValue<DateOnly>(7), r.GetBoolean(8), r.IsDBNull(9) ? null : r.GetGuid(9));

    /// <summary>What the next debits of all cards are made from: three statements of a batch of the caller's.</summary>
    public sealed class OutlookRead(SqlBatch.Rows<CardOutlook> cards, SqlBatch.Rows<(Guid Account, CardPlan Plan)> plans, SqlBatch.Rows<DebitCandidate> bookings)
    {
        public IReadOnlyList<CardOutlook> Cards()
        {
            var of = plans.Items.ToLookup(p => p.Account, p => p.Plan);
            return [.. cards.Items.Select(c => c with { Plans = [.. of[c.CardId]] })];
        }

        public IEnumerable<ExpectedItem> Rows(DateOnly today, DateOnly to) => cards.Items.Count == 0 ? [] : CardDebits.Rows(Cards(), bookings.Items, today, to);
    }

    // the newest statement of each card that is shown, when it names a debit; the account it is taken from is the one with that IBAN, else the only one with its last characters, else the one that paid the card last.
    // $1 person, $2 the card (null: all)
    private const string CardsSql =
        """
        with newest as (select distinct on (s.account_id) s.* from card_statements s where s.user_id = $1 and ($2::uuid is null or s.account_id = $2) order by s.account_id, s.ends_on desc)
        select a.id, a.name, a.institution, n.currency, n.ends_on, n.debit_on, n.debit_amount, coalesce(
          (select x.id from accounts x where x.user_id = $1 and x.iban_token = n.debit_token and x.id <> a.id order by x.is_active desc, x.id limit 1),
          (select x.account_id from account_ids x where x.user_id = $1 and x.token = n.debit_token and x.account_id <> a.id order by x.account_id limit 1),
          (select min(x.id::text)::uuid from accounts x where x.user_id = $1 and x.iban_last4 = n.debit_last4 and x.kind in ('current', 'savings', 'wallet') and x.id <> a.id having count(*) = 1),
          (select y.account_id from bookings b join bookings y on y.user_id = b.user_id and y.transfer_id = b.transfer_id and y.account_id <> b.account_id
           where b.user_id = $1 and b.account_id = a.id and b.amount > 0 and b.transfer_id is not null order by b.day desc nulls last limit 1))
        from newest n join accounts a on a.user_id = n.user_id and a.id = n.account_id where a.is_active and n.debit_on is not null order by a.id
        """;

    // the payments from the person's accounts near a debit of a card to come: what can take the place of an expected one
    private const string DebitsSql =
        """
        select b.account_id, b.day, b.amount, b.currency, b.counterparty,
          (select o.account_id from bookings o where o.user_id = b.user_id and o.transfer_id = b.transfer_id and o.account_id <> b.account_id limit 1)
        from bookings b where b.user_id = $1 and b.amount < 0 and b.day >= $2 and b.ended_at is null and exists (select 1 from card_statements s where s.user_id = $1)
        """;

    /// <param name="card">Only this card (its own page); null for all.</param>
    public static OutlookRead AddOutlook(SqlBatch batch, Guid userId, DateOnly today, Guid? card = null) => new(
        batch.Add(CardsSql, r => new CardOutlook(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetFieldValue<DateOnly>(4), r.GetFieldValue<DateOnly>(5), r.GetDecimal(6), r.IsDBNull(7) ? null : r.GetGuid(7), []), userId, card),
        batch.Add($"select {PlanColumns} from card_plans p where p.user_id = $1 and p.is_open and ($2::uuid is null or p.account_id = $2) order by p.account_id, p.sort", r => (r.GetGuid(10), ReadPlan(r)), userId, card),
        batch.Add(DebitsSql, r => new DebitCandidate(r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetDecimal(2), r.GetString(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetGuid(5)),
            userId, today.AddDays(-CardDebits.EarlyDays - CardDebits.LateDays)));

    /// <summary>The plans of one card, those that are done at the end.</summary>
    public static SqlBatch.Rows<CardPlan> AddPlans(SqlBatch batch, Guid userId, Guid account) => batch.Add($"select {PlanColumns} from card_plans p where p.user_id = $1 and p.account_id = $2 order by p.sort", ReadPlan, userId, account);

    /// <summary>The plan a booking is the purchase of.</summary>
    public static SqlBatch.Rows<(Guid Account, string Currency, CardPlan Plan)> AddPlanOf(SqlBatch batch, Guid userId, Guid booking) =>
        batch.Add($"select {PlanColumns} from card_plans p where p.user_id = $1 and p.booking_id = $2", r => (r.GetGuid(10), r.GetString(11), ReadPlan(r)), userId, booking);

    /// <summary>The days and totals of the statements of a card, for the ones that are missing between them.</summary>
    public static SqlBatch.Rows<(DateOnly From, DateOnly To, decimal Before, decimal After)> AddTotals(SqlBatch batch, Guid userId, Guid account) =>
        batch.Add("select starts_on, ends_on, owed_before, owed_after from card_statements where user_id = $1 and account_id = $2 order by ends_on",
            r => (r.GetFieldValue<DateOnly>(0), r.GetFieldValue<DateOnly>(1), r.GetDecimal(2), r.GetDecimal(3)), userId, account);
}
