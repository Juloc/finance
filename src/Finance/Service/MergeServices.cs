using System.Security.Cryptography;
using System.Text.Json;
using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Accounts;
using Finance.Audit;
using Finance.Balances;
using Finance.Hints;
using Finance.Merges;

namespace Finance.Services;

/// <summary>One payment that is here twice, as the list shows it: the day of the bank and of the file, both names, the amount. <see cref="File"/> names the pair.</summary>
public sealed record DoubleLine(Guid File, DateOnly Day, DateOnly FileDay, string FileName, string BankName, decimal Amount, string Currency);

/// <summary>A sum in its currency.</summary>
public sealed record DoubleSum(string Currency, decimal Amount);

/// <summary>
/// The clear pairs of one account with what a merge of the ones not left out would do: <see cref="Count"/> payments become one each, <see cref="TooMuch"/> is what stops counting as spending. <see cref="Fingerprint"/> names exactly this.
/// </summary>
public sealed record PairsView(Guid Account, string Name, IReadOnlyList<DoubleLine> Lines, int Count, IReadOnlyList<DoubleSum> TooMuch, string Fingerprint);

public sealed record PairsAsk(Guid Account, IReadOnlyList<Guid>? Leave = null);

/// <summary>Two accounts that are probably one, with what is now and what is after. Sums are in the currency of both.</summary>
public sealed record DoubleAccountsView(Guid File, Guid Bank, string FileName, string BankName, string Currency, int FileBookings, int BankBookings, int Pairs, int Kept, int OnlyFile,
    decimal? WorthNow, decimal? WorthAfter, decimal SpendingNow, decimal SpendingAfter, int Shares, string Fingerprint)
{
    /// <summary>Every booking that is only in the file is older than the bank's first.</summary>
    public bool OnlyOlder { get; init; }
    /// <summary>The payee of every taught transfer rule that the merge takes away because the other account's newer one says another target.</summary>
    public IReadOnlyList<string> LostRules { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore] public AccountFace? FileFace { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public AccountFace? BankFace { get; init; }
}

public sealed record AccountsAsk(Guid File, Guid Bank);

/// <summary>What a person agreed to: the accounts or the account and what is left out, with the fingerprint of the numbers that were shown.</summary>
public sealed record MergePairsInput(Guid Account, IReadOnlyList<Guid>? Leave, string Fingerprint);
public sealed record MergeAccountsInput(Guid File, Guid Bank, string Fingerprint);

public sealed record Merged(Guid Id, int Count);

internal static class MergeReads
{
    public static string Print(object shown) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(shown)));

    public static async Task<IReadOnlyDictionary<Guid, AccountFace>> FacesAsync(ISqlRead db, Guid userId, CancellationToken ct)
    {
        var batch = db.Batch();
        var faces = AccountFaces.Add(batch, userId);
        await batch.RunAsync(ct);
        return faces.Faces;
    }

    // the older of two rules of one payee and direction, where they say different targets once the two accounts are one (MergeStore deletes the older)
    private static async Task<List<string>> LostRulesAsync(ISqlRead db, Guid userId, Guid file, Guid bank, CancellationToken ct) =>
        await db.QueryAsync(
            """
            select coalesce((select b.counterparty from bookings b where b.user_id = $1 and b.account_id in ($2, $3) and b.counterparty_norm = r.counterparty_norm order by b.day desc, b.id limit 1), r.counterparty_norm)
            from transfer_rules r join transfer_rules o on o.user_id = $1 and o.account_id in ($2, $3) and o.account_id <> r.account_id and o.counterparty_norm = r.counterparty_norm and o.direction = r.direction
            where r.user_id = $1 and r.account_id in ($2, $3) and (r.updated_at, r.account_id = $2) < (o.updated_at, o.account_id = $2)
              and (case when r.target_account_id = $2 then $3 else r.target_account_id end) is distinct from (case when o.target_account_id = $2 then $3 else o.target_account_id end)
            order by r.counterparty_norm, r.direction
            """, r => r.GetString(0), ct, userId, file, bank);

    private sealed record Spent(Guid Id, Guid Account, string Currency, decimal Amount, bool Lines, bool Ignored, bool Counts, TransferRow Transfer);

    /// <summary>
    /// What these bookings count as spending now and would count after the pairs are one booking each, per currency and without its sign: the transfers as <see cref="Settle"/> leaves them, the split of the row that goes on the one
    /// that stays. With <paramref name="join"/> the two accounts become one (ARCHITECTURE 16.16): a transfer between them is none, and whether they count follows the account of files; then only their rows are summed.
    /// </summary>
    private static async Task<(Dictionary<string, decimal> Now, Dictionary<string, decimal> After)> SpendingAsync(ISqlRead db, Guid userId, IReadOnlyList<DoublePair> pairs, (Guid File, Guid Bank, bool Counts)? join, CancellationToken ct)
    {
        var stays = pairs.ToDictionary(p => p.Gone.Id, p => p.Keep.Id);
        var ids = stays.Keys.Concat(stays.Values).ToArray();
        Guid[] both = join is { } j ? [j.File, j.Bank] : [];
        var rows = await db.QueryAsync(
            """
            with want as (
              select unnest($2::uuid[]) as id
              union select id from bookings where user_id = $1 and account_id = any($3)
              union select o.id from bookings t join bookings o on o.user_id = $1 and o.transfer_id = t.transfer_id where t.user_id = $1 and t.id = any($2) and t.transfer_id is not null
            ),
            split as (select booking_id, coalesce(sum(amount) filter (where amount < 0), 0) as negative from booking_lines where user_id = $1 group by booking_id)
            select b.id, b.account_id, trim(b.currency), b.amount, b.is_ignored, a.in_spending, b.transfer_id, b.transfer_source, b.is_transfer, s.booking_id is not null, coalesce(s.negative, 0)
            from want w join bookings b on b.user_id = $1 and b.id = w.id join accounts a on a.user_id = $1 and a.id = b.account_id left join split s on s.booking_id = b.id
            """,
            r => new Spent(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetBoolean(9) ? -r.GetDecimal(10) : Math.Max(0, -r.GetDecimal(3)), r.GetBoolean(9), r.GetBoolean(4), r.GetBoolean(5),
                new(r.GetGuid(0), r.IsDBNull(6) ? null : r.GetGuid(6), r.IsDBNull(7) ? null : r.GetString(7), r.GetBoolean(8))), ct, userId, ids, both);
        var byId = rows.ToDictionary(r => r.Id);
        var links = ids.Where(byId.ContainsKey).Select(id => byId[id].Transfer.TransferId).OfType<Guid>().ToHashSet();
        var named = ids.ToHashSet();
        var said = Settle.Transfers([.. rows.Where(r => named.Contains(r.Id) || r.Transfer.TransferId is { } t && links.Contains(t)).Select(r => r.Transfer)], stays);
        var after = rows.Where(r => !stays.ContainsKey(r.Id)).ToDictionary(r => r.Id, r => said.GetValueOrDefault(r.Id) ?? new(r.Transfer.TransferId, r.Transfer.Source, r.Transfer.IsTransfer));
        if (join is { } two)
        {
            // a transfer between the two halves of one account is none
            Guid[] halves = [two.File, two.Bank];
            foreach (var link in after.Where(s => s.Value.TransferId is not null).GroupBy(s => s.Value.TransferId).Where(g => g.Count() > 1 && g.All(s => halves.Contains(byId[s.Key].Account))).ToList())
                foreach (var (id, state) in link.ToList())
                    after[id] = state.Source is null or "auto" ? new(null, null, false) : new(null, state.Source, true);
        }
        var split = stays.Where(s => byId.ContainsKey(s.Key) && byId[s.Key].Lines).ToDictionary(s => s.Value, s => byId[s.Key].Amount);
        bool Summed(Spent r) => !r.Ignored && (join is null || both.Contains(r.Account));
        static Dictionary<string, decimal> Sum(IEnumerable<(string Currency, decimal Amount)> all) =>
            all.Where(x => x.Amount != 0).GroupBy(x => x.Currency, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Sum(x => x.Amount), StringComparer.Ordinal);
        var now = Sum(rows.Where(r => Summed(r) && r.Counts && !r.Transfer.IsTransfer).Select(r => (r.Currency, r.Amount)));
        var then = Sum(rows.Where(r => Summed(r) && after.ContainsKey(r.Id) && !after[r.Id].IsTransfer && (join is { } x && both.Contains(r.Account) ? x.Counts : r.Counts))
            .Select(r => (r.Currency, !r.Lines && split.TryGetValue(r.Id, out var lines) ? lines : r.Amount)));
        return (now, then);
    }

    /// <summary>What stops counting as spending when these pairs are one booking each, per currency.</summary>
    public static async Task<List<DoubleSum>> TooMuchAsync(ISqlRead db, Guid userId, IReadOnlyList<DoublePair> pairs, CancellationToken ct)
    {
        if (pairs.Count == 0) return [];
        var (now, after) = await SpendingAsync(db, userId, pairs, null, ct);
        return [.. now.Keys.Union(after.Keys).Order(StringComparer.Ordinal).Select(c => new DoubleSum(c, now.GetValueOrDefault(c) - after.GetValueOrDefault(c))).Where(s => s.Amount != 0)];
    }

    public static async Task<(PairsView View, IReadOnlyList<DoublePair> Chosen)?> PairsAsync(ISqlRead db, Guid userId, PairsAsk ask, CancellationToken ct)
    {
        var state = await DoubleStore.ReadAsync(db, userId, ct);
        var mine = state.Pairs.Where(p => p.File.AccountId == ask.Account).ToList();
        var name = await db.QueryAsync("select name from accounts where user_id = $1 and id = $2", r => r.GetString(0), ct, userId, ask.Account);
        if (name.Count == 0) return null;
        var leave = (ask.Leave ?? []).ToHashSet();
        var chosen = mine.Where(p => !leave.Contains(p.File.Id)).ToList();
        var lines = mine.Select(p => new DoubleLine(p.File.Id, p.Bank.Day, p.File.Day, p.File.Counterparty, p.Bank.Counterparty, p.Bank.Amount, p.Bank.Currency)).ToList();
        var tooMuch = await TooMuchAsync(db, userId, chosen, ct);
        var print = Print(new { lines, Pairs = chosen.Select(p => new { F = p.File.Id, B = p.Bank.Id, X = p.File.UpdatedAt, Y = p.Bank.UpdatedAt }), tooMuch, name = name[0] });
        return (new(ask.Account, name[0], lines, chosen.Count, tooMuch, print), chosen);
    }

    /// <summary>The pair of a single question when "one payment" puts it together: a file's booking and the bank's, both booked, nothing by hand that contradicts; else null (then one is hidden).</summary>
    public static async Task<DoublePair?> SingleAsync(ISqlRead db, Guid userId, Guid older, Guid younger, DateOnly today, CancellationToken ct)
    {
        if (await SamePaymentStore.PairAsync(db, userId, older, younger, ct) is not { } rows || SamePayment.Asked(rows.Older, rows.Younger, today) is null) return null;
        return Single(rows, await db.QueryAsync(DoubleStore.ByIdSql, DoubleStore.ReadRow, ct, userId, new[] { older, younger }), today);
    }

    /// <summary><see cref="SingleAsync"/> on rows that are read: <paramref name="both"/> holds the two bookings of <paramref name="rows"/> (and may hold others).</summary>
    public static DoublePair? Single((PaymentRow Older, PaymentRow Younger) rows, IReadOnlyList<DoubleRow> all, DateOnly today)
    {
        if (SamePayment.Asked(rows.Older, rows.Younger, today) is null) return null;
        var both = all.Where(r => r.Id == rows.Older.Id || r.Id == rows.Younger.Id).ToList();
        var file = both.FirstOrDefault(r => r.Origin == PaymentOrigin.File);
        var bank = both.FirstOrDefault(r => r.Origin == PaymentOrigin.Bank);
        return file is not null && bank is not null && !Doubles.Contradicts(file, bank) ? new(file, bank) : null;
    }

    public static async Task<(DoubleAccountsView View, DoubleAccounts Two)?> AccountsAsync(ISqlRead db, Guid userId, AccountsAsk ask, CancellationToken ct, DoubleStore.State? read = null)
    {
        var state = read ?? await DoubleStore.ReadAsync(db, userId, ct);
        if (state.Accounts.FirstOrDefault(a => a.File.Id == ask.File && a.Bank.Id == ask.Bank) is not { } two) return null;
        Guid[] ids = [ask.File, ask.Bank];
        var accounts = (await db.QueryAsync("select id, in_net_worth, in_spending, kind from accounts where user_id = $1 and id = any($2)", r => (Id: r.GetGuid(0), Worth: r.GetBoolean(1), Spending: r.GetBoolean(2), Kind: r.GetString(3)), ct, userId, ids)).ToDictionary(a => a.Id);
        var (file, bank) = (accounts[ask.File], accounts[ask.Bank]);
        var joined = two.Pairs.Where(p => p.Clear).ToList();
        var balances = await db.QueryAsync("select id, account_id, amount, trim(currency), type, source, as_of, captured_at from balances where user_id = $1 and account_id = any($2)",
            r => new Balance(r.GetGuid(0), r.GetGuid(1), r.GetDecimal(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetFieldValue<DateOnly>(6), r.Time(7)), ct, userId, ids);
        decimal? Of(IEnumerable<Balance> of) => CurrentBalance.Choose(of, two.File.Currency).Headline?.Amount;
        var (a, b) = (Of(balances.Where(x => x.AccountId == ask.File)), Of(balances.Where(x => x.AccountId == ask.Bank)));
        decimal? now = a is null && b is null ? null : (file.Worth ? a ?? 0 : 0) + (bank.Worth ? b ?? 0 : 0);
        // the balances of the one account: the bank's, the file's from before the bank's first, and what a person typed
        var first = balances.Where(x => x.AccountId == ask.Bank).Select(x => (DateOnly?)x.AsOf).Min();
        decimal? after = a is null && b is null ? null : file.Worth ? Of(balances.Where(x => x.AccountId == ask.Bank || first is null || x.AsOf < first || x.Source == "manual")) : 0;
        var (spending, then) = await SpendingAsync(db, userId, joined, (ask.File, ask.Bank, file.Spending), ct);
        var (spentNow, spentAfter) = (spending.GetValueOrDefault(two.File.Currency), then.GetValueOrDefault(two.File.Currency));
        var with = await db.QueryAsync("select s.account_id, s.person_id, s.mode from account_shares s join accounts x on x.id = s.account_id where x.user_id = $1 and x.id = any($2) order by 1, 2",
            r => new { Account = r.GetGuid(0), Person = r.GetGuid(1), Mode = r.GetString(2) }, ct, userId, ids);
        var shares = with.Select(s => s.Person).Distinct().Count();
        var lost = await LostRulesAsync(db, userId, ask.File, ask.Bank, ct);
        var names = new { File = two.File.Name, Bank = two.Bank.Name };
        var print = Print(new { names, two.File.Bookings, Other = two.Bank.Bookings, Pairs = two.Pairs.Select(p => new { F = p.File.Id, B = p.Bank.Id, p.Clear, X = p.File.UpdatedAt, Y = p.Bank.UpdatedAt }), now, after, spentNow, spentAfter, with, lost });
        var paired = two.Pairs.Select(p => p.File.Id).ToArray();
        var older = two.Bank.First is { } begins && (await db.QueryAsync("select count(*) from bookings where user_id = $1 and account_id = $2 and status = 'booked' and not id = any($3) and day >= $4",
            r => r.GetInt64(0), ct, userId, ask.File, paired, begins))[0] == 0;
        var faces = await FacesAsync(db, userId, ct);
        return (new(ask.File, ask.Bank, names.File, names.Bank, two.File.Currency, two.File.Bookings, two.Bank.Bookings, joined.Count, two.Pairs.Count - joined.Count, two.File.Bookings - two.Pairs.Count, now, after, spentNow, spentAfter, shares, print)
        {
            OnlyOlder = older, LostRules = lost, FileFace = faces.GetValueOrDefault(ask.File), BankFace = faces.GetValueOrDefault(ask.Bank),
        }, two);
    }
}

[NoTool("the list a person looks through before they put payments together")]
public sealed class ReadDoublePairs : Service<PairsAsk, PairsView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<PairsView>> Run(Call<PairsAsk> c) => await MergeReads.PairsAsync(c.Sql, c.UserId, c.In, c.Ct) is { } found ? found.View : Error.NotFound();
}

[NoTool("the numbers a person sees before they put two accounts together")]
public sealed class ReadDoubleAccounts : Service<AccountsAsk, DoubleAccountsView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<DoubleAccountsView>> Run(Call<AccountsAsk> c) => await MergeReads.AccountsAsync(c.Sql, c.UserId, c.In, c.Ct) is { } found ? found.View : Error.NotFound();
}

internal static class MergeErrors
{
    public static Error Changed => Error.Conflict("merge.changed", "Something changed since the numbers were shown. Look at them again.");
}

[NoTool("nothing is put together by an AI")]
public sealed class MergeDoublePairs(MergeStore merges, AppAuditStore audit) : Service<MergePairsInput, Merged>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<Merged>> Run(Call<MergePairsInput> c)
    {
        await MergeStore.LockAsync(c.Tx, c.UserId, c.Ct);
        if (await MergeReads.PairsAsync(c.Tx, c.UserId, new(c.In.Account, c.In.Leave), c.Ct) is not { } found) return Error.NotFound();
        if (found.View.Fingerprint != c.In.Fingerprint || found.Chosen.Count == 0) return MergeErrors.Changed;
        var id = await merges.BeginAsync(c.Tx, c.UserId, "bookings", c.In.Account, null, found.View.Name, found.Chosen.Count, c.Ct);
        await merges.PutTogetherAsync(c.Tx, c.UserId, found.Chosen, c.Ct);
        await MergeStore.EndAsync(c.Tx, c.Ct);
        await audit.AddAsync(c.Tx, c.UserId, "merge.bookings", id, new Dictionary<string, string> { ["pairs"] = found.Chosen.Count.ToString() }, c.Ct);
        return new Merged(id, found.Chosen.Count);
    }
}

[NoTool("nothing is put together by an AI")]
public sealed class MergeDoubleAccounts(MergeStore merges, AppAuditStore audit) : Service<MergeAccountsInput, Merged>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<Merged>> Run(Call<MergeAccountsInput> c)
    {
        await MergeStore.LockAsync(c.Tx, c.UserId, c.Ct);
        if (await MergeReads.AccountsAsync(c.Tx, c.UserId, new(c.In.File, c.In.Bank), c.Ct) is not { } found) return Error.NotFound();
        if (found.View.Fingerprint != c.In.Fingerprint) return MergeErrors.Changed;
        var id = await merges.BeginAsync(c.Tx, c.UserId, "accounts", c.In.Bank, c.In.File, found.View.FileName, found.View.Pairs, c.Ct);
        // an error rolls the whole transaction back
        if (await merges.JoinAsync(c.Tx, c.UserId, found.Two, c.Ct) is { } refused) return refused;
        await MergeStore.EndAsync(c.Tx, c.Ct);
        await audit.AddAsync(c.Tx, c.UserId, "merge.accounts", id, new Dictionary<string, string> { ["pairs"] = found.View.Pairs.ToString() }, c.Ct);
        return new Merged(id, found.View.Pairs);
    }
}

/// <summary>"Sind zwei Konten": the question about these two never comes back (until taken back).</summary>
[NoTool("a person's own answer on the page")]
public sealed class SayTwoAccounts(TimeProvider time) : Service<AccountsAsk, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<AccountsAsk> c)
    {
        var db = new Finance.Logic.TxDb(c.Tx);
        await PersonLock.TakeAsync(db, c.UserId, c.Ct);
        if ((await db.QueryAsync("select 1 from accounts where user_id = $1 and id = any($2)", r => r.GetInt32(0), c.Ct, c.UserId, new[] { c.In.File, c.In.Bank })).Count != 2) return Error.NotFound();
        await SamePaymentAnswers.StoreAsync(db, c.UserId, Doubles.TwoKey(c.In.File, c.In.Bank), HintStore.Ignored, time.GetUtcNow(), c.Ct);
        return new None();
    }
}

/// <summary>The answer to a single question on a page. <see cref="Merge"/> is what the page showed that "one payment" does: put the two together, or only hide one.</summary>
public sealed record SamePaymentAnswer(string? Key, string? Answer, bool Merge);

/// <summary>The id of the merge when the two were put together, so that it can be taken back.</summary>
public sealed record SamePaymentDone(Guid? Merge);

/// <summary>"Eine Zahlung" or "Zwei Zahlungen" from a page: a file's booking and the bank's are put together (ARCHITECTURE 16.16), any other pair hides one as before.</summary>
[NoTool("may put two bookings together, which no AI does; a tool answers with AnswerHint, which only hides")]
public sealed class AnswerSamePayment(MergeStore merges, TimeProvider time, PersonDay days, AppAuditStore audit) : Service<SamePaymentAnswer, SamePaymentDone>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<SamePaymentDone>> Run(Call<SamePaymentAnswer> c)
    {
        if (!SamePayment.TryKey(c.In.Key?.Trim(), out var older, out var younger) || c.In.Answer is not (HintStore.Done or HintStore.Ignored)) return Error.NotFound();
        await MergeStore.LockAsync(c.Tx, c.UserId, c.Ct);
        if (c.In.Answer == HintStore.Done)
        {
            var pair = await MergeReads.SingleAsync(c.Tx, c.UserId, older, younger, days.Today, c.Ct);
            if (pair is null != !c.In.Merge) return MergeErrors.Changed;
            if (pair is not null)
            {
                var name = pair.Bank.Counterparty.Length > 0 ? pair.Bank.Counterparty : pair.File.Counterparty;
                var id = await merges.BeginAsync(c.Tx, c.UserId, "bookings", pair.Bank.AccountId, null, name, 1, c.Ct);
                await merges.PutTogetherAsync(c.Tx, c.UserId, [pair], c.Ct);
                await MergeStore.EndAsync(c.Tx, c.Ct);
                await audit.AddAsync(c.Tx, c.UserId, "merge.bookings", id, new Dictionary<string, string> { ["pairs"] = "1" }, c.Ct);
                return new SamePaymentDone(id);
            }
        }
        return await SamePaymentAnswers.AnswerAsync(c.Tx, time, days, c.UserId, older, younger, c.In.Answer, c.Ct) is { } refused ? refused : new SamePaymentDone(null);
    }
}

[NoTool("a person takes back what they put together")]
public sealed class UndoMerge(MergeStore merges, AppAuditStore audit) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        await MergeStore.LockAsync(c.Tx, c.UserId, c.Ct);
        return await merges.UndoAsync(c.Tx, audit, c.UserId, c.In.Id, c.Ct) is { } refused ? refused : new None();
    }
}
