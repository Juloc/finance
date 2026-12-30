using Finance.Accounts;
using System.Text.Json;
using Base.Core;
using Finance.Banks.EnableBanking;
using Finance.Imports;

namespace Finance.Banks.FinTs;

/// <summary>
/// The read of a FinTS connection (ARCHITECTURE 6.9), the counterpart of <see cref="BankSyncService"/> for the one bank that has no PSD2 interface. One
/// dialog serves cash accounts and depots. A cash account is read for the setting's days back from today <b>on every sync</b> (no incremental window:
/// the keys make it idempotent) and its pages are applied and resolved by the same store as Enable Banking's; a depot's MT535 is kept sealed and read by
/// nobody yet. A TAN in the middle of a read parks the dialog and stops: the runner never asks for a TAN twice, because a connection in
/// <c>tan_needed</c> has no time. A wrong PIN is never tried again by itself.
/// </summary>
public sealed class FinTsSyncService(BankSyncStore store, AccountIdStore ids, FinTsStore fints, Finance.Sources.SourceStore dumps, Func<FinTsClient> clients, IbanToken tokens, BankConfig config, TimeProvider time, ILogger<FinTsSyncService> log)
{
    /// <summary>At most this many pages of touchdowns an account and read: a fuse against a bank that never ends its list.</summary>
    public const int MaxPages = 50;

    private static readonly Error Off = Error.Conflict(FinTsFailure.Off, "FinTS is not set up on this installation: the product id is missing.");

    private DateOnly Today => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    /// <summary>What a dialog left: whether every account was read to its end, a TAN the bank wants, a failure that ended it, and the data cache the bank updated.</summary>
    private sealed record Outcome(bool Complete, FinTsParked? Tan, FinTsFailure? Failure, FinTsFailure? AccountFailure, FinTsBankParameters Parameters);

    /// <summary>One account's read: the session after it, and a TAN if the bank asked for one.</summary>
    private sealed record AccountRead(FinTsSessionState Session, FinTsParked? Tan, bool Complete);

    public async Task<Result<SyncSummary>> SyncAsync(Guid userId, Guid connectionId, string trigger, Guid? onlyBankAccount, CancellationToken ct)
    {
        if (await store.LoadTargetAsync(userId, connectionId, "fints", ct) is not { State: "active" or "failing" or "tan_needed" }) return Error.NotFound();
        await using var lease = await store.TryLockAsync(connectionId, ct);
        if (lease is null) return Error.Conflict("bank.sync_running", "This bank is being read right now.");
        // looked at again inside the lock: another run may just have ended it
        if (await store.LoadTargetAsync(userId, connectionId, "fints", ct) is not { State: "active" or "failing" or "tan_needed" } target) return Error.NotFound();
        var started = time.GetUtcNow();
        var runId = Ids.New();
        if (await config.FintsProductIdAsync(ct) is not { Length: > 0 } productId)
        {
            // a failed run, not a silent refusal: the connection backs off and the page says why it is old (BANKS-6)
            await store.RecordCrashAsync(userId, connectionId, trigger, started, await config.MinIntervalAsync(ct), ct, FinTsFailure.Off);
            return Off;
        }
        // three wrong PINs lock the access at the bank: not even a person's refresh asks again, only a new PIN does
        if (target.State == "failing" && target.ErrorCode is FinTsFailure.PinWrong or FinTsFailure.AccessLocked or FinTsFailure.RenewAtBank) return Error.Conflict(target.ErrorCode!, "The bank refused the login.");
        if (await fints.FindAsync(userId, connectionId, ct) is not { } stored) return Error.NotFound();
        if (stored.State == "tan_needed" && stored.Secret?.Parked is not null) return Error.Conflict(FinTsFailure.TanPending, "A TAN is waiting for an answer.");

        var counts = new SyncCounts();
        var outcome = stored.Secret is { } secret
            ? await ReadAsync(userId, target, secret, productId, onlyBankAccount, counts, runId, ct)
            : new Outcome(false, null, new("secret_missing", FinTsFailure.SecretMissing, null), null, default!);

        var (result, failure, update) = await ConcludeAsync(target, outcome, onlyBankAccount is not null, ct);
        // a refused PIN is written down first and by itself: a crash before the run is recorded must never leave the connection `active`, which would ask the bank again with the same PIN (three wrong ones lock the access)
        if (failure is { NeedsPerson: true }) await fints.SetFailingAsync(userId, connectionId, failure.Code, ct);
        // the bank's data cache and a parked TAN are kept before the run is written; a secret that did not open is not written back
        if (stored.Secret is { } kept && outcome.Failure?.Code != FinTsFailure.SecretMissing)
            await fints.SaveSecretAsync(userId, connectionId, kept with { Parameters = outcome.Parameters, Parked = outcome.Tan }, ct);
        await store.RecordRunAsync(userId, connectionId, trigger, started, result, failure?.Code ?? outcome.AccountFailure?.Code, failure?.BankCode ?? outcome.AccountFailure?.BankCode,
            failure?.Kind ?? (outcome.Tan is not null ? "tan" : null), counts, update, ct, runId);
        log.LogInformation("Bank: a {Trigger} read of a FinTS bank ended {Result}", trigger, result);
        return new SyncSummary(result, failure?.Code ?? outcome.AccountFailure?.Code, JsonDocument.Parse(counts.ToJson()).RootElement.Clone());
    }

    private async Task<Outcome> ReadAsync(Guid userId, SyncTarget target, FinTsSecret secret, string productId, Guid? onlyBankAccount, SyncCounts counts, Guid runId, CancellationToken ct)
    {
        var (bank, client, credentials) = (FinTsBanks.Default, clients(), new FinTsCredentials(secret.Login, secret.Pin, productId));
        var parameters = secret.Parameters;
        var (complete, current) = (true, (SyncAccount?)null);
        FinTsSessionState? session = null;
        try
        {
            var opened = await client.OpenAsync(bank, credentials, parameters, ct);
            if (!opened.IsOpen) return new(false, new(opened.Session, opened.Challenge!), null, null, opened.Session.Parameters);
            session = opened.Session;
            foreach (var account in target.Accounts.Where(a => onlyBankAccount is null || a.Id == onlyBankAccount))
            {
                current = account;
                if (session.Parameters.Accounts.FirstOrDefault(a => FinTsRows.CanBeKeyed(a) && FinTsRows.Identity(tokens, a) == account.Identity) is not { } known)
                {
                    // the bank no longer lists this account: said, never silently dropped
                    (complete, current) = (false, null);
                    counts.Flag(SyncCounts.AccountSyncFailed);
                    continue;
                }
                await store.AdoptBankKindAsync(userId, account.Id, known.CashAccountType, ct);
                // the account's other identifications (number with bank code, depot number), kept at every read: the list is in hand, the write is idempotent
                await ids.AddAsync(userId, account.AccountId, account.Id, AccountIds.FromFinTs(known, tokens), known.IsDepot ? default : (AccountIds.IbanOf(known.Iban), AccountNumbers.Bic(known.Bic)), ct);
                var read = known.IsDepot ? await ReadDepotAsync(userId, client, bank, credentials, session, known, account, counts, ct) : await ReadCashAsync(userId, client, bank, credentials, session, known, account, counts, target.Id, runId, ct);
                session = read.Session;
                complete &= read.Complete;
                if (read.Tan is not null) return new(false, read.Tan, null, null, session.Parameters);
            }
            await client.EndAsync(bank, credentials, session, ct);
            return new(complete, null, null, null, session.Parameters);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            var failure = FinTsFailure.Of(e, log, "sync", secret.Login, secret.Pin);
            if (current is not null) await store.FinishAccountAsync(userId, current.Id, false, null, failure.Code, ct);
            return new(false, null, failure, null, session?.Parameters ?? parameters);
        }
    }

    /// <summary>
    /// A cash account: the balance, then the transactions page by page (the bank's touchdown), each page applied at once. Pending rows are resolved only
    /// after a complete read, and only inside the window that was asked for: a row older than it was not asked about.
    /// </summary>
    private async Task<AccountRead> ReadCashAsync(Guid userId, FinTsClient client, FinTsBankProfile bank, FinTsCredentials credentials, FinTsSessionState session, FinTsAccount known, SyncAccount account, SyncCounts counts, Guid connectionId, Guid runId, CancellationToken ct)
    {
        var today = Today;
        var from = await store.WindowAsync(userId, account.AccountId, today.AddDays(-await config.FintsHistoryDaysAsync(ct)), today, ct) ?? today;

        var balance = await client.GetBalanceAsync(bank, credentials, session, known, ct);
        if (balance.Kind is FinTsResultKind.TanRequired or FinTsResultKind.TanPending) return new(balance.Session, new(balance.Session, balance.Challenge!), false);
        session = balance.Session;
        Money? money = null;
        if (balance.Value is { } figure && Money.Of(figure.Amount, figure.Currency) is { Ok: true } made) money = made.Value;
        else counts.Flag(SyncCounts.BalanceUnreadable);

        var (read, seen, pages, complete, newest) = (new BankIngest.ReadState(), new HashSet<string>(StringComparer.Ordinal), 0, true, (DateOnly?)null);
        var reached = false;     // the end of the list, whatever single rows were like
        string? touchdown = null;
        // on an account a file brought bookings to, the pages are applied together at the end (which booking a row takes over is decided over all of them)
        var held = await store.HasFileRowsAsync(userId, account.AccountId, ct) ? new List<BankPage>() : null;
        void Took(PageApplied applied)
        {
            if (applied.Duplicates > 0) { complete = false; counts.Flag(SyncCounts.RowsUnreadable); }
            seen.UnionWith(applied.SeenKeys);
            if (applied.NewestBooked is { } day && (newest is null || day > newest)) newest = day;
        }
        async Task ApplyHeldAsync()
        {
            if (held is not { Count: > 0 }) return;
            foreach (var applied in await store.ApplyPagesAsync(userId, account.AccountId, held, read, counts, ct)) Took(applied);
            held.Clear();
        }
        while (true)
        {
            var page = await client.GetTransactionsAsync(bank, credentials, session, known, from, today, touchdown, ct);
            session = page.Session;
            if (page.Kind is FinTsResultKind.TanRequired or FinTsResultKind.TanPending) { await ApplyHeldAsync(); return new(session, new(session, page.Challenge!), false); }
            pages++;
            counts.Add("pages");
            // the statements as the bank sent them stay (sealed, once per content): a better reader can read them again without a TAN
            var dump = await dumps.KeepAsync(userId, Finance.Sources.SourceKinds.FinTsStatement, "fints", "", client.LastStatementRaw, account.AccountId, connectionId, account.Id, ct);
            var (rows, refused) = FinTsRows.Read(page.Value ?? [], account.AccountId.ToString(), tokens, read);
            foreach (var (reason, n) in refused) counts.Refuse(reason, n);
            if (refused.Count > 0) { complete = false; counts.Flag(SyncCounts.RowsUnreadable); }
            var keyed = new BankPage(rows, new Finance.Sources.OriginStamp("bank", null, runId, dump));
            if (held is not null) held.Add(keyed);
            else Took(await store.ApplyPageAsync(userId, account.AccountId, keyed.Rows, read, counts, ct, keyed.Origin));
            if (string.IsNullOrWhiteSpace(touchdown = page.Touchdown)) { reached = true; break; }
            if (pages >= MaxPages) { counts.Flag(SyncCounts.HistoryPageLimit); complete = false; break; }
        }

        await ApplyHeldAsync();
        if (reached)
        {
            var (resolved, ended) = await store.ResolvePendingAsync(userId, account.AccountId, seen, from, today, complete ? null : today.AddDays(-BankSyncStore.SurelyGone), ct);
            counts.Add("resolved", resolved);
            counts.Add("ended", ended);
        }
        var (superseded, endedBy) = await store.SupersedePendingAsync(userId, account.AccountId, ct);
        counts.Add("superseded", superseded);
        counts.Add("ended", endedBy);
        // the figure comes after the rows of the same read; the bank's date is true as of itself, a date in the future is pulled back to today
        if (money is not null) counts.Add("balances", await store.AddBalancesAsync(userId, account.AccountId, "fints", [new("CLBD", money, balance.Value!.Date is { } d && d <= today ? d : today)], today, ct));
        await store.FinishAccountAsync(userId, account.Id, complete, newest, null, ct);
        return new(session, null, complete);
    }

    /// <summary>
    /// A depot: the reports (MT535) as the bank sent them, sealed and kept, the last 10. Nothing is derived from them here: a position is never stored
    /// (ARCHITECTURE 1.1). What the log gets of the answer is its shape (segments and field names), never a name, an identifier or a value.
    /// </summary>
    private async Task<AccountRead> ReadDepotAsync(Guid userId, FinTsClient client, FinTsBankProfile bank, FinTsCredentials credentials, FinTsSessionState session, FinTsAccount known, SyncAccount account, SyncCounts counts, CancellationToken ct)
    {
        string? touchdown = null;
        var (pages, held, complete) = (0, 0, true);
        var (shapes, narratives) = (new List<string>(), new List<string>());
        var reports = new List<string>();
        while (true)
        {
            var page = await client.GetPortfolioAsync(bank, credentials, session, known, touchdown, ct);
            session = page.Session;
            if (page.Kind is FinTsResultKind.TanRequired or FinTsResultKind.TanPending) return new(session, new(session, page.Challenge!), false);
            pages++;
            counts.Add("pages");
            held += page.Value?.Count ?? 0;
            shapes.Add(client.LastPortfolioShape);
            narratives.Add(client.LastPortfolioNarrative);
            reports.AddRange(client.LastPortfolioRaw);
            if (string.IsNullOrWhiteSpace(touchdown = page.Touchdown)) break;
            if (pages >= MaxPages) { counts.Flag(SyncCounts.HistoryPageLimit); complete = false; break; }
        }
        // one line for every read: an empty depot and a depot that was not understood look the same without it
        log.Log(held == 0 ? LogLevel.Warning : LogLevel.Information, "FinTS depot read {Count} holding(s). Response={Shape}", held, string.Join(" || ", shapes));
        // the text of the blocks, its letters and digits masked, is for somebody who is debugging a bank: never at a level that is on by default (review of phase B)
        if (log.IsEnabled(LogLevel.Debug)) log.LogDebug("FinTS depot narrative shape: {Narrative}", string.Join(" || ", narratives));
        foreach (var report in reports) await fints.AddRawReportAsync(userId, account.AccountId, report, ct);
        counts.Add("reports", reports.Count);
        await store.FinishAccountAsync(userId, account.Id, complete, null, null, ct);
        return new(session, null, complete);
    }

    /// <summary>
    /// How the run leaves its connection (ARCHITECTURE 6.9). Success: the next read in the interval of the setting. A TAN: <c>tan_needed</c> and nothing
    /// due. A wrong PIN or a locked access: <c>failing</c>, nothing due, only a new PIN starts it again. Anything else, and a partial run, counts a
    /// failure and backs off with <see cref="BankRunner.Backoff"/>; from the third in a row the state is <c>failing</c>.
    /// </summary>
    private async Task<(string Result, FinTsFailure? Error, ConnectionUpdate Update)> ConcludeAsync(SyncTarget target, Outcome outcome, bool oneAccount, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var interval = await config.MinIntervalAsync(ct);
        if (outcome.Tan is not null) return ("failed", new("tan", FinTsFailure.TanNeeded, null), new("tan_needed", null, null, target.Failures, FinTsFailure.TanNeeded, false, null));
        // a read of one account says nothing about the others: the connection keeps its schedule, its failures and its last success (BANKS-5)
        if (outcome.Failure is null && outcome.Complete) return ("success", null, oneAccount ? new(target.State, null, null, target.Failures, target.ErrorCode, false, null, Keep: true) : new("active", now + interval, null, 0, null, true, null));
        var failures = target.Failures + 1;
        ConnectionUpdate backoff(string? code) => new(failures >= BankRunner.FailingFrom || target.State == "failing" ? "failing" : "active", now + BankRunner.Backoff(interval, failures), null, failures, code, false, null);
        if (outcome.Failure is not { } failure) return ("partial", null, backoff(outcome.AccountFailure?.Code));
        return ("failed", failure, failure.NeedsPerson ? new("failing", null, null, failures, failure.Code, false, null) : backoff(failure.Code));
    }
}
