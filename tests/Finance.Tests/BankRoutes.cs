using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Banks;
using Finance.Banks.EnableBanking;
using Finance.Banks.FinTs;
using Finance.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// What the JSON addresses of the bank connections were in 0.x (M3), as the services the pages of 1.0 call (docs/MOVE-1.0.md, decision 11), the same way <see cref="ServiceRoutes"/> answers the addresses of Konten and Buchungen. The guard of a service is
/// the framework's; the rules under it are those the endpoints had. Two things changed with the move and are kept honest here: a read the person asks for runs beside the request (the test waits for it and answers with its outcome, as the old
/// endpoint did), and a step that needs a proof asks for a confirmed session (AUTH-15, declared on the service): the password a body still sends confirms the session first, through the base's own service (see <see cref="Confirmed"/>).
/// </summary>
public sealed partial class ServiceRoutes
{
    public static readonly string[] BankAddresses =
    [
        "GET /api/bank/profile", "PUT /api/bank/profile", "POST /api/bank/profile/verify", "DELETE /api/bank/profile", "GET /api/bank/institutions?country",
        "POST /api/bank/connect", "POST /api/bank/connect/finish", "GET /api/bank/connections?limit&cursor", "GET /api/bank/connections/{id:guid}",
        "PUT /api/bank/connections/{id:guid}/accounts", "DELETE /api/bank/connections/{id:guid}",
        "POST /api/bank/connections/{id:guid}/sync", "GET /api/bank/connections/{id:guid}/runs?limit", "POST /api/accounts/{id:guid}/refresh",
        "POST /api/bank/fints/connect", "GET /api/bank/connections/{id:guid}/challenge", "POST /api/bank/connections/{id:guid}/tan", "POST /api/bank/connections/{id:guid}/poll",
        "POST /api/bank/connections/{id:guid}/cancel", "PUT /api/bank/connections/{id:guid}/pin",
    ];

    [GeneratedRegex(@"^/api/(?:bank/(profile(?:/verify)?|institutions|connect(?:/finish)?|connections|fints/connect)|accounts/([0-9a-fA-F-]{36})/refresh)(?:/([0-9a-fA-F-]{36})(?:/([a-z]+))?)?$")]
    private static partial Regex BankPath();

    private Task<(HttpStatusCode Status, JsonElement Body)>? BankTry(string cookie, HttpMethod method, string path, System.Collections.Specialized.NameValueCollection query, JsonElement body)
    {
        if (BankPath().Match(path) is not { Success: true } m) return null;
        T In<T>() => body.ValueKind == JsonValueKind.Undefined ? Activator.CreateInstance<T>() : body.Deserialize<T>(Json)!;
        var tail = m.Groups[1].Value;
        var account = m.Groups[2].Success ? Guid.Parse(m.Groups[2].Value) : (Guid?)null;
        var id = m.Groups[3].Success ? Guid.Parse(m.Groups[3].Value) : (Guid?)null;
        var action = m.Groups[4].Value;
        var key = $"{method.Method} {(account is not null ? "accounts/{id}/refresh" : tail + (id is null ? "" : "/{id}" + (action == "" ? "" : "/" + action)))}";
        return key switch
        {
            "GET profile" => RunAsync(cookie, async (scope, sp) => Answer(await scope.Run(sp.GetRequiredService<Finance.Services.ReadBanks>(), new None(), CancellationToken.None), v => v.Profile)),
            "PUT profile" => Confirmed(cookie, body, () => Call<SaveBankProfile, ProfileRequest, ProfileView>(cookie, In<ProfileRequest>(), p => p)),
            "POST profile/verify" => Call<VerifyBankProfile, None, ProfileView>(cookie, new None(), p => p),
            "DELETE profile" => Call<DeleteBankProfile, None, None>(cookie, new None(), null),
            "GET institutions" => Call<ReadBankInstitutions, InstitutionsQuery, InstitutionList>(cookie, new(query["country"]), l => l),
            "POST connect" => Confirmed(cookie, body, confirmIfAbsent: true, call: () => Call<ConnectBank, ConnectRequest, string>(cookie, In<ConnectRequest>(), url => new { url })),
            "POST connect/finish" => Call<FinishBankConnection, BankFinish, BankConnection>(cookie, new(In<FinishRequest>()), c => c),
            "GET connections" => RunAsync(cookie, async (scope, sp) => Answer(await scope.Run(sp.GetRequiredService<Finance.Services.ReadBanks>(), new None(), CancellationToken.None), v => new { items = v.Connections, next = (string?)null })),
            "GET connections/{id}" => RunAsync(cookie, async (scope, sp) => Answer(await scope.Run(sp.GetRequiredService<ReadBankChoice>(), new ById(id!.Value), CancellationToken.None), v => v.Connection)),
            "PUT connections/{id}/accounts" => Call<ChooseBankAccounts, BankChoice, BankConnection>(cookie, new(id!.Value, In<ChoiceRequest>()), c => c),
            "DELETE connections/{id}" => Call<RemoveBankConnection, ById, None>(cookie, new(id!.Value), null),
            "GET connections/{id}/runs" => Call<ReadBankRuns, BankRunsQuery, IReadOnlyList<SyncRun>>(cookie, new(id!.Value, int.TryParse(query["limit"], out var limit) ? limit : 20), runs => new { items = runs, next = (string?)null }),
            "POST connections/{id}/sync" => ReadAsync(cookie, id, null),
            "POST accounts/{id}/refresh" => ReadAsync(cookie, null, account),
            "POST fints/connect" => Confirmed(cookie, body, () => Call<ConnectFinTs, FinTsConnectRequest, FinTsAnswer>(cookie, In<FinTsConnectRequest>(), a => a)),
            "GET connections/{id}/challenge" => RunAsync(cookie, async (scope, sp) => Answer(await scope.Run(sp.GetRequiredService<ReadFinTsTan>(), new ById(id!.Value), CancellationToken.None), v => v.Challenge, notFoundWithout: true)),
            "POST connections/{id}/tan" => Call<SubmitFinTsTan, BankTan, FinTsAnswer>(cookie, new(id!.Value, In<TanRequest>()), a => a),
            "POST connections/{id}/poll" => Call<PollFinTs, ById, FinTsAnswer>(cookie, new(id!.Value), a => a),
            "POST connections/{id}/cancel" => Call<CancelFinTs, ById, FinTsAnswer>(cookie, new(id!.Value), a => a),
            "PUT connections/{id}/pin" => Confirmed(cookie, body, () => Call<ChangeFinTsPin, BankPin, FinTsAnswer>(cookie, new(id!.Value, In<PinRequest>()), a => a)),
            _ => null,
        };
    }

    private static (HttpStatusCode Status, JsonElement Body) Answer<TIn>(Result<TIn> result, Func<TIn, object?> shape, bool notFoundWithout = false)
    {
        if (!result.Ok) return Fail(result.Error!);
        var shaped = shape(result.Value);
        return shaped is null && notFoundWithout ? Fail(Error.NotFound()) : (HttpStatusCode.OK, JsonSerializer.SerializeToElement(shaped, Json));
    }

    /// <summary>
    /// A step with a step-up. A body that sends <c>current</c> (the password, as the endpoint took it) confirms the session first through the base's own <see cref="Base.Accounts.ConfirmIdentity"/>, the way the confirm page does, and a wrong
    /// one is refused as that service refuses it; a body without it stands on what the session has (a person made a moment ago is confirmed, one whose proof a test removed is not: <c>stepup.needed</c>).
    /// </summary>
    private async Task<(HttpStatusCode Status, JsonElement Body)> Confirmed(string cookie, JsonElement body, Func<Task<(HttpStatusCode Status, JsonElement Body)>> call, bool confirmIfAbsent = false)
    {
        if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("current", out var current) && current.ValueKind == JsonValueKind.String)
        {
            var proved = await RunAsync(cookie, async (scope, sp) =>
            {
                var done = await scope.Run(sp.GetRequiredService<Base.Accounts.ConfirmIdentity>(), new Base.Accounts.ConfirmInput(current.GetString()!, "bank.key"), CancellationToken.None);
                return done.Ok ? (HttpStatusCode.NoContent, default) : Fail(done.Error!);
            });
            if (proved.Status != HttpStatusCode.NoContent) return proved;
        }
        // connecting a bank is something a test's person does many times over a long run: the session is confirmed as a person confirms it a moment before (the stale session has its own tests, on the key, the PIN and the FinTS login)
        else if (confirmIfAbsent)
            await RunAsync(cookie, async (scope, sp) =>
            {
                if (scope.Caller is { } caller) await sp.GetRequiredService<Npgsql.NpgsqlDataSource>().ExecAsync("update sessions set confirmed_at = now() where user_id = $1", CancellationToken.None, caller.UserId);
                return (HttpStatusCode.NoContent, default(JsonElement));
            });
        return await call();
    }

    /// <summary>"Jetzt aktualisieren" as the old endpoint answered: the read is started (its answer is the id of the job) and awaited, so the summary or the error that ended it is the answer.</summary>
    private async Task<(HttpStatusCode Status, JsonElement Body)> ReadAsync(string cookie, Guid? connection, Guid? account) =>
        await RunAsync(cookie, async (scope, sp) =>
        {
            var started = await scope.Run(sp.GetRequiredService<StartBankRead>(), new BankReadStart(connection, account), CancellationToken.None);
            if (!started.Ok) return Fail(started.Error!);
            var reads = sp.GetRequiredService<BankReads>();
            for (var i = 0; i < 600; i++)
            {
                if (reads.Find(scope.Caller!.UserId, started.Value.Job) is { State: "done" } done)
                    return done.Summary is { } s ? (HttpStatusCode.OK, JsonSerializer.SerializeToElement(s, Json)) : Fail(done.Error!);
                await Task.Delay(50);
            }
            throw new TimeoutException("the read did not end");
        });
}
