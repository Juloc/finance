using Finance.Accounts;
using System.Text.Json;
using Base.Core;
using Finance.Banks.EnableBanking;
using Finance.Banks.FinTs;
using Finance.Imports;
using Finance.Jobs;

namespace Finance.Banks;

/// <summary>What a run came to, as the person who started it sees it: the result word, our code if it did not go well, and the counts.</summary>
public sealed record SyncSummary(string Result, string? ErrorCode, JsonElement Counts);

/// <summary>
/// The one place that reads a bank (ARCHITECTURE 6.5): one connection, one run at a time, all or one of its linked accounts. The runner calls it with
/// <c>auto</c> (or <c>connect</c> for the first read after the choice) and no headers; a person's "Jetzt aktualisieren" calls it with <c>manual</c>,
/// their headers and perhaps one account: it bypasses the cadence (<c>next_run_at</c>) and never a rest after a 429.
/// Per account the order is: balances read, transactions read page by page and each page applied at once, pending resolved (only after a complete
/// read), pending that a booking replaced paired, the balances written last. <b>An incomplete read resolves nothing</b>: a truncated history may simply
/// not have reached the row. A page that was applied stays applied whatever happens later in the same read.
/// </summary>
public sealed class BankSyncService(BankStore banks, BankSyncStore store, AccountIdStore ids, EbClient client, IbanToken tokens, BankConfig config, FinTsSyncService fints, Finance.Sources.SourceStore dumps, TimeProvider time, ILogger<BankSyncService> log, PersonDay days, Finance.Jobs.PersonStop stops)
{
    /// <summary>At most this many pages an account and read (ARCHITECTURE 6.5.1): a fuse against a bank that never ends its list.</summary>
    public const int MaxPages = 250;
    private const int NarrowedDays = 90;

    private DateOnly Today => days.Today;

    private sealed record AccountOutcome(bool Complete, EbFailure? ConnectionFailure, EbFailure? AccountFailure);

    /// <summary>One read of one connection. A person whose access ends meanwhile stops it: nothing more is asked of the bank.</summary>
    public async Task<Result<SyncSummary>> SyncAsync(Guid userId, Guid connectionId, string trigger, PsuContext? psu, Guid? onlyBankAccount, CancellationToken ct, JobProgress? progress = null)
    {
        var stop = stops.Of(userId);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, stop);
        try { return await ReadAsync(userId, connectionId, trigger, psu, onlyBankAccount, both.Token, progress); }
        catch (Exception) when (stop.IsCancellationRequested && !ct.IsCancellationRequested) { return Error.Conflict("bank.sync_failed", "The read failed."); }
    }

    private async Task<Result<SyncSummary>> ReadAsync(Guid userId, Guid connectionId, string trigger, PsuContext? psu, Guid? onlyBankAccount, CancellationToken ct, JobProgress? progress = null)
    {
        using var zone = days.As(await days.ZoneOfAsync(userId, ct));       // a read of the runner asks the bank for the days of the person
        progress?.Step("connecting");
        // the one entry for every provider: a FinTS connection is read by its own service, with the same lock, store and runs
        if (await store.ProviderOfAsync(userId, connectionId, ct) == "fints") return await fints.SyncAsync(userId, connectionId, trigger, onlyBankAccount, ct);
        var manual = trigger == "manual";
        if (await store.LoadTargetAsync(userId, connectionId, "enable_banking", ct) is not { State: "active" or "failing" or "consent_ended" }) return Error.NotFound();
        await using var lease = await store.TryLockAsync(connectionId, ct);
        if (lease is null) return Error.Conflict("bank.sync_running", "This bank is being read right now.");
        // looked at again inside the lock: another run may just have ended it
        var target = await store.LoadTargetAsync(userId, connectionId, "enable_banking", ct);
        var now = time.GetUtcNow();
        if (target is null || target.State is not ("active" or "failing" or "consent_ended")) return Error.NotFound();
        if (target.State != "consent_ended" && target.ValidUntil <= now) await store.EndExpiredConsentsAsync(now, ct);
        if (target.State == "consent_ended" || target.ValidUntil <= now) return Error.Conflict("bank.consent_ended", "The access to this bank has ended.");
        if (manual && target.RestUntil > now) return new Error(ErrorKind.TooMany, "bank.resting", "The bank asked to be left alone for a while.", RetryAfter: (int)Math.Max(1, (target.RestUntil.Value - now).TotalSeconds));
        var started = time.GetUtcNow();
        var runId = Ids.New();
        if (await banks.LoadAppAsync(userId, ct) is not { } loaded)
        {
            // a key that does not open (the server key changed, the row was moved) is a failed run, not a silent refusal: the connection backs off and the page says why it is old (BANKS-6)
            var why = await BankService.WhyNoAppAsync(banks, userId, ct);
            await store.RecordCrashAsync(userId, connectionId, trigger, started, await config.MinIntervalAsync(ct), ct, why.Code);
            return why;
        }

        var (counts, session) = (new SyncCounts(), await GetSessionAsync(userId, loaded.App, target, ct));
        EbFailure? connectionFailure = session.Failure;
        EbFailure? accountFailure = null;
        var complete = connectionFailure is null;
        if (connectionFailure is null)
        {
            var headers = psu?.For(target.RequiredHeaders);
            var wanted = target.Accounts.Where(a => onlyBankAccount is null || a.Id == onlyBankAccount).ToList();
            foreach (var account in wanted)
            {
                progress?.Step("accounts", wanted.IndexOf(account) + 1, wanted.Count);
                var outcome = await SyncAccountAsync(userId, loaded.App, account, headers, counts, target.Id, runId, ct);
                complete &= outcome.Complete;
                accountFailure ??= outcome.AccountFailure;
                if ((connectionFailure = outcome.ConnectionFailure) is not null) break;
            }
        }

        var (result, error, update) = await ConcludeAsync(target, connectionFailure, accountFailure, complete, session.ValidUntil, onlyBankAccount is not null, ct);
        await store.RecordRunAsync(userId, connectionId, trigger, started, result, error?.Code ?? accountFailure?.Code, error?.ProviderCode ?? accountFailure?.ProviderCode, error?.Class.ToString().ToLowerInvariant(), counts, update, ct, runId);
        log.LogInformation("Bank: a {Trigger} read ended {Result}", trigger, result);
        return new SyncSummary(result, error?.Code ?? accountFailure?.Code, JsonDocument.Parse(counts.ToJson()).RootElement.Clone());
    }

    /// <summary>Step 1 (ARCHITECTURE 6.5): the session as the bank sees it. A status other than <c>AUTHORIZED</c> is a consent that has ended.</summary>
    private async Task<(EbFailure? Failure, DateTimeOffset? ValidUntil)> GetSessionAsync(Guid userId, EbApp app, SyncTarget target, CancellationToken ct)
    {
        // a session that does not open (the key changed, the row was moved) is nothing the bank can be asked about
        if (await banks.SessionIdAsync(userId, target.Id, ct) is not { } sessionId) return (new EbFailure(EbClass.Unknown, "bank.sync_failed", null, 0, null), null);
        var reply = await client.GetSessionAsync(userId, app, sessionId, ct);
        if (!reply.Ok) return (reply.Failure, null);
        var (status, validUntil) = EbData.ParseSessionState(reply.Body);
        return status == "AUTHORIZED" ? (null, validUntil) : (new EbFailure(EbClass.Consent, "bank.consent_ended", status is { Length: > 0 } s ? new string(s.Where(char.IsAsciiLetterUpper).Take(80).ToArray()) : null, 200, null), null);
    }

    /// <summary>One account: see the type's summary. A failure that ends the whole run (a rate limit, a consent, the application, the person's presence) is returned as such.</summary>
    private async Task<AccountOutcome> SyncAccountAsync(Guid userId, EbApp app, SyncAccount account, IReadOnlyDictionary<string, string>? psu, SyncCounts counts, Guid connectionId, Guid runId, CancellationToken ct)
    {
        // one line per account read, counts and codes only: no id, name, IBAN, amount or text (the counts are shared by the run, so what this account added is the difference)
        var (before, refusedBefore, flagsBefore) = (Snapshot(counts), counts.Refused.ToDictionary(p => p.Key, p => p.Value), counts.Flags.ToHashSet());
        var outcome = await SyncAccountCoreAsync(userId, app, account, psu, counts, connectionId, runId, ct);
        var d = Snapshot(counts).ToDictionary(p => p.Key, p => p.Value - before[p.Key]);
        var refused = counts.Refused.Select(p => KeyValuePair.Create(p.Key, p.Value - refusedBefore.GetValueOrDefault(p.Key))).Where(p => p.Value > 0).ToList();
        var why = string.Join(", ", new[] { outcome.ConnectionFailure?.Code, outcome.AccountFailure?.Code }.Concat(counts.Flags.Where(f => !flagsBefore.Contains(f))).Where(x => x is not null).Distinct());
        var rows = d["new"] + d["taken"] + d["updated"] + d["upgraded"] + d["skipped"] + d["same"] + d["duplicate"];
        var message = "Bank: an account read got {Rows} rows: {New} new, {Known} known, {Changed} changed, {Duplicates} repeated by the bank, refused ({Refused}), {Pages} pages, {State}";
        var refusedText = refused.Count == 0 ? "none" : string.Join(", ", refused.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"));
        if (outcome.Complete) log.LogInformation(message, rows, d["new"], d["same"] + d["skipped"] + d["taken"], d["updated"] + d["upgraded"], d["duplicate"], refusedText, d["pages"], "complete");
        else log.LogWarning(message + ": {Why}", rows, d["new"], d["same"] + d["skipped"] + d["taken"], d["updated"] + d["upgraded"], d["duplicate"], refusedText, d["pages"], "incomplete", why.Length == 0 ? "no reason given" : why);
        return outcome;
    }

    private static Dictionary<string, int> Snapshot(SyncCounts c) => new[] { "new", "taken", "updated", "upgraded", "skipped", "same", "duplicate", "pages" }.ToDictionary(n => n, n => c[n]);

    private async Task<AccountOutcome> SyncAccountCoreAsync(Guid userId, EbApp app, SyncAccount account, IReadOnlyDictionary<string, string>? psu, SyncCounts counts, Guid connectionId, Guid runId, CancellationToken ct)
    {
        var today = Today;
        await ReadIdsAsync(userId, app, account, psu, ct);
        var overlap = await config.OverlapDaysAsync(ct);
        // the first read asks for the whole history; a later one for the window behind the newest booked day (a date in the future is pulled back)
        DateOnly? from = account.LatestBookingDay is { } latest ? (latest.AddDays(-overlap) > today ? today.AddDays(-overlap) : latest.AddDays(-overlap)) : null;
        // a row that is still pending is asked about for as long as it is
        from = await store.WindowAsync(userId, account.AccountId, from, today, ct);

        ParsedBalances? balances = null;
        var balanceReply = await client.GetBalancesAsync(userId, app, account.Uid, psu, ct);
        // every answer of the bank is kept as it arrived (sealed, once per content), so a better reader can read it again without asking the bank
        if (balanceReply.Ok) await dumps.KeepAsync(userId, Finance.Sources.SourceKinds.EbBalances, "enable_banking", "", balanceReply.Body.GetRawText(), account.AccountId, connectionId, account.Id, ct);
        if (balanceReply.Ok) balances = EbRows.ParseBalances(balanceReply.Body, account.AccountCurrency, today);
        else if (EndsTheRun(balanceReply.Failure!)) return new(false, balanceReply.Failure, null);
        if (balances is null || balances.Unreadable > 0) counts.Flag(SyncCounts.BalanceUnreadable);

        var (read, seen, pages, narrowed, complete, newest) = (new BankIngest.ReadState(), new HashSet<string>(StringComparer.Ordinal), 0, false, true, (DateOnly?)null);
        var reached = false;     // the end of the list, whatever single rows were like
        EbFailure? failure = null;
        string? key = null;
        // on an account a file brought bookings to, the pages are applied together at the end (which booking a row takes over is decided over all of them)
        var held = await store.HasFileRowsAsync(userId, account.AccountId, ct) ? new List<BankPage>() : null;
        void Took(PageApplied applied)
        {
            // a key twice in one read (also across pages) is a bank that repeats itself: what it leaves out cannot be told from what is gone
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
            if (pages >= MaxPages) { counts.Flag(SyncCounts.HistoryPageLimit); complete = false; break; }
            var reply = await client.GetTransactionsAsync(userId, app, account.Uid, from, today, key, psu, ct);
            if (!reply.Ok)
            {
                var f = reply.Failure!;
                // a bank that does not give a window that old: narrowed once, to what it gives, never in a loop
                if (f.Class == EbClass.Period && pages == 0 && !narrowed && from < today.AddDays(-NarrowedDays)) { (narrowed, from) = (true, today.AddDays(-NarrowedDays)); continue; }
                if (EndsTheRun(f)) { await ApplyHeldAsync(); return new(false, f, null); }
                (failure, complete) = (f, false);
                counts.Flag(SyncCounts.AccountSyncFailed);
                break;
            }
            pages++;
            counts.Add("pages");
            var dump = await dumps.KeepAsync(userId, Finance.Sources.SourceKinds.EbTransactions, "enable_banking", "", reply.Body.GetRawText(), account.AccountId, connectionId, account.Id, ct);
            if (EbRows.ParsePage(reply.Body, account.Id.ToString(), account.AccountCurrency, tokens) is not { } page)
            {
                (failure, complete) = (new EbFailure(EbClass.Unknown, "bank.provider_unreadable", null, 200, null), false);
                counts.Flag(SyncCounts.AccountSyncFailed);
                break;
            }
            // a cancelled or rejected payment is no booking and no fault; a row that cannot be read leaves the read incomplete: its key is not among those seen
            foreach (var (reason, n) in page.Refused) counts.Refuse(reason, n);
            if (page.Refused.Keys.Any(r => r != EbRows.StatusRefused)) { complete = false; counts.Flag(SyncCounts.RowsUnreadable); }
            var keyed = new BankPage(BankIngest.Keys(account.AccountId, page.Rows, read), new Finance.Sources.OriginStamp("bank", null, runId, dump));
            if (held is not null) held.Add(keyed);
            else Took(await store.ApplyPageAsync(userId, account.AccountId, keyed.Rows, read, counts, ct, keyed.Origin));
            if ((key = page.ContinuationKey) is null) { reached = true; break; }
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
        // the figures come after the rows of the same read, so a figure is never ahead of its bookings; a read that failed writes none
        if (failure is null && balances is not null) counts.Add("balances", await store.AddBalancesAsync(userId, account.AccountId, "enable_banking", balances.Balances, today, ct));
        await store.FinishAccountAsync(userId, account.Id, complete, newest, failure?.Code, ct);
        return new(complete, null, failure);
    }

    /// <summary>
    /// The identifications of the account the bank gives (an IBAN, an e-mail, a provider's id), asked once per bank account (also for those linked before this existed): the details of
    /// the account. Best effort: a refusal or an unreadable answer is no fault of the read, and is asked again at the next one.
    /// </summary>
    private async Task ReadIdsAsync(Guid userId, EbApp app, SyncAccount account, IReadOnlyDictionary<string, string>? psu, CancellationToken ct)
    {
        try
        {
            if (!await ids.NeverReadAsync(userId, account.Id, ct)) return;
            var reply = await client.GetAccountDetailsAsync(userId, app, account.Uid, psu, ct);
            if (!reply.Ok) return;
            await ids.AddAsync(userId, account.AccountId, account.Id, AccountIds.FromEnableBanking(reply.Body, tokens), AccountIds.NumberOf(reply.Body), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("Bank: the account ids could not be read ({Type})", e.GetType().Name); }
    }

    /// <summary>Failures that end the run (ARCHITECTURE 6.8): they are about the connection, so reading the next account would only meet them again.</summary>
    private static bool EndsTheRun(EbFailure f) => f.Class is EbClass.RateLimit or EbClass.Consent or EbClass.Application or EbClass.Psu;

    /// <summary>
    /// How the run leaves its connection (ARCHITECTURE 6.3, 6.8). Success: the next read in the interval of the setting, no failures. A rate limit rests
    /// the connection and is no fault: <c>failures</c> stays. A consent that ended needs the person. The application's refusal needs a person to look.
    /// Every other failure, and a partial run, counts and backs off (6 h, 12 h, 24 h ...); from the third in a row the state is <c>failing</c>.
    /// </summary>
    private async Task<(string Result, EbFailure? Error, ConnectionUpdate Update)> ConcludeAsync(SyncTarget target, EbFailure? failure, EbFailure? accountFailure, bool complete, DateTimeOffset? validUntil, bool oneAccount, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var interval = await config.MinIntervalAsync(ct);
        // a read of one account says nothing about the others: the connection keeps its schedule, its failures and its last success (BANKS-5)
        if (failure is null && complete) return ("success", null, oneAccount ? new(target.State, null, null, target.Failures, target.ErrorCode, false, validUntil, Keep: true) : new("active", now + interval, null, 0, null, true, validUntil));
        var failures = target.Failures + 1;
        ConnectionUpdate backoff(EbFailure? f) => new(failures >= BankRunner.FailingFrom || target.State == "failing" ? "failing" : "active", now + BankRunner.Backoff(interval, failures), null, failures, f?.Code, false, validUntil);
        if (failure is null) return ("partial", null, backoff(accountFailure));
        return ("failed", failure, failure.Class switch
        {
            EbClass.RateLimit => RestUpdate(failure, target, now, await config.RateLimitRestAsync(ct), validUntil),
            EbClass.Consent => new("consent_ended", null, null, target.Failures, failure.Code, false, validUntil),
            EbClass.Application => new("failing", null, null, failures, failure.Code, false, validUntil),
            _ => backoff(failure),
        });
    }

    /// <summary>A bank that said 429 is left alone for the longer of what it asked and the setting; this is no fault, so <c>failures</c> stays.</summary>
    private static ConnectionUpdate RestUpdate(EbFailure failure, SyncTarget target, DateTimeOffset now, TimeSpan rest, DateTimeOffset? validUntil)
    {
        var until = failure.RetryAt is { } at && at > now + rest ? at : now + rest;
        return new(target.State, until, until, target.Failures, failure.Code, false, validUntil);
    }
}
