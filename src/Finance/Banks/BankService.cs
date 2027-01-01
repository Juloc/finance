using Base.Accounts;
using Base.Core;
using Base.Web;
using Finance.Banks.EnableBanking;

namespace Finance.Banks;

public sealed record ProfileRequest(string? AppId, string? PrivateKey, string? Environment);
public sealed record ConnectRequest(string? Institution, string? Country, string? PsuType, Guid? Renews = null, string? AuthMethod = null, IReadOnlyDictionary<string, string>? Credentials = null)
{
    /// <summary>Never prints what was typed into the sign-in fields.</summary>
    public override string ToString() => nameof(ConnectRequest);
}
public sealed record FinishRequest(string? State, string? Code, string? Error, string? Description = null);
public sealed record ChoiceItem(Guid? BankAccountId, string? Choice, Guid? AccountId, string? Currency = null);
/// <param name="KeepIban">The whole IBAN and the BIC of the accounts taken over are kept, to be copied (<see cref="Finance.Accounts.AccountNumbers"/>).</param>
public sealed record ChoiceRequest(IReadOnlyList<ChoiceItem>? Accounts, bool KeepIban = false);

/// <summary>The profile as a page sees it: the address to register at the provider (always), and the application when there is one. Never the key.</summary>
public sealed record ProfileView(string RedirectUrl, string? AppId, string? Environment, bool? Active, DateTimeOffset? VerifiedAt);

public sealed record InstitutionView(string Name, string Country, IReadOnlyList<string> PsuTypes, IReadOnlyList<EbAuthMethod>? AuthMethods = null);

/// <summary>The banks the provider lists, or why the list is empty.</summary>
public sealed record InstitutionList(IReadOnlyList<InstitutionView> Items, string? EmptyReason);

/// <summary>
/// The flows of bank connections (ARCHITECTURE 6.1): the person's own application, the choice of a bank, the way there and back, and the choice of
/// accounts. It joins the store, the settings and the client, and holds the rules of the order: what is checked before the bank is asked anything,
/// what is undone when the bank fails, and that nothing of a secret is ever in an answer, a log or the audit.
/// </summary>
public sealed class BankService(BankStore store, BankSyncStore sync, EbClient client, BankConfig config, IbanToken tokens, RateLimit limit, RunnerWake wake,
    TimeProvider time, ILogger<BankService> log)
{
    private static readonly string[] Environments = ["sandbox", "production"];
    private static readonly TimeSpan LongestConsent = TimeSpan.FromDays(365), UnstatedConsent = TimeSpan.FromDays(90), RemovalGivenUpAfter = TimeSpan.FromDays(7);

    // every way a state can be wrong is the same answer, so it does not tell a guesser which
    private static readonly Error StateInvalid = Error.Invalid("bank.state_invalid", "This connection attempt is not valid any more. Connect again.");
    private static readonly Error NoProfile = Error.Conflict("bank.no_profile", "Enter the application of your Enable Banking account first.");

    /// <summary>The application is there, but its sealed key does not open: only the database came back from a backup, without the server's own key beside it.</summary>
    internal static readonly Error KeyUnreadable = Error.Conflict("bank.key_unreadable", "The key of your Enable Banking application cannot be opened. Enter the key file again.");

    /// <summary>Why there is no application to call the provider with: none was entered, or its key does not open.</summary>
    internal static async Task<Error> WhyNoAppAsync(BankStore store, Guid userId, CancellationToken ct) => await store.FindProfileAsync(userId, ct) is null ? NoProfile : KeyUnreadable;
    private static readonly Error RedirectMissing = Error.Conflict("bank.redirect_missing", "The address the bank sends you back to is not set yet. An administrator sets it in the installation settings.");
    private static readonly Error Unreadable = new(ErrorKind.Failed, "bank.provider_unreadable", "The provider's answer could not be read.");

    // ---- the person's application

    public async Task<ProfileView> GetProfileAsync(Guid userId, CancellationToken ct)
    {
        var redirect = await config.RedirectUrlAsync(ct);
        return await store.FindProfileAsync(userId, ct) is { } p ? new(redirect, p.AppId, p.Environment, p.Active, p.VerifiedAt) : new(redirect, null, null, null, null);
    }

    /// <summary>
    /// Sets or changes the application. The key must be a private key, the person must confirm (AUTH-15, declared by the service), and the provider must know the
    /// application under this id and environment, with the address of this installation registered: only then it is stored, sealed.
    /// </summary>
    public async Task<Result<ProfileView>> SetProfileAsync(Guid userId, ProfileRequest r, CancellationToken ct)
    {
        var (appId, pem, environment, invalid) = CheckProfile(r);
        if (invalid is not null) return invalid;

        var app = new EbApp(appId, pem);
        var found = await CheckApplicationAsync(userId, app, environment, ct);
        if (!found.Ok) return found.Error!;
        await store.SaveProfileAsync(userId, appId, pem, environment, found.Value.Active, ct);
        return await GetProfileAsync(userId, ct);
    }

    /// <summary>What the application of a form must be before anything of it is read: an id without spaces, a private key in PEM, one of the two environments. Every wrong field at once (FORM-02).</summary>
    public static (string AppId, string Pem, string Environment, Error? Error) CheckProfile(ProfileRequest r)
    {
        var v = new Validator();
        var appId = v.Text("appId", r.AppId, 100);
        if (appId.Any(char.IsWhiteSpace)) v.Fail("appId", Validator.NotValid);
        var pem = v.Text("privateKey", r.PrivateKey, EbJwt.MaxPemLength, multiline: true);
        var environment = v.OneOf("environment", r.Environment, Environments);
        if (pem.Length > 0) { using var key = EbJwt.ParsePrivateKey(pem); if (key is null) v.Fail("privateKey", Validator.NotValid); }
        return (appId, pem, environment, v.Error);
    }

    /// <summary>Asks the provider again about the stored application (a production application becomes active only after the person has linked their own accounts there).</summary>
    public async Task<Result<ProfileView>> VerifyProfileAsync(Guid userId, CancellationToken ct)
    {
        if (await store.LoadAppAsync(userId, ct) is not { } loaded) return await store.FindProfileAsync(userId, ct) is null ? Error.NotFound() : KeyUnreadable;
        var found = await CheckApplicationAsync(userId, loaded.App, loaded.Profile.Environment, ct);
        if (!found.Ok) return found.Error!;
        await store.SetProfileCheckedAsync(userId, found.Value.Active, ct);
        return await GetProfileAsync(userId, ct);
    }

    public Task<Result> DeleteProfileAsync(Guid userId, CancellationToken ct) => store.DeleteProfileAsync(userId, ct);

    /// <summary>
    /// What the provider says about the application: its id, its environment and that it may read accounts, and that the address the bank will send the
    /// browser to is registered there, character for character. A bank that is sent to an unregistered address refuses at its own page, where the person
    /// cannot tell why: so the mistake is found here.
    /// </summary>
    private async Task<Result<EbApplication>> CheckApplicationAsync(Guid userId, EbApp app, string environment, CancellationToken ct)
    {
        var redirect = await config.RedirectUrlAsync(ct);
        if (redirect.Length == 0) return RedirectMissing;
        var reply = await client.GetApplicationAsync(userId, app, ct);
        if (!reply.Ok) return reply.Failure!.ToError(time.GetUtcNow());
        if (EbData.ParseApplication(reply.Body) is not { } found || !string.Equals(found.Kid, app.AppId, StringComparison.OrdinalIgnoreCase) || found.Environment != environment || !found.OffersAis)
            return Error.Invalid("bank.profile_mismatch", "The provider does not know this application under this id and environment.");
        if (!found.RedirectUrls.Contains(redirect, StringComparer.Ordinal))
            return Error.Invalid("bank.redirect_unregistered", "The address the bank sends you back to is not registered in your application.");
        return found;
    }

    // ---- choosing a bank

    public async Task<Result<InstitutionList>> InstitutionsAsync(Guid userId, string? country, CancellationToken ct)
    {
        var v = new Validator();
        var code = Country(v, country);
        if (v.Error is { } invalid) return invalid;
        if (await store.LoadAppAsync(userId, ct) is not { } loaded) return await WhyNoAppAsync(store, userId, ct);
        var banks = await BanksAsync(userId, loaded.App, code, ct);
        if (!banks.Ok) return banks.Error!;
        var items = banks.Value.Select(b => new InstitutionView(b.Name, b.Country, b.PsuTypes, b.AuthMethods)).OrderBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        // an empty list is explained: a production application the person has not yet linked their own accounts to lists nothing (O-8)
        return new InstitutionList(items, items.Length > 0 ? null : loaded.Profile is { Environment: "production", Active: false } ? "bank.profile_inactive" : "bank.empty_list");
    }

    private async Task<Result<List<EbBank>>> BanksAsync(Guid userId, EbApp app, string country, CancellationToken ct)
    {
        var reply = await client.GetBanksAsync(userId, app, country, ct);
        return reply.Ok ? EbData.ParseBanks(reply.Body, country) : reply.Failure!.ToError(time.GetUtcNow());
    }

    private static string Country(Validator v, string? country)
    {
        var code = (country ?? "").Trim().ToUpperInvariant();
        if (code.Length != 2 || !code.All(char.IsAsciiLetterUpper)) v.Fail("country", string.IsNullOrWhiteSpace(country) ? Validator.Required : Validator.NotValid);
        return code;
    }

    // ---- connecting (6.1)

    /// <summary>
    /// Step 1: checks what the connect needs before the bank is asked anything, makes the connection (<c>connecting</c>) and its state, and asks the
    /// provider for the address to send the browser to. The consent is the longest the bank allows, at most 365 days, 90 when it says nothing: the
    /// person does not choose a length (fewer renewals). The state is 256 random bits and stored only as its hash.
    /// </summary>
    public async Task<Result<string>> ConnectAsync(Guid userId, ConnectRequest r, CancellationToken ct)
    {
        // a renewal (6.8) is a connect that names the connection it replaces: its bank is the same, so the person need not say it again
        var old = r.Renews is { } renews ? await store.FindRenewableAsync(userId, renews, ct) : null;
        if (r.Renews is not null && old is null) return Error.NotFound();
        var v = new Validator();
        var name = r.Institution is null && old is not null ? old.Value.Institution : v.Text("institution", r.Institution, 200);
        var country = Country(v, r.Country ?? old?.Country);
        var psuType = v.OneOf("psuType", r.PsuType ?? old?.PsuType ?? "personal", ["personal", "business"]);
        if (v.Error is { } invalid) return invalid;
        if (await store.LoadAppAsync(userId, ct) is not { } loaded) return await WhyNoAppAsync(store, userId, ct);
        if (loaded.Profile is { Environment: "production", Active: false }) return Error.Conflict("bank.profile_inactive", "Your production application is not active yet: link your own accounts at the provider first.");
        var redirect = await config.RedirectUrlAsync(ct);
        if (redirect.Length == 0) return RedirectMissing;

        // looked up by name in a fresh list: a bank that is not there (any more) or cannot do this kind of person is refused before anything is made
        var banks = await BanksAsync(userId, loaded.App, country, ct);
        if (!banks.Ok) return banks.Error!;
        if (banks.Value.FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase)) is not { } bank) return Error.Invalid("bank.institution_unknown", "The provider does not list this bank for this country.");
        if (bank.PsuTypes.Count > 0 && !bank.PsuTypes.Contains(psuType, StringComparer.OrdinalIgnoreCase)) return Error.Invalid("bank.psu_unsupported", "This bank does not take this kind of customer.");
        var signIn = CheckSignIn(bank, psuType, r.AuthMethod, r.Credentials);
        if (signIn.Error is { } refused) return refused;
        var consent = bank.MaxConsentSeconds is { } seconds ? TimeSpan.FromSeconds(Math.Min(seconds, LongestConsent.TotalSeconds)) : UnstatedConsent;

        var state = Ids.Token();
        var id = await store.AddConnectingAsync(userId, bank, country, psuType, BankStore.HashState(state), r.Renews, ct);
        var started = await client.StartAuthAsync(userId, loaded.App, bank, psuType, state, redirect, time.GetUtcNow() + consent, ct, signIn.Method, signIn.Credentials);
        if (!started.Ok || EbData.ParseAuthUrl(started.Body) is not { } url)
        {
            await store.DeleteConnectingAsync(userId, id, ct);
            return started.Ok ? Unreadable : started.Failure!.ToError(time.GetUtcNow());
        }
        return url;
    }

    /// <summary>
    /// The sign-in the person typed in, checked against what the provider says of the bank (as FullWorth did): the method must be one the bank offers this kind of
    /// person and is not hidden; the credentials must be fields of that method, each wanted one given, none empty, each matching its <c>template</c>; credentials
    /// without a method are refused. The answers name no value (a value is a secret): only that something was wrong.
    /// </summary>
    public static (string? Method, IReadOnlyDictionary<string, string>? Credentials, Error? Error) CheckSignIn(EbBank bank, string psuType, string? authMethod, IReadOnlyDictionary<string, string>? credentials)
    {
        var given = credentials is { Count: > 0 };
        if (string.IsNullOrWhiteSpace(authMethod))
            return given ? (null, null, Error.Invalid("bank.credentials_invalid", "Sign-in fields need a sign-in method.")) : (null, null, null);
        if (bank.MethodsFor(psuType).FirstOrDefault(m => m.Name == authMethod) is not { } method) return (null, null, Error.Invalid("bank.auth_method_unknown", "The bank does not offer this way to sign in."));
        var clean = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in method.Fields)
        {
            var value = credentials is not null && credentials.TryGetValue(field.Name, out var typed) ? typed.Trim() : "";
            if (value.Length == 0) { if (field.Required) return (null, null, Error.Invalid("bank.credentials_invalid", "A field the bank asks for is missing.")); continue; }
            if (value.Length > 200 || !MatchesTemplate(field.Template, value)) return (null, null, Error.Invalid("bank.credentials_invalid", "A field does not look the way the bank asks for."));
            clean[field.Name] = value;
        }
        if (credentials is not null && credentials.Keys.Any(k => method.Fields.All(f => f.Name != k))) return (null, null, Error.Invalid("bank.credentials_invalid", "The bank does not ask for this field."));
        return (method.Name, clean.Count > 0 ? clean : null, null);
    }

    /// <summary>The whole value must match the provider's template; a template that is no regular expression, or that takes too long, is not held against the person.</summary>
    private static bool MatchesTemplate(string? template, string value)
    {
        if (string.IsNullOrEmpty(template)) return true;
        try { return System.Text.RegularExpressions.Regex.IsMatch(value, "^(?:" + template + ")$", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200)); }
        catch (ArgumentException) { return true; }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { return true; }
    }

    /// <summary>A text that came in through the address, fit for one line of the log: no control characters, at most 200 characters.</summary>
    private static string LogText(string text) => new([.. text.Where(c => !char.IsControl(c)).Take(200)]);

    /// <summary>
    /// Steps 3 to 5: the callback page posts what the bank sent the browser back with. The state must exist, be unused and not have run out, for this
    /// person; it is marked used before the bank is called. A refusal by the person, or any failure, ends the attempt and removes the connection that was
    /// only being made. With a session the connection is sealed, its accounts are stored, and nothing is due before the person has chosen.
    /// </summary>
    public async Task<Result<BankConnection>> FinishAsync(Guid userId, PsuContext psu, FinishRequest r, CancellationToken ct)
    {
        // 10 a minute and person: a guessing attempt on the state is slowed, and the real use is one call
        if (!limit.Allow("bank.finish", userId.ToString(), 10, out var wait)) return Error.TooMany(wait);
        var v = new Validator();
        var state = v.Text("state", r.State, 200);
        var code = v.OptionalText("code", r.Code, 2000);
        var denied = v.OptionalText("error", r.Error, 200);
        if (code.Length == 0 && denied.Length == 0) v.Fail("code", Validator.Required);
        if (v.Error is { } invalid) return invalid;

        if (await store.UseStateAsync(userId, BankStore.HashState(state), ct) is not { } id || await store.FindConnectingAsync(userId, id, ct) is not { } connecting) return StateInvalid;
        if (denied.Length > 0)
        {
            await store.DeleteConnectingAsync(userId, id, ct);
            // the provider's reason stays findable: only "access_denied" is a no (of the person or the bank), everything else is a fault on their side
            log.LogWarning("Connecting {Bank} came back with {Error}: {Description}", connecting.Institution, LogText(denied), LogText(r.Description ?? ""));
            return denied == "access_denied"
                ? Error.Conflict("bank.connect_denied", "The connection was not allowed at the bank.")
                : Error.Conflict("bank.connect_failed", "The bank or the provider reported a fault while connecting.");
        }
        if (await store.LoadAppAsync(userId, ct) is not { } loaded)
        {
            await store.DeleteConnectingAsync(userId, id, ct);
            return await WhyNoAppAsync(store, userId, ct);
        }

        var reply = await client.CreateSessionAsync(userId, loaded.App, code, ct);
        if (!reply.Ok)
        {
            await store.DeleteConnectingAsync(userId, id, ct);
            return reply.Failure!.ToError(time.GetUtcNow());
        }
        if (EbData.ParseSession(reply.Body, connecting.Institution) is not { } session)
        {
            // a session that cannot be used is closed at the bank, if it can be named, and the attempt is over
            if (EbData.SessionId(reply.Body) is { } unusable) await CloseQuietlyAsync(userId, loaded.App, unusable, ct);
            await store.DeleteConnectingAsync(userId, id, ct);
            return new Error(ErrorKind.Failed, "bank.session_unreadable", "The bank's session could not be read.");
        }

        string? replaced = null;
        try
        {
            var accounts = session.Accounts.ToList();
            // an account the session only named by its uid is resolved by its details; one that cannot be is left out (the sync will say so), never guessed
            foreach (var uid in session.BareUids)
            {
                var details = await client.GetAccountDetailsAsync(userId, loaded.App, uid, psu.For(connecting.RequiredHeaders), ct);
                if (details.Ok && EbData.ParseAccount(details.Body, connecting.Institution) is { } resolved && accounts.All(a => a.Identity != resolved.Identity)) accounts.Add(resolved);
            }
            var stored = await store.ActivateAsync(userId, id, session.SessionId, session.ValidUntil, [.. accounts.Select(ToStored)], connecting.RenewsId, ct);
            if (!stored.Ok) { await CloseQuietlyAsync(userId, loaded.App, session.SessionId, ct); return stored.Error!; }
            replaced = stored.Value.ReplacedSession;
        }
        catch
        {
            await CloseQuietlyAsync(userId, loaded.App, session.SessionId, CancellationToken.None);
            throw;
        }
        // The connection that was renewed is gone from our side; its consent at the bank is ended too, if the bank still has it (best effort). Outside the
        // try and never cancelled: a request that is aborted here must not close the new session, which is stored and in use (review of phase B, finding 8).
        if (replaced is not null) await CloseQuietlyAsync(userId, loaded.App, replaced, CancellationToken.None);
        log.LogInformation("Bank: a connection was made with {Accounts} account(s)", session.Accounts.Count + session.BareUids.Count);
        return (await store.FindAsync(userId, id, ct))!;
    }

    /// <summary>The IBAN becomes its token and its last four characters here, in memory, and is not stored in the clear anywhere (1.3).</summary>
    private NewBankAccount ToStored(EbAccount a) =>
        new(a.Uid, a.Identity, a.DisplayName, a.Currency, a.CashAccountType, a.Iban is { } iban ? Convert.FromHexString(tokens.Of(iban)) : null, a.Iban is { Length: >= 4 } i4 ? i4[^4..] : null, a.Holder);

    private async Task CloseQuietlyAsync(Guid userId, EbApp app, string sessionId, CancellationToken ct) => await client.DeleteSessionAsync(userId, app, sessionId, ct);

    // ---- the choice (6.1.6)

    public async Task<Result<BankConnection>> ChooseAsync(Guid userId, Guid connectionId, ChoiceRequest r, CancellationToken ct)
    {
        var v = new Validator();
        var items = r.Accounts ?? [];
        if (items.Count is 0 or > 100) v.Fail("accounts", items.Count == 0 ? Validator.Required : Validator.OutOfRange);
        var choices = new List<AccountChoice>();
        for (var i = 0; i < items.Count && items.Count <= 100; i++)
        {
            var field = $"accounts[{i}]";
            var choice = v.OneOf(field + ".choice", items[i].Choice, ["new", "existing", "skip"]);
            if (items[i].BankAccountId is not { } bankAccount) { v.Fail(field + ".bankAccountId", Validator.Required); continue; }
            if (choice == "existing" && items[i].AccountId is null) v.Fail(field + ".accountId", Validator.Required);
            choices.Add(new(bankAccount, choice, items[i].AccountId, items[i].Currency));
        }
        if (choices.Select(c => c.BankAccountId).Distinct().Count() != choices.Count) v.Fail("accounts", Validator.NotValid);
        if (v.Error is { } invalid) return invalid;

        var done = await store.ChooseAsync(userId, connectionId, choices, r.KeepIban, ct);
        if (!done.Ok) return done.Error!;
        wake.Wake();      // the first read does not wait for the next grain
        return (await store.FindAsync(userId, connectionId, ct))!;
    }

    /// <summary>
    /// Removing takes the connection's lock like a read does, and answers <c>409 bank.sync_running</c> while a read runs, instead of waiting for it: a
    /// read that ends after the removal would otherwise write its outcome over the state <c>removed</c> and bring the connection back (review of phase B,
    /// finding 1; the person presses it again a moment later).
    /// </summary>
    public async Task<Result> RemoveAsync(Guid userId, Guid id, CancellationToken ct)
    {
        await using var lease = await sync.TryLockAsync(id, ct);
        return lease is null ? Error.Conflict("bank.sync_running", "This bank is being read right now.") : await store.MarkRemovedAsync(userId, id, ct);
    }

    // ---- the runner's job

    /// <summary>
    /// Closes the sessions of removed connections at the bank and then deletes their rows (6.8). Done when the bank answered, or says the session is gone
    /// (404, 410, or a consent that has ended); after 7 days of trying the row goes anyway and the consent simply runs out at the bank. A failure leaves
    /// the row for the next tick.
    /// </summary>
    public async Task CloseRemovedAsync(CancellationToken ct)
    {
        foreach (var (userId, id, since) in await store.RemovedAsync(ct))
        {
            var loaded = await store.LoadAppAsync(userId, ct);
            if (time.GetUtcNow() - since < RemovalGivenUpAfter && loaded is not null && await store.SessionIdAsync(userId, id, ct) is { } session)
            {
                var reply = await client.DeleteSessionAsync(userId, loaded.Value.App, session, ct);
                if (!reply.Ok && reply.Failure is not { Status: 404 or 410 } and not { Class: EbClass.Consent })
                {
                    log.LogWarning("Bank: closing a removed connection failed: {Code}", reply.Failure!.Code);
                    continue;
                }
            }
            await store.DeleteRemovedAsync(userId, id, ct);
        }
    }
}
