using System.Net;
using Base.Core;
using Base.Service;
using Base.Web.Settings;
using Finance.Banks;
using Finance.Banks.EnableBanking;
using Finance.Banks.FinTs;

namespace Finance.Services;

// The bank connections as services (docs/MOVE-1.0.md M3, ARCHITECTURE 6). What only reads the database is a real read over the request's connection (the page's one trip); what asks a bank is Op.Execute by nature (a call to another
// server must not sit in a transaction or hold the request's connection, SVC-01). What changes the database and is not a call to a bank (the choice of accounts, marking a connection removed, the application's row) is Execute over the
// stores of 0.x until the accounts and the audit take the call's transaction (stopgap, marked at each). Step-up (AUTH-15, decision 10) is declared on connect, renew, the application's key and the FinTS login and PIN: what lets the app into
// a bank is not a thing a session alone may do.

/// <summary>The country of the list of banks to choose from (two letters).</summary>
public sealed record InstitutionsQuery(string? Country);

/// <summary>The choice of what each bank account of a connection does (new, existing, skip).</summary>
public sealed record BankChoice(Guid Id, ChoiceRequest Choice);

/// <summary>The bank's way back to the app: the state and the code, or what the person said at the bank. The headers of the browser a bank may want to see go with it (the page passes them; without them the address and the browser's name of the call).</summary>
public sealed record BankFinish(FinishRequest Body, PsuContext? Psu = null);

/// <summary>A read of a bank to start: of one connection, or of the bank account that fills one account.</summary>
public sealed record BankReadStart(Guid? ConnectionId, Guid? AccountId, PsuContext? Psu = null);

/// <summary>The id of a read that was started: the page it leads to shows it.</summary>
public sealed record BankReadStarted(Guid Job);

public sealed record BankTan(Guid Id, TanRequest Tan);
public sealed record BankPin(Guid Id, PinRequest Pin);
public sealed record BankRunsQuery(Guid Id, int Limit);

/// <summary>What the page of a TAN shows: where the connection stands, the challenge the bank parked (none once it is answered) and the connection when it is there (it is not while only being made).</summary>
public sealed record FinTsLimitQuery(string Kind, Guid Id);
public sealed record TanState(string State, ChallengeView? Challenge, BankConnection? Connection);

internal static class BankCalls
{
    /// <summary>The headers a bank may want to see of the person's browser: the page's own when it passed them, else what the call knows (the address the base resolved and the browser's name).</summary>
    public static PsuContext Psu(PsuContext? given, ClientInfo client) =>
        given ?? new PsuContext(IPAddress.TryParse(client.Ip, out var ip) ? ip : null, client.UserAgent is { Length: > 0 } agent ? new Dictionary<string, string> { ["Psu-User-Agent"] = agent } : new Dictionary<string, string>());
}

/// <summary>Einstellungen › Bankverbindungen in one trip: the application, the connections with their bank accounts and last runs, the person's switch and what the installation says about FinTS (<see cref="BanksRead"/>).</summary>
[NoTool("bank connections and credentials")]
public sealed class ReadBanks(SettingRules rules) : Service<None, BanksView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<BanksView>> Run(Call<None> c) => await BanksRead.LoadAsync(c.Sql, rules, c.UserId, c.Ct);
}

/// <summary>One connection with the person's own accounts a bank account may fill, for the choice after connecting.</summary>
[NoTool("bank connections and credentials")]
public sealed class ReadBankChoice(SettingRules rules) : Service<ById, BankChoiceView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<BankChoiceView>> Run(Call<ById> c) => await BanksRead.ChoiceAsync(c.Sql, rules, c.UserId, c.In.Id, c.Ct);
}

/// <summary>What the page of a bank shows: the connection, its accounts with where they stand, their latest bookings and the reads of the last days. One trip.</summary>
[NoTool("bank connections and credentials")]
public sealed class ReadBankPlace(SettingRules rules, TimeProvider time) : Service<ById, Finance.Bookings.BankPlace>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<Finance.Bookings.BankPlace>> Run(Call<ById> c) =>
        await Finance.Bookings.PlacesRead.BankAsync(c.Sql, rules, c.UserId, c.In.Id, time.GetUtcNow().AddDays(-Finance.Bookings.PlacesRead.HistoryDays), c.Ct);
}

/// <summary>One read of a connection with what it brought: per account and the bookings themselves (up to 50). Not found for one that is not the person's.</summary>
[NoTool("bank connections and credentials")]
public sealed class ReadBankRun : Service<Finance.Bookings.BankRunKey, Finance.Bookings.BankRunView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<Finance.Bookings.BankRunView>> Run(Call<Finance.Bookings.BankRunKey> c) => await Finance.Bookings.PlacesRead.RunAsync(c.Sql, c.UserId, c.In, c.Ct);
}

/// <summary>The last runs of a connection, newest first (up to 50); not found for one that is not the person's.</summary>
[NoTool("bank connections and credentials")]
public sealed class ReadBankRuns : Service<BankRunsQuery, IReadOnlyList<SyncRun>>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<IReadOnlyList<SyncRun>>> Run(Call<BankRunsQuery> c)
    {
        var batch = c.Sql.Batch();
        var own = batch.Add("select 1 from bank_connections where user_id = $1 and id = $2 and state not in ('connecting', 'removed')", r => r.GetInt32(0), c.UserId, c.In.Id);
        var runs = batch.Add(
            """
            select connection_id, id, trigger, started_at, finished_at, result, error_code, provider_code, counts::text from bank_sync_runs
            where user_id = $1 and connection_id = $2 order by started_at desc, id desc limit $3
            """, r => BanksRead.ReadRun(r, 1), c.UserId, c.In.Id, Math.Clamp(c.In.Limit, 1, 50));
        await batch.RunAsync(c.Ct);
        return own.Items.Count == 0 ? Error.NotFound() : runs.Items;
    }
}

// ---- the person's application at Enable Banking

// stopgap (move to base 1.0): Execute over BankStore, which seals the key and writes the audit on its own connection; with the audit on the call's transaction it is an Op.Write (a call to the provider checks the application first, so it stays Execute)
[NoTool("bank connections and credentials")]
public sealed class SaveBankProfile(BankService banks) : Service<ProfileRequest, ProfileView>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write);

    protected override Error? Validate(ProfileRequest input) => BankService.CheckProfile(input).Error;

    protected override async ValueTask<Result<ProfileView>> Run(Call<ProfileRequest> c) => await banks.SetProfileAsync(c.UserId, c.In, c.Ct);
}

/// <summary>Asks the provider again about the stored application (a production application becomes active only after the person linked their accounts there).</summary>
[NoTool("bank connections and credentials")]
public sealed class VerifyBankProfile(BankService banks) : Service<None, ProfileView>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write);

    protected override async ValueTask<Result<ProfileView>> Run(Call<None> c) => await banks.VerifyProfileAsync(c.UserId, c.Ct);
}

// stopgap (move to base 1.0): Execute over BankStore (the row and the audit on its own connection)
[NoTool("bank connections and credentials")]
public sealed class DeleteBankProfile(BankService banks) : Service<None, None>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous };

    protected override async ValueTask<Result<None>> Run(Call<None> c)
    {
        var done = await banks.DeleteProfileAsync(c.UserId, c.Ct);
        if (!done.Ok) return done.Error!;
        c.Wrote();
        return new None();
    }
}

// ---- connecting

/// <summary>The banks the provider lists for a country, or why the list is empty. A call to the provider with the person's key.</summary>
[NoTool("bank connections and credentials")]
public sealed class ReadBankInstitutions(BankService banks) : Service<InstitutionsQuery, InstitutionList>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<InstitutionList>> Run(Call<InstitutionsQuery> c) => await banks.InstitutionsAsync(c.UserId, c.In.Country, c.Ct);
}

/// <summary>Step 1 of connecting or renewing: makes the connection and its state and answers the address of the bank's own page, where the person allows the access (a renewal names the connection it replaces).</summary>
[NoTool("bank connections and credentials")]
public sealed class ConnectBank(BankService banks) : Service<ConnectRequest, string>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write) ;

    protected override async ValueTask<Result<string>> Run(Call<ConnectRequest> c)
    {
        var made = await banks.ConnectAsync(c.UserId, c.In, c.Ct);
        if (made.Ok) c.Wrote();
        return made;
    }
}

/// <summary>Steps 3 to 5: what the bank sent the browser back with. The state works once for its person; a refusal or any failure ends the attempt.</summary>
[NoTool("bank connections and credentials")]
public sealed class FinishBankConnection(BankService banks) : Service<BankFinish, BankConnection>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write);

    protected override async ValueTask<Result<BankConnection>> Run(Call<BankFinish> c)
    {
        var done = await banks.FinishAsync(c.UserId, BankCalls.Psu(c.In.Psu, c.Client), c.In.Body, c.Ct);
        if (done.Ok) c.Wrote();
        return done;
    }
}

// stopgap (move to base 1.0): Execute over BankStore.ChooseAsync, which makes the accounts and writes the audit on its own transaction (AccountStore and the audit take a connection, not the call's SqlTx, until the accounts become Logic)
[NoTool("bank connections and credentials")]
public sealed class ChooseBankAccounts(BankService banks) : Service<BankChoice, BankConnection>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write);

    protected override async ValueTask<Result<BankConnection>> Run(Call<BankChoice> c)
    {
        var done = await banks.ChooseAsync(c.UserId, c.In.Id, c.In.Choice, c.Ct);
        if (done.Ok) c.Wrote();
        return done;
    }
}

/// <summary>Disconnects a bank: its accounts and bookings stay, the runner closes the session at the bank. Takes the connection's lock (a database session's), so it says "being read" instead of waiting.</summary>
[NoTool("bank connections and credentials")]
public sealed class RemoveBankConnection(BankService banks) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        var done = await banks.RemoveAsync(c.UserId, c.In.Id, c.Ct);
        if (!done.Ok) return done.Error!;
        c.Wrote();
        return new None();
    }
}

// ---- reading

/// <summary>"Jetzt aktualisieren": starts the read beside the request and answers at once with its id (<see cref="BankReads"/>); what is not the person's is not found, an account no bank fills is <c>bank.not_linked</c>. Not Op.Execute for the database's sake: it only hands the work on.</summary>
[NoTool("bank connections and credentials")]
public sealed class StartBankRead(BankReads reads) : Service<BankReadStart, BankReadStarted>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write);

    protected override async ValueTask<Result<BankReadStarted>> Run(Call<BankReadStart> c)
    {
        var started = await reads.StartAsync(c.UserId, c.In.ConnectionId, c.In.AccountId, BankCalls.Psu(c.In.Psu, c.Client), c.Ct);
        return started.Ok ? new BankReadStarted(started.Value) : started.Error!;
    }
}

/// <summary>"Aus gespeicherten Bankdaten neu einlesen": starts the replay of the kept answers of one bank account (its id), as a read's job; what is not the person's is not found.</summary>
[NoTool("bank connections and credentials")]
public sealed class StartBankReplay(BankReads reads) : Service<ById, BankReadStarted>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write);

    protected override async ValueTask<Result<BankReadStarted>> Run(Call<ById> c)
    {
        var started = await reads.StartReplayAsync(c.UserId, c.In.Id, c.Ct);
        return started.Ok ? new BankReadStarted(started.Value) : started.Error!;
    }
}

/// <summary>"Aus gespeicherten Daten neu einlesen" of a connection (its id): the kept answers of all its bank accounts, as one read's job.</summary>
[NoTool("bank connections and credentials")]
public sealed class StartBankConnectionReplay(BankReads reads) : Service<ById, BankReadStarted>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write);

    protected override async ValueTask<Result<BankReadStarted>> Run(Call<ById> c)
    {
        var started = await reads.StartConnectionReplayAsync(c.UserId, c.In.Id, c.Ct);
        return started.Ok ? new BankReadStarted(started.Value) : started.Error!;
    }
}

/// <summary>Where a read stands (the step, the place in the list) or how it ended; memory only, so no database and no trip.</summary>
[NoTool("bank connections and credentials")]
public sealed class ReadBankRead(BankReads reads) : Service<ById, BankReadView>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Read);

    protected override ValueTask<Result<BankReadView>> Run(Call<ById> c) =>
        ValueTask.FromResult<Result<BankReadView>>(reads.Find(c.UserId, c.In.Id) is { } view ? view : Error.NotFound());
}

// ---- FinTS

/// <summary>Connects a FinTS bank with a login and a PIN; a bank that wants the TAN leaves the connection being made with the challenge parked (the page of the TAN follows), and an approval in the bank's app is waited for by the server.</summary>
[NoTool("bank connections and credentials")]
public sealed class ConnectFinTs(FinTsService fints, ApprovalWaits waits) : Service<FinTsConnectRequest, FinTsAnswer>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write);

    protected override Error? Validate(FinTsConnectRequest input) => FinTsService.CheckConnect(input).Error;

    protected override async ValueTask<Result<FinTsAnswer>> Run(Call<FinTsConnectRequest> c)
    {
        var answer = await fints.ConnectAsync(c.UserId, c.In, c.Ct);
        if (!answer.Ok) return answer;
        c.Wrote();
        if (answer.Value.Challenge is { Decoupled: true } waiting) waits.Ensure(c.UserId, answer.Value.Id, waiting.PollSeconds ?? 5);
        return answer;
    }
}

/// <summary>What waits at the bank for this connection: the challenge, the state and the connection. Not found when nothing is parked and the connection is not the person's.</summary>
[NoTool("bank connections and credentials")]
public sealed class ReadFinTsTan(FinTsService fints, BankStore banks) : Service<ById, TanState>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<TanState>> Run(Call<ById> c)
    {
        var connection = await banks.FindAsync(c.UserId, c.In.Id, c.Ct);
        var challenge = await fints.ChallengeAsync(c.UserId, c.In.Id, c.Ct);
        if (connection is null && !challenge.Ok) return Error.NotFound();
        return new TanState(connection?.State ?? "connecting", challenge.Ok ? challenge.Value : null, connection);
    }
}

[NoTool("bank connections and credentials")]
public sealed class SubmitFinTsTan(FinTsService fints) : Service<BankTan, FinTsAnswer>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write);

    protected override Error? Validate(BankTan input) => string.IsNullOrWhiteSpace(input.Tan.Tan) ? Error.Invalid("invalid", "Some fields are not valid.") with { Fields = new Dictionary<string, string> { ["tan"] = Validator.Required } } : null;

    protected override async ValueTask<Result<FinTsAnswer>> Run(Call<BankTan> c)
    {
        var answer = await fints.SubmitTanAsync(c.UserId, c.In.Id, c.In.Tan, c.Ct);
        if (answer.Ok) c.Wrote();
        return answer;
    }
}

/// <summary>One ask whether the person approved in the bank's app (the person's own button; the server asks meanwhile, <see cref="ApprovalWaits"/>).</summary>
[NoTool("bank connections and credentials")]
public sealed class PollFinTs(FinTsService fints) : Service<ById, FinTsAnswer>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write);

    protected override async ValueTask<Result<FinTsAnswer>> Run(Call<ById> c)
    {
        var answer = await fints.PollAsync(c.UserId, c.In.Id, c.Ct);
        if (answer.Ok) c.Wrote();
        return answer;
    }
}

[NoTool("bank connections and credentials")]
public sealed class CancelFinTs(FinTsService fints) : Service<ById, FinTsAnswer>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write);

    protected override async ValueTask<Result<FinTsAnswer>> Run(Call<ById> c)
    {
        var answer = await fints.CancelAsync(c.UserId, c.In.Id, c.Ct);
        if (answer.Ok) c.Wrote();
        return answer;
    }
}

/// <summary>A new PIN (after a wrong one, or one changed at the bank); the connection is read at once afterwards.</summary>
[NoTool("bank connections and credentials")]
public sealed class ChangeFinTsPin(FinTsService fints) : Service<BankPin, FinTsAnswer>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write);

    protected override Error? Validate(BankPin input) => FinTsService.CheckPin(input.Pin);

    protected override async ValueTask<Result<FinTsAnswer>> Run(Call<BankPin> c)
    {
        var answer = await fints.ChangePinAsync(c.UserId, c.In.Id, c.In.Pin, c.Ct);
        if (answer.Ok) c.Wrote();
        return answer;
    }
}

/// <summary>A fresh login of a FinTS connection: the bank asks for a confirmation in its app, as at the first connect; the connection keeps its accounts.</summary>
[NoTool("bank connections and credentials")]
public sealed class ReloginFinTs(FinTsService fints) : Service<BankPin, FinTsAnswer>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write);

    protected override Error? Validate(BankPin input) => FinTsService.CheckPin(input.Pin);

    protected override async ValueTask<Result<FinTsAnswer>> Run(Call<BankPin> c)
    {
        var answer = await fints.ReloginAsync(c.UserId, c.In.Id, c.In.Pin, c.Ct);
        if (answer.Ok) c.Wrote();
        return answer;
    }
}

/// <summary>The tries a FinTS form has left, read before the person tries (nothing is used); with the word whether the bank refused the last PIN of the connection.</summary>
[NoTool("bank connections and credentials")]
public sealed class ReadFinTsLimit(FinTsService fints, BankStore banks) : Service<FinTsLimitQuery, AttemptNote>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<AttemptNote>> Run(Call<FinTsLimitQuery> c)
    {
        var note = fints.Peek(c.In.Kind, c.UserId, c.In.Id);
        if (c.In.Id == Guid.Empty) return note;
        var connection = await banks.FindAsync(c.UserId, c.In.Id, c.Ct);
        return note with { PinRefused = connection?.ErrorCode is FinTsFailure.PinWrong };
    }
}
