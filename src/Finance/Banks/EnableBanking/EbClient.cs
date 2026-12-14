using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Base.Core;

namespace Finance.Banks.EnableBanking;

/// <summary>The person's own Enable Banking application: its id (the <c>kid</c>) and the PEM of its private key. Never logged, never returned.</summary>
public sealed record EbApp(string AppId, string PrivateKeyPem);

/// <summary>The answer of a call: the body when it went through, else what may be told about the failure.</summary>
public readonly record struct EbReply(JsonElement Body, EbFailure? Failure)
{
    public bool Ok => Failure is null;
}

/// <summary>
/// One call after another per person, at least a second apart (ARCHITECTURE 6.2 "Pace"). The limits are the <i>application's</i>, and an application is
/// one person's, so the lane is the person: another person's calls never wait for this one's. The lane is held over the whole round trip, retries
/// included. A constant, not a setting: nobody would reasonably change it. [unconfirmed] against the sandbox (B3).
/// </summary>
public sealed class EbPace(TimeProvider time, TimeSpan? spacing = null)
{
    public static readonly TimeSpan Spacing = TimeSpan.FromMilliseconds(1000);
    private readonly TimeSpan _spacing = spacing ?? Spacing;      // only a test asks for another

    private sealed class Lane
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public DateTimeOffset LastStart = DateTimeOffset.MinValue;
    }

    private readonly ConcurrentDictionary<Guid, Lane> _lanes = new();

    /// <summary>Waits for this person's turn and for a second since the last call began. Dispose the lease when the round trip is over.</summary>
    public async Task<IDisposable> EnterAsync(Guid userId, CancellationToken ct)
    {
        var lane = _lanes.GetOrAdd(userId, _ => new Lane());
        await lane.Gate.WaitAsync(ct);
        try
        {
            if (lane.LastStart + _spacing - time.GetUtcNow() is { Ticks: > 0 } wait) await Task.Delay(wait, time, ct);
            lane.LastStart = time.GetUtcNow();
            return new Lease(lane.Gate);
        }
        catch { lane.Gate.Release(); throw; }
    }

    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}

/// <summary>
/// The client of the Enable Banking API (ARCHITECTURE 6.2), over <see cref="HttpClient"/> with no package. It talks to the person's application and to
/// nothing else: the address is the setting <c>bank.base_url</c>, checked at every call; redirects are not followed (the handler is set where the
/// client is registered); the timeout is 90 seconds. A failure is a <see cref="EbFailure"/>, never an exception (CODE-04): the body of an answer is read
/// for the provider's code and then forgotten. Everything marked [unconfirmed] in the design is proven against the sandbox in B3.
/// </summary>
public sealed class EbClient(HttpClient http, EbPace pace, BankConfig config, TimeProvider time)
{
    /// <summary>408, 500, 502, 503 and 504 are tried again at most twice [unconfirmed]; 429 never is.</summary>
    public const int Retries = 2;
    public static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(30);

    private static readonly JsonSerializerOptions BodyJson = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    public Task<EbReply> GetApplicationAsync(Guid userId, EbApp app, CancellationToken ct) => SendAsync(userId, app, HttpMethod.Get, "/application", null, null, ct);

    public Task<EbReply> GetBanksAsync(Guid userId, EbApp app, string country, CancellationToken ct) =>
        SendAsync(userId, app, HttpMethod.Get, $"/aspsps?country={Uri.EscapeDataString(country)}&service=AIS", null, null, ct);

    /// <summary>Starts the person's consent at the bank. <paramref name="state"/> comes back with the browser; the answer holds the address to send the browser to.</summary>
    public Task<EbReply> StartAuthAsync(Guid userId, EbApp app, EbBank bank, string psuType, string state, string redirectUrl, DateTimeOffset validUntil, CancellationToken ct,
        string? authMethod = null, IReadOnlyDictionary<string, string>? credentials = null)
    {
        // the sign-in fields are request data only: they go to the provider in this one body and are kept nowhere
        var body = new Dictionary<string, object?>
        {
            ["access"] = new { balances = true, transactions = true, valid_until = validUntil },
            ["aspsp"] = new { name = bank.Name, country = bank.Country },
            ["state"] = state,
            ["redirect_url"] = redirectUrl,
            ["psu_type"] = psuType,
        };
        if (authMethod is not null) body["auth_method"] = authMethod;
        if (credentials is { Count: > 0 }) body["credentials"] = credentials;
        return SendAsync(userId, app, HttpMethod.Post, "/auth", body, null, ct);
    }

    /// <summary>Exchanges the code the bank sent the browser back with for a session. The code works once.</summary>
    public Task<EbReply> CreateSessionAsync(Guid userId, EbApp app, string code, CancellationToken ct) =>
        SendAsync(userId, app, HttpMethod.Post, "/sessions", new { code }, null, ct);

    /// <summary>An account's details: what a session that only named the account's uid did not say.</summary>
    public Task<EbReply> GetAccountDetailsAsync(Guid userId, EbApp app, string uid, IReadOnlyDictionary<string, string>? psuHeaders, CancellationToken ct) =>
        SendAsync(userId, app, HttpMethod.Get, $"/accounts/{Uri.EscapeDataString(uid)}/details", null, psuHeaders, ct);

    /// <summary>Ends the session at the bank. The session id is a bearer that can read the accounts, so it is in the address and nowhere else, and never in a log.</summary>
    public Task<EbReply> DeleteSessionAsync(Guid userId, EbApp app, string sessionId, CancellationToken ct) =>
        SendAsync(userId, app, HttpMethod.Delete, $"/sessions/{Uri.EscapeDataString(sessionId)}", null, null, ct);

    /// <summary>The session as the bank sees it now: its status and the end of the consent.</summary>
    public Task<EbReply> GetSessionAsync(Guid userId, EbApp app, string sessionId, CancellationToken ct) =>
        SendAsync(userId, app, HttpMethod.Get, $"/sessions/{Uri.EscapeDataString(sessionId)}", null, null, ct);

    public Task<EbReply> GetBalancesAsync(Guid userId, EbApp app, string uid, IReadOnlyDictionary<string, string>? psuHeaders, CancellationToken ct) =>
        SendAsync(userId, app, HttpMethod.Get, $"/accounts/{Uri.EscapeDataString(uid)}/balances", null, psuHeaders, ct);

    /// <summary>
    /// One page of transactions (ARCHITECTURE 6.5.1): without <paramref name="from"/> the bank's whole history (<c>strategy=longest</c>), with it the
    /// window from that day to <paramref name="to"/> (<c>strategy=default</c>); the status filter is not sent, so the pending rows come too.
    /// </summary>
    public Task<EbReply> GetTransactionsAsync(Guid userId, EbApp app, string uid, DateOnly? from, DateOnly to, string? continuationKey, IReadOnlyDictionary<string, string>? psuHeaders, CancellationToken ct)
    {
        var query = new List<string> { from is null ? "strategy=longest" : "strategy=default" };
        if (from is { } day) query.Add($"date_from={day:yyyy-MM-dd}&date_to={to:yyyy-MM-dd}");
        if (continuationKey is not null) query.Add("continuation_key=" + Uri.EscapeDataString(continuationKey));
        return SendAsync(userId, app, HttpMethod.Get, $"/accounts/{Uri.EscapeDataString(uid)}/transactions?{string.Join('&', query)}", null, psuHeaders, ct);
    }

    private async Task<EbReply> SendAsync(Guid userId, EbApp app, HttpMethod method, string path, object? body, IReadOnlyDictionary<string, string>? psuHeaders, CancellationToken ct)
    {
        var baseUrl = await config.BaseUrlAsync(ct);
        // the rule of the setting again at the call: a value that reached the database some other way sends nothing anywhere it must not
        if (!BankUrls.IsAllowedTarget(baseUrl, config.Development)) throw new InvalidOperationException("The address of the provider is not allowed.");
        using var key = EbJwt.ParsePrivateKey(app.PrivateKeyPem) ?? throw new InvalidOperationException("The private key of the application cannot be read.");
        var json = body is null ? null : JsonSerializer.Serialize(body, BodyJson);

        for (var attempt = 0; ; attempt++)
        {
            using var lease = await pace.EnterAsync(userId, ct);
            using var request = new HttpRequestMessage(method, new Uri(baseUrl, path));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", EbJwt.Sign(key, app.AppId, time.GetUtcNow()));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (psuHeaders is not null) foreach (var (name, value) in psuHeaders) request.Headers.TryAddWithoutValidation(name, value);
            if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");

            string content;
            HttpResponseMessage response;
            try
            {
                response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if (await BoundedBody.ReadAsync(response.Content, BoundedBody.Max, ct) is not { } bytes)
                {
                    response.Dispose();
                    return new(default, new EbFailure(EbClass.Unknown, "bank.provider_unreadable", null, (int)response.StatusCode, null));
                }
                content = Encoding.UTF8.GetString(bytes);
            }
            // no answer at all (the network, the timeout): not tried again, and nothing of the exception leaves, whose text may hold the address
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException && !ct.IsCancellationRequested) { return new(default, EbFailure.NoAnswer()); }

            using (response)
            {
                var status = (int)response.StatusCode;
                if (response.IsSuccessStatusCode) return Read(content);
                var failure = EbFailure.From(status, content, RetryAt(response));
                if (failure.Class == EbClass.RateLimit || !IsTransient(response.StatusCode) || attempt >= Retries) return new(default, failure);
                var wait = failure.RetryAt is { } at ? at - time.GetUtcNow() : TimeSpan.FromSeconds(Math.Pow(2, attempt + 1) + Random.Shared.NextDouble());
                await Task.Delay(wait < TimeSpan.Zero ? TimeSpan.Zero : wait > LongestWait ? LongestWait : wait, time, ct);
            }
        }
    }

    private static bool IsTransient(HttpStatusCode code) => code is HttpStatusCode.RequestTimeout or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway
        or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;

    private DateTimeOffset? RetryAt(HttpResponseMessage response) =>
        response.Headers.RetryAfter is { } retry ? retry.Date ?? (retry.Delta is { } delta ? time.GetUtcNow() + delta : null) : null;

    private static EbReply Read(string content)
    {
        if (string.IsNullOrWhiteSpace(content)) return new(JsonDocument.Parse("{}").RootElement, null);
        try { return new(JsonDocument.Parse(content).RootElement.Clone(), null); }
        catch (JsonException) { return new(default, new EbFailure(EbClass.Unknown, "bank.provider_unreadable", null, 200, null)); }
    }
}
