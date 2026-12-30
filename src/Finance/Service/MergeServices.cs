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

/// <summary>One payment that is here twice, as the list shows it: the day of the bank, both names, the amount. <see cref="File"/> names the pair.</summary>
public sealed record DoubleLine(Guid File, DateOnly Day, string FileName, string BankName, decimal Amount, string Currency);

/// <summary>A sum in its currency.</summary>
public sealed record DoubleSum(string Currency, decimal Amount);

/// <summary>
/// The clear pairs of one account with what a merge of the ones not left out would do: <see cref="Count"/> payments become one each, <see cref="TooMuch"/> is what stops counting as spending. <see cref="Fingerprint"/> names exactly this.
/// </summary>
public sealed record PairsView(Guid Account, string Name, IReadOnlyList<DoubleLine> Lines, int Count, IReadOnlyList<DoubleSum> TooMuch, string Fingerprint);

public sealed record PairsAsk(Guid Account, IReadOnlyList<Guid>? Leave = null);

/// <summary>Two accounts that are probably one, with what is now and what is after. Sums are in the currency of both.</summary>
public sealed record DoubleAccountsView(Guid File, Guid Bank, string FileName, string BankName, string Currency, int FileBookings, int BankBookings, int Pairs, int Kept, int OnlyFile,
    decimal? WorthNow, decimal? WorthAfter, decimal SpendingNow, decimal SpendingAfter, int Shares, string Fingerprint);

public sealed record AccountsAsk(Guid File, Guid Bank);

/// <summary>What a person agreed to: the accounts or the account and what is left out, with the fingerprint of the numbers that were shown.</summary>
public sealed record MergePairsInput(Guid Account, IReadOnlyList<Guid>? Leave, string Fingerprint);
public sealed record MergeAccountsInput(Guid File, Guid Bank, string Fingerprint);

public sealed record Merged(Guid Id, int Count);

internal static class MergeReads
{
    public static string Print(object shown) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(shown)));

    /// <summary>The spending (without its sign, per currency) of these bookings as the analysis counts them.</summary>
    public static async Task<List<DoubleSum>> SpendingAsync(ISqlRead db, Guid userId, Guid[] bookings, CancellationToken ct) =>
        await db.QueryAsync("select trim(currency), -sum(amount) from counted_rows where user_id = $1 and booking_id = any($2) and amount < 0 group by 1 order by 1", r => new DoubleSum(r.GetString(0), r.GetDecimal(1)), ct, userId, bookings);

    public static async Task<(PairsView View, IReadOnlyList<DoublePair> Chosen)?> PairsAsync(ISqlRead db, Guid userId, PairsAsk ask, CancellationToken ct)
    {
        var state = await DoubleStore.ReadAsync(db, userId, ct);
        var mine = state.Pairs.Where(p => p.File.AccountId == ask.Account).ToList();
        var name = await db.QueryAsync("select name from accounts where user_id = $1 and id = $2", r => r.GetString(0), ct, userId, ask.Account);
        if (name.Count == 0) return null;
        var leave = (ask.Leave ?? []).ToHashSet();
        var chosen = mine.Where(p => !leave.Contains(p.File.Id)).ToList();
        var lines = mine.Select(p => new DoubleLine(p.File.Id, p.Bank.Day, p.File.Counterparty, p.Bank.Counterparty, p.Bank.Amount, p.Bank.Currency)).ToList();
        var tooMuch = await SpendingAsync(db, userId, [.. chosen.Select(p => p.Gone.Id)], ct);
        var print = Print(new { Pairs = chosen.Select(p => new { F = p.File.Id, B = p.Bank.Id, X = p.File.UpdatedAt, Y = p.Bank.UpdatedAt }), tooMuch, name = name[0] });
        return (new(ask.Account, name[0], lines, chosen.Count, tooMuch, print), chosen);
    }

    /// <summary>The pair of a single question when "one payment" puts it together: a file's booking and the bank's, both booked, nothing by hand that contradicts; else null (then one is hidden).</summary>
    public static async Task<DoublePair?> SingleAsync(ISqlRead db, Guid userId, Guid older, Guid younger, DateOnly today, CancellationToken ct)
    {
        if (await SamePaymentStore.PairAsync(db, userId, older, younger, ct) is not { } rows || SamePayment.Asked(rows.Older, rows.Younger, today) is null) return null;
        var both = await db.QueryAsync(DoubleStore.ByIdSql, DoubleStore.ReadRow, ct, userId, new[] { older, younger });
        var file = both.FirstOrDefault(r => r.Origin == PaymentOrigin.File);
        var bank = both.FirstOrDefault(r => r.Origin == PaymentOrigin.Bank);
        return file is not null && bank is not null && !Doubles.Contradicts(file, bank) ? new(file, bank) : null;
    }

    public static async Task<(DoubleAccountsView View, DoubleAccounts Two)?> AccountsAsync(ISqlRead db, Guid userId, AccountsAsk ask, CancellationToken ct)
    {
        var state = await DoubleStore.ReadAsync(db, userId, ct);
        if (state.Accounts.FirstOrDefault(a => a.File.Id == ask.File && a.Bank.Id == ask.Bank) is not { } two) return null;
        Guid[] ids = [ask.File, ask.Bank];
        var accounts = (await db.QueryAsync("select id, in_net_worth, in_spending, kind from accounts where user_id = $1 and id = any($2)", r => (Id: r.GetGuid(0), Worth: r.GetBoolean(1), Spending: r.GetBoolean(2), Kind: r.GetString(3)), ct, userId, ids)).ToDictionary(a => a.Id);
        var (file, bank) = (accounts[ask.File], accounts[ask.Bank]);
        var joined = two.Pairs.Where(p => !p.Contradicts).ToList();
        var balances = await db.QueryAsync("select id, account_id, amount, trim(currency), type, source, as_of, captured_at from balances where user_id = $1 and account_id = any($2)",
            r => new Balance(r.GetGuid(0), r.GetGuid(1), r.GetDecimal(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetFieldValue<DateOnly>(6), r.Time(7)), ct, userId, ids);
        decimal? Of(Guid account) => CurrentBalance.Choose(balances.Where(b => b.AccountId == account), two.File.Currency).Headline?.Amount;
        var (a, b) = (Of(ask.File), Of(ask.Bank));
        decimal? now = a is null && b is null ? null : (file.Worth ? a ?? 0 : 0) + (bank.Worth ? b ?? 0 : 0);
        decimal? after = a is null && b is null ? null : file.Worth ? b ?? a : 0;
        // the whole spending of the two, as it is counted now, and as the one account would count it (it follows what the account of files says)
        const string Spent = "select coalesce(-sum(amount), 0) from {0} where user_id = $1 and account_id = any($2) and currency = $3 and amount < 0";
        var spentNow = (await db.QueryAsync(string.Format(Spent, "counted_rows"), r => r.GetDecimal(0), ct, userId, ids, two.File.Currency))[0];
        var spentAll = (await db.QueryAsync(string.Format(Spent, "all_counted_rows"), r => r.GetDecimal(0), ct, userId, ids, two.File.Currency))[0];
        var gone = (await db.QueryAsync("select coalesce(-sum(amount), 0) from all_counted_rows where user_id = $1 and booking_id = any($2) and currency = $3 and amount < 0", r => r.GetDecimal(0), ct, userId, joined.Select(p => p.Gone.Id).ToArray(), two.File.Currency))[0];
        var spentAfter = file.Spending ? spentAll - gone : 0;
        var shares = (await db.QueryAsync("select count(distinct s.person_id)::int from account_shares s join accounts x on x.id = s.account_id where x.user_id = $1 and x.id = any($2)", r => r.GetInt32(0), ct, userId, ids))[0];
        var names = new { File = two.File.Name, Bank = two.Bank.Name };
        var print = Print(new { names, two.File.Bookings, Other = two.Bank.Bookings, Pairs = two.Pairs.Select(p => new { F = p.File.Id, B = p.Bank.Id, p.Contradicts, X = p.File.UpdatedAt, Y = p.Bank.UpdatedAt }), now, after, spentNow, spentAfter, shares });
        return (new(ask.File, ask.Bank, names.File, names.Bank, two.File.Currency, two.File.Bookings, two.Bank.Bookings, joined.Count, two.Pairs.Count - joined.Count, two.File.Bookings - two.Pairs.Count, now, after, spentNow, spentAfter, shares, print), two);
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
public sealed class AnswerSamePayment(MergeStore merges, TimeProvider time, AppAuditStore audit) : Service<SamePaymentAnswer, SamePaymentDone>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<SamePaymentDone>> Run(Call<SamePaymentAnswer> c)
    {
        if (!SamePayment.TryKey(c.In.Key?.Trim(), out var older, out var younger) || c.In.Answer is not (HintStore.Done or HintStore.Ignored)) return Error.NotFound();
        await MergeStore.LockAsync(c.Tx, c.UserId, c.Ct);
        if (c.In.Answer == HintStore.Done)
        {
            var pair = await MergeReads.SingleAsync(c.Tx, c.UserId, older, younger, DateOnly.FromDateTime(time.GetLocalNow().DateTime), c.Ct);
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
        return await SamePaymentAnswers.AnswerAsync(c.Tx, time, c.UserId, older, younger, c.In.Answer, c.Ct) is { } refused ? refused : new SamePaymentDone(null);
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
