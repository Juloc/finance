using System.Text.Json;
using Base.Core;
using Base.Data;
using Finance.Banks.EnableBanking;
using Finance.Banks.FinTs;
using Finance.Sources;

namespace Finance.Banks;

/// <summary>
/// "Aus gespeicherten Bankdaten neu einlesen": the answers the bank gave for one bank account (kept sealed at every read, <see cref="SourceStore"/>) go through the same row pipeline as a read
/// (<see cref="BankSyncStore.ApplyPageAsync"/>), oldest first, and no call goes to the bank. The ingest is idempotent: a row that is there stays as it is (a person's own fields are never touched), a row that is
/// missing (deleted, or never read well) comes back. Nothing is resolved, ended or paired by a replay, and no balance is written (a kept balance is an old figure, not today's). The run is written with the trigger
/// <c>replay</c>; the connection's state, schedule and failures are not touched. The same lock as a read keeps a replay and a read of one connection apart.
/// </summary>
public sealed class BankReplayService(BankSyncStore store, SourceStore dumps, IbanToken tokens, TimeProvider time, ILogger<BankReplayService> log)
{
    public const string NothingKept = "bank.nothing_kept";

    public async Task<Result<SyncSummary>> ReplayAsync(Guid userId, Guid bankAccountId, CancellationToken ct)
    {
        if (await store.ReplayTargetAsync(userId, bankAccountId, ct) is not { } target) return Error.NotFound();
        return await RunAsync(userId, target.ConnectionId, [(bankAccountId, target)], ct);
    }

    /// <summary>The same for every bank account of one connection that fills an account and has kept answers: one run for the whole connection.</summary>
    public async Task<Result<SyncSummary>> ReplayConnectionAsync(Guid userId, Guid connectionId, CancellationToken ct)
    {
        var targets = await store.ReplayTargetsOfConnectionAsync(userId, connectionId, ct);
        return targets.Count == 0 ? Error.NotFound() : await RunAsync(userId, connectionId, targets, ct);
    }

    private async Task<Result<SyncSummary>> RunAsync(Guid userId, Guid connectionId, IReadOnlyList<(Guid BankAccountId, ReplayTarget Target)> targets, CancellationToken ct)
    {
        await using var lease = await store.TryLockAsync(connectionId, ct);
        if (lease is null) return Error.Conflict("bank.sync_running", "This bank is being read right now.");
        var (started, runId, counts) = (time.GetUtcNow(), Ids.New(), new SyncCounts());
        foreach (var (bankAccountId, target) in targets) await ApplyAsync(userId, bankAccountId, target, runId, counts, ct);
        if (counts["pages"] == 0) return Error.Conflict(NothingKept, "No answer of the bank is kept for this account.");
        await store.RecordReplayAsync(userId, connectionId, runId, started, "success", null, counts, ct);
        // counts only, never a body
        log.LogInformation("Bank: a replay of kept answers ended: {Pages} answers, {New} new rows", counts["pages"], counts["new"]);
        return new SyncSummary("success", null, JsonDocument.Parse(counts.ToJson()).RootElement.Clone());
    }

    private async Task ApplyAsync(Guid userId, Guid bankAccountId, ReplayTarget target, Guid runId, SyncCounts counts, CancellationToken ct)
    {
        var fints = target.Provider == "fints";
        var answers = await dumps.AnswersAsync(userId, bankAccountId, [fints ? SourceKinds.FinTsStatement : SourceKinds.EbTransactions], ct);
        foreach (var answer in answers)
        {
            counts.Add("pages");
            // every answer is its own read: the same row in two answers is the same booking, not a bank that repeats itself
            var read = new BankIngest.ReadState { Past = true };
            IReadOnlyList<KeyedRow> rows;
            IReadOnlyDictionary<string, int> refused;
            if (fints) (rows, refused) = FinTsRows.Read(FinTsResponseParser.TransactionsOfRaw(answer.Body), target.AccountId.ToString(), tokens, read);
            else
            {
                using var doc = JsonDocument.Parse(answer.Body);
                if (EbRows.ParsePage(doc.RootElement.Clone(), bankAccountId.ToString(), target.Currency, tokens) is not { } page) { counts.Flag(SyncCounts.RowsUnreadable); continue; }
                (rows, refused) = (BankIngest.Keys(target.AccountId, page.Rows, read), page.Refused);
            }
            foreach (var (reason, n) in refused) counts.Refuse(reason, n);
            await store.ApplyPageAsync(userId, target.AccountId, rows, read, counts, ct, new OriginStamp("replay", null, runId, answer.Id));
        }
    }
}
