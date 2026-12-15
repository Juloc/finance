using Base.Accounts;
using Base.Core;
using Base.Web;
using Finance.Export;

namespace Finance.Banks.FinTs;

public sealed record FinTsConnectRequest(string? Login, string? Pin, string? TanMedium);
public sealed record TanRequest(string? Tan);
public sealed record PinRequest(string? Pin);

/// <summary>What the person is asked to do at the bank: the bank's text, the medium it announced, whether the answer is an approval in the bank's app (to be polled), and how long to wait before the first poll.</summary>
public sealed record ChallengeView(string Text, string? Medium, bool Decoupled, int? PollSeconds);

/// <summary>The answer of every FinTS flow: the connection, its state, and the challenge when a TAN is parked. The connection is missing while it is only being made.</summary>
public sealed record FinTsAnswer(Guid Id, string State, ChallengeView? Challenge, BankConnection? Connection);

/// <summary>
/// The flows of a FinTS connection that a person is present for (ARCHITECTURE 6.9): connecting with a login and a PIN, answering a TAN, and a new PIN.
/// The login and the PIN go from the request into the sealed secret and into the client of the bank and nowhere else: not into an answer, a log, the
/// audit or a message. Every call that talks to the bank takes the connection's lock, so two dialogs with the same login never run at once (the bank
/// breaks the second), and so a read in the background is never overwritten by a flow that began before it.
/// </summary>
public sealed class FinTsService(FinTsStore fints, BankStore banks, BankSyncStore syncStore, Func<FinTsClient> clients, BankConfig config, IbanToken tokens,
    RateLimit limit, ExportLimiter attempts, RunnerWake wake, FinTsOnce once, TimeProvider time, ILogger<FinTsService> log)
{
    private static readonly TimeSpan PinWindow = TimeSpan.FromMinutes(15);

    /// <summary>The connect limit counts per bank (its bank code), not per person: two refused tries at one bank do not block connecting another.</summary>
    public static string ConnectKey(string blz) => "fints_connect:" + blz;

    /// <summary>The tries left for the form of <paramref name="kind"/> (<c>connect</c>, <c>pin</c>, <c>tan</c>), read without using one. <paramref name="id"/> is the connection of a PIN or a TAN.</summary>
    public AttemptNote Peek(string kind, Guid userId, Guid id)
    {
        var what = kind switch { "pin" => "fints_pin:" + id, "tan" => "fints_tan:" + id, _ => ConnectKey(FinTsBanks.Default.Blz) };
        var (left, wait) = attempts.Peek(userId, 2, PinWindow, what);
        return new(left, wait > 0 ? time.GetUtcNow().AddSeconds(wait) : null);
    }
    private static readonly Error Off = Error.Conflict(FinTsFailure.Off, "FinTS is not set up on this installation: the product id is missing.");
    private static readonly Error Running = Error.Conflict("bank.sync_running", "This bank is being read right now.");
    private static readonly Error NoTan = Error.Conflict(FinTsFailure.NoTanPending, "No TAN is waiting for an answer.");

    // ---- connecting

    /// <summary>
    /// <c>HKIDN + HKVVB + HKSYN</c> with the login gets the bank's data and the accounts and fetches no bookings; a dialog with a TAN step follows, as
    /// the person is here to approve it, so the first read of the runner does not need one. A bank that wants the TAN leaves the connection
    /// <c>connecting</c> with the challenge parked; otherwise it is <c>active</c> with nothing due before the person has chosen (6.1).
    /// </summary>
    public async Task<Result<FinTsAnswer>> ConnectAsync(Guid userId, FinTsConnectRequest r, CancellationToken ct)
    {
        var (login, pin, medium, invalid) = CheckConnect(r);
        if (invalid is not null) return invalid;
        if (await config.FintsProductIdAsync(ct) is not { Length: > 0 } productId) return Off;
        if (await fints.ExistsAsync(userId, ct)) return Error.Conflict(FinTsFailure.Exists, "A FinTS bank is connected already.");
        return await once.RunAsync("connect", userId, FinTsBanks.Default.Blz, login + "\n" + pin, () => ConnectOnceAsync(userId, login, pin, medium, productId, ct));
    }

    private async Task<Result<FinTsAnswer>> ConnectOnceAsync(Guid userId, string login, string pin, string medium, string productId, CancellationToken ct)
    {
        // a bank locks the access after three wrong PINs: two tries in fifteen minutes leave the third for the person's own correction, and a minute's window would allow three
        if (attempts.Try(userId, 2, PinWindow, ConnectKey(FinTsBanks.Default.Blz)) is > 0 and var wait) return Error.TooMany(wait);

        var (bank, client, credentials) = (FinTsBanks.Default, clients(), new FinTsCredentials(login, pin, productId));
        FinTsOpenResult opened;
        try
        {
            var parameters = await client.SynchronizeAsync(bank, credentials, ct);
            if (medium.Length > 0) parameters = parameters with { TanMedium = medium };
            opened = await client.OpenAsync(bank, credentials, parameters, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested) { return FinTsFailure.Of(e, log, "connect", login, pin).ToError(); }

        var listed = opened.Session.Parameters.Accounts;
        var accounts = listed.Where(FinTsRows.CanBeKeyed).Select(ToStored).ToArray();
        if (accounts.Length < listed.Count) log.LogWarning("FinTS: {Count} account(s) the bank listed have no IBAN and no number and cannot be told apart: left out", listed.Count - accounts.Length);
        var secret = new FinTsSecret(login, pin, opened.Session.Parameters, opened.IsOpen ? null : new FinTsParked(opened.Session, opened.Challenge!));
        var added = await fints.AddConnectionAsync(userId, secret, opened.IsOpen, accounts, ct);
        if (!added.Ok) { await client.EndAsync(bank, credentials, opened.Session, ct); return added.Error!; }
        if (opened.IsOpen) await client.EndAsync(bank, credentials, opened.Session, ct);
        log.LogInformation("Bank: a FinTS connection was made with {Accounts} account(s)", accounts.Length);
        return await AnswerAsync(userId, added.Value, ct);
    }

    /// <summary>The login, the PIN and the TAN medium of a form before anything is asked of the bank (and before the person is asked for a proof): every wrong field at once.</summary>
    public static (string Login, string Pin, string Medium, Error? Error) CheckConnect(FinTsConnectRequest r)
    {
        var v = new Validator();
        var login = v.Text("login", r.Login, 100);
        var pin = Pin(v, "pin", r.Pin);
        var medium = v.OptionalText("tanMedium", r.TanMedium, 100);
        return (login, pin, medium, v.Error);
    }

    /// <summary>The new PIN of a form.</summary>
    public static Error? CheckPin(PinRequest r)
    {
        var v = new Validator();
        Pin(v, "pin", r.Pin);
        return v.Error;
    }

    /// <summary>The IBAN, or a depot's number, becomes its token and its last four characters here, in memory, and is not stored in the clear anywhere (1.3).</summary>
    private NewBankAccount ToStored(FinTsAccount a)
    {
        var reference = !string.IsNullOrWhiteSpace(a.Iban) ? IbanToken.Normalise(a.Iban) : null;
        var shown = reference ?? IbanToken.Normalise(a.AccountNumber ?? "");
        var name = a.ProductName?.Trim() is { Length: > 0 } product ? product : a.IsDepot ? "Depot" : "Konto";
        var currency = a.Currency?.ToUpperInvariant() is { Length: 3 } c && c.All(char.IsAsciiLetterUpper) ? c : null;
        return new("", FinTsRows.Identity(tokens, a), name.Length <= 100 ? name : name[..100], currency, a.CashAccountType,
            reference is null ? null : Convert.FromHexString(tokens.Of(reference)), shown.Length >= 4 ? shown[^4..] : null);
    }

    // ---- the TAN

    /// <summary>The challenge a connection waits on, so a TAN can be answered later and from another device than the one that started it. Not found when none is parked.</summary>
    public async Task<Result<ChallengeView>> ChallengeAsync(Guid userId, Guid id, CancellationToken ct) =>
        await fints.FindAsync(userId, id, ct) is { State: "connecting" or "tan_needed", Secret.Parked: { } parked } found ? View(found.Secret!.Parameters, parked.Challenge) : Error.NotFound();

    /// <summary>The person's TAN, handed to the bank's open dialog. Accepted: the dialog ends and the connection is read next (<c>tan_needed</c>), or waits for the person's choice (<c>connecting</c>).</summary>
    public async Task<Result<FinTsAnswer>> SubmitTanAsync(Guid userId, Guid id, TanRequest r, CancellationToken ct)
    {
        var v = new Validator();
        var tan = v.Text("tan", r.Tan, 40);
        if (v.Error is { } invalid) return invalid;
        return await ContinueAsync(userId, id, tan, poll: false, ct);
    }

    /// <summary>One round trip asking the bank whether the person approved in its app; the person's page asks again after the wait the bank announced.</summary>
    public Task<Result<FinTsAnswer>> PollAsync(Guid userId, Guid id, CancellationToken ct) => ContinueAsync(userId, id, null, poll: true, ct);

    private async Task<Result<FinTsAnswer>> ContinueAsync(Guid userId, Guid id, string? tan, bool poll, CancellationToken ct)
    {
        // like connecting: the bank counts wrong answers too (a few wrong TANs lock the access), so a TAN has the same two tries in fifteen minutes; a poll sends no answer, only asks whether the person approved in the bank's app, and keeps its minute
        var wait = 0;
        if (poll ? !limit.Allow("bank.fints_poll", userId.ToString(), 5, out wait) : (wait = attempts.Try(userId, 2, PinWindow, "fints_tan:" + id)) > 0) return Error.TooMany(wait);
        if (await fints.FindAsync(userId, id, ct) is not { } first) return Error.NotFound();
        if (first.Secret?.Parked is null || first.State is not ("connecting" or "tan_needed")) return NoTan;
        await using var lease = await syncStore.TryLockAsync(id, ct);
        if (lease is null) return Running;
        // looked at again inside the lock
        if (await fints.FindAsync(userId, id, ct) is not { Secret: { Parked: { } parked } secret } stored || stored.State is not ("connecting" or "tan_needed")) return NoTan;
        if (poll && !parked.Challenge.IsDecoupled) return NoTan;
        if (await config.FintsProductIdAsync(ct) is not { Length: > 0 } productId) return Off;

        var (bank, client, credentials) = (FinTsBanks.Default, clients(), new FinTsCredentials(secret.Login, secret.Pin, productId));
        FinTsOpenResult result;
        try
        {
            result = poll ? await client.PollDialogTanAsync(bank, credentials, parked.Session, parked.Challenge, ct)
                : await client.SubmitDialogTanAsync(bank, credentials, parked.Session, parked.Challenge, tan!, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            var failure = FinTsFailure.Of(e, log, poll ? "poll" : "submit-tan", secret.Login, secret.Pin);
            // a wrong PIN or a locked access leaves nothing to try; an approval that the bank refused ends the dialog and drops the challenge
            // (a connection that was only being made goes with it, one that exists stays in tan_needed and the next refresh makes a new challenge).
            // A hiccup on the way (network, a timeout, a 5xx: kind transport or other) is not an answer of the bank: the challenge stays parked and the next poll asks again (BANKS-2)
            if (failure.NeedsPerson || (poll && failure.Kind is "bank_error"))
            {
                if (stored.State == "connecting") await fints.DeleteConnectingAsync(userId, id, ct);
                else if (failure.NeedsPerson) await fints.SetFailingAsync(userId, id, failure.Code, ct);
                else await fints.SaveSecretAsync(userId, id, secret with { Parked = null }, ct);
            }
            // a wrong TAN leaves the dialog and its challenge as they were: the person may try again
            return failure.Kind is "bank_error" ? Error.Conflict(FinTsFailure.TanRefused, "The bank did not accept the TAN.") : failure.ToError();
        }

        if (!result.IsOpen)
        {
            // still waiting (a decoupled approval not given yet), or the bank asks again: the challenge is the bank's latest
            await fints.SaveSecretAsync(userId, id, secret with { Parameters = result.Session.Parameters, Parked = new(result.Session, result.Challenge!) }, ct);
            return await AnswerAsync(userId, id, ct);
        }
        await client.EndAsync(bank, credentials, result.Session, ct);
        // a connection that was only being made waits for the person's choice; one that a read had stopped is read at once (the runner, woken)
        await fints.ActivateAsync(userId, id, secret with { Parameters = result.Session.Parameters, Parked = null }, stored.State == "connecting" ? null : time.GetUtcNow(), ct);
        if (stored.State != "connecting") wake.Wake();
        return await AnswerAsync(userId, id, ct);
    }

    /// <summary>Gives the challenge up. A connection that was only being made goes; one that exists stays in <c>tan_needed</c> without a challenge.</summary>
    public async Task<Result<FinTsAnswer>> CancelAsync(Guid userId, Guid id, CancellationToken ct)
    {
        if (await fints.FindAsync(userId, id, ct) is not { State: "connecting" or "tan_needed", Secret.Parked: not null } stored) return Error.NotFound();
        await using var lease = await syncStore.TryLockAsync(id, ct);
        if (lease is null) return Running;
        if (await fints.FindAsync(userId, id, ct) is not { State: "connecting" or "tan_needed", Secret: { Parked: { } parked } secret } current) return Error.NotFound();
        // the bank's dialog is closed, best effort: it ends by itself after a while otherwise
        await clients().EndAsync(FinTsBanks.Default, new(secret.Login, secret.Pin, await config.FintsProductIdAsync(ct)), parked.Session, ct);
        if (current.State == "connecting") { await fints.DeleteConnectingAsync(userId, id, ct); return new FinTsAnswer(id, "removed", null, null); }
        await fints.SaveSecretAsync(userId, id, secret with { Parked = null }, ct);
        return await AnswerAsync(userId, id, ct);
    }

    // ---- the PIN

    /// <summary>
    /// A new PIN (after a wrong one, or one the person changed at the bank). It asks the bank nothing: the connection is due at once, and a wrong PIN shows there.
    /// </summary>
    public async Task<Result<FinTsAnswer>> ChangePinAsync(Guid userId, Guid id, PinRequest r, CancellationToken ct)
    {
        if (CheckPin(r) is { } invalid) return invalid;
        var pin = r.Pin!;
        if (await fints.FindAsync(userId, id, ct) is not { State: "active" or "failing" or "tan_needed" }) return Error.NotFound();
        return await once.RunAsync("pin", userId, id.ToString(), pin, () => ChangePinOnceAsync(userId, id, pin, ct));
    }

    private async Task<Result<FinTsAnswer>> ChangePinOnceAsync(Guid userId, Guid id, string pin, CancellationToken ct)
    {
        // every new PIN is tried at the bank by the next read, and three wrong ones lock the access: the same two tries in fifteen minutes as when connecting (BANKS-4)
        if (attempts.Try(userId, 2, PinWindow, "fints_pin:" + id) is > 0 and var wait) return Error.TooMany(wait);
        await using var lease = await syncStore.TryLockAsync(id, ct);
        if (lease is null) return Running;
        if (await fints.FindAsync(userId, id, ct) is not { State: "active" or "failing" or "tan_needed", Secret: { } secret }) return Error.Conflict(FinTsFailure.SecretMissing, "The login of this connection cannot be read. Remove the bank and connect it again.");
        // a parked TAN belongs to a dialog the old PIN opened
        await fints.ActivateAsync(userId, id, secret with { Pin = pin, Parked = null }, time.GetUtcNow(), ct);
        await fints.AuditPinChangedAsync(userId, id, ct);
        wake.Wake();
        return await AnswerAsync(userId, id, ct);
    }

    // ---- a fresh login

    /// <summary>
    /// A fresh login of an existing connection, like the first connect, so the person confirms in the bank's app when the bank asks. A connection with a two-step security function opens its dialog
    /// straight from the stored parameters (system id, TAN medium, BPD stay; the UPD version is set to 0 so the bank sends the accounts again): the dialog start carries HKTAN process 4, which
    /// is what makes ING ask for the app approval. The one-step synchronisation (function 999, no HKTAN) is kept only for a connection stored with 999 or without parameters; ING answers
    /// it with 9942. The connection keeps its id and its bank accounts with their links. A bank that asks parks the challenge (<c>tan_needed</c>) and the TAN page or the poll
    /// finishes it; a dialog that opens at once makes the connection active and wakes one read.
    /// </summary>
    public async Task<Result<FinTsAnswer>> ReloginAsync(Guid userId, Guid id, PinRequest r, CancellationToken ct)
    {
        if (CheckPin(r) is { } invalid) return invalid;
        var pin = r.Pin!;
        if (await fints.FindAsync(userId, id, ct) is not { State: "active" or "failing" or "tan_needed" }) return Error.NotFound();
        if (await config.FintsProductIdAsync(ct) is not { Length: > 0 } productId) return Off;
        return await once.RunAsync("relogin", userId, id.ToString(), pin, () => ReloginOnceAsync(userId, id, pin, productId, ct));
    }

    private async Task<Result<FinTsAnswer>> ReloginOnceAsync(Guid userId, Guid id, string pin, string productId, CancellationToken ct)
    {
        if (attempts.Try(userId, 2, PinWindow, "fints_pin:" + id) is > 0 and var wait) return Error.TooMany(wait);
        await using var lease = await syncStore.TryLockAsync(id, ct);
        if (lease is null) return Running;
        if (await fints.FindAsync(userId, id, ct) is not { State: "active" or "failing" or "tan_needed", Secret: { } secret }) return Error.Conflict(FinTsFailure.SecretMissing, "The login of this connection cannot be read. Remove the bank and connect it again.");

        var (bank, client, credentials) = (FinTsBanks.Default, clients(), new FinTsCredentials(secret.Login, pin, productId));
        // a challenge parked by an earlier dialog is given up
        if (secret.Parked is { } old) await client.EndAsync(bank, new(secret.Login, secret.Pin, productId), old.Session, ct);
        FinTsOpenResult opened;
        try
        {
            var stored = secret.Parameters;
            var parameters = stored is { SecurityFunction: not FinTsMessages.OneStepSecurityFunction and not "" }
                ? stored with { UpdVersion = 0 }
                : (await client.SynchronizeAsync(bank, credentials, ct)) with { TanMedium = stored.TanMedium };
            opened = await client.OpenAsync(bank, credentials, parameters, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            var failure = FinTsFailure.Of(e, log, "relogin", secret.Login, pin);
            if (failure.NeedsPerson) await fints.SetFailingAsync(userId, id, failure.Code, ct);
            return failure.ToError();
        }

        var renewed = secret with { Pin = pin, Parameters = opened.Session.Parameters, Parked = opened.IsOpen ? null : new FinTsParked(opened.Session, opened.Challenge!) };
        if (!opened.IsOpen) await fints.ParkAsync(userId, id, renewed, ct);
        else
        {
            await client.EndAsync(bank, credentials, opened.Session, ct);
            await fints.ActivateAsync(userId, id, renewed, time.GetUtcNow(), ct);
            wake.Wake();
        }
        await fints.AuditPinChangedAsync(userId, id, ct);
        return await AnswerAsync(userId, id, ct);
    }

    // ---- answers

    private async Task<FinTsAnswer> AnswerAsync(Guid userId, Guid id, CancellationToken ct)
    {
        var stored = (await fints.FindAsync(userId, id, ct))!;
        var challenge = stored.Secret?.Parked is { } parked ? View(stored.Secret.Parameters, parked.Challenge) : null;
        return new(id, stored.State, challenge, stored.State == "connecting" ? null : await banks.FindAsync(userId, id, ct));
    }

    private static ChallengeView View(FinTsBankParameters p, FinTsTanChallenge c)
    {
        var method = p.TanMethods.FirstOrDefault(m => m.SecurityFunction == p.SecurityFunction);
        var text = c.Challenge.Length <= 2000 ? c.Challenge : c.Challenge[..2000];
        return new(text, p.TanMedium, c.IsDecoupled, method is { WaitBeforeFirstPollSeconds: > 0 } ? method.WaitBeforeFirstPollSeconds : null);
    }

    /// <summary>A PIN as typed: not trimmed (a bank's PIN may hold anything), not empty, not too long, no control characters.</summary>
    private static string Pin(Validator v, string field, string? pin)
    {
        if (string.IsNullOrEmpty(pin)) v.Fail(field, Validator.Required);
        else if (pin.Length > 100) v.Fail(field, Validator.TooLong);
        else if (pin.Any(char.IsControl)) v.Fail(field, Validator.NotValid);
        return pin ?? "";
    }
}

/// <summary>What a form of the FinTS bank may still try: the tries left in the window, the moment one is possible again when none is, and whether the bank refused the last PIN.</summary>
public sealed record AttemptNote(int Left, DateTimeOffset? Again, bool PinRefused = false);
