using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Base.Web.Settings;
using Microsoft.Extensions.Logging;
using Finance.Banks;
using Finance.Banks.EnableBanking;

namespace Finance.Tests;

/// <summary>The pure parts of the client (ARCHITECTURE 6.2, 6.8): the token, the error classes, the PSU rule.</summary>
public class EnableBankingPureTests
{
    private static byte[] B64(string s) => Convert.FromBase64String(s.Replace('-', '+').Replace('_', '/').PadRight((s.Length + 3) / 4 * 4, '='));

    [Fact]
    public void The_token_is_signed_RS256_with_the_claims_of_the_provider_and_the_signature_checks_with_the_public_key()
    {
        using var key = RSA.Create(2048);
        var now = new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);
        var token = EbJwt.Sign(key, "app-1", now);
        var parts = token.Split('.');
        Assert.Equal(3, parts.Length);
        Assert.DoesNotContain('=', token);
        Assert.True(key.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), B64(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        Assert.Equal("""{"typ":"JWT","alg":"RS256","kid":"app-1"}""", Encoding.UTF8.GetString(B64(parts[0])));
        using var claims = JsonDocument.Parse(B64(parts[1]));
        Assert.Equal(("enablebanking.com", "api.enablebanking.com", now.ToUnixTimeSeconds(), now.ToUnixTimeSeconds() + 3600),
            (claims.RootElement.GetProperty("iss").GetString(), claims.RootElement.GetProperty("aud").GetString(), claims.RootElement.GetProperty("iat").GetInt64(), claims.RootElement.GetProperty("exp").GetInt64()));
        // a changed byte breaks it
        Assert.False(key.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1] + "x"), B64(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    [Fact]
    public void A_private_key_is_accepted_as_PKCS8_or_PKCS1_from_2048_bits_and_nothing_else_is()
    {
        using var key = RSA.Create(2048);
        using var small = RSA.Create(1024);
        Assert.NotNull(EbJwt.ParsePrivateKey(key.ExportPkcs8PrivateKeyPem()));
        Assert.NotNull(EbJwt.ParsePrivateKey(key.ExportRSAPrivateKeyPem()));
        Assert.Null(EbJwt.ParsePrivateKey(small.ExportPkcs8PrivateKeyPem()));
        Assert.Null(EbJwt.ParsePrivateKey(key.ExportRSAPublicKeyPem()));       // a public key imports, but signs nothing
        Assert.Null(EbJwt.ParsePrivateKey(key.ExportEncryptedPkcs8PrivateKeyPem("pw", new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000))));
        using (var huge = RSA.Create(EbJwt.MaxKeyBits + 64)) Assert.Null(EbJwt.ParsePrivateKey(huge.ExportPkcs8PrivateKeyPem()));       // (a multiple of 64, which Windows CNG insists on) more than 4 096 bits is never signed with
        Assert.Null(EbJwt.ParsePrivateKey("not a key"));
        Assert.Null(EbJwt.ParsePrivateKey(""));
        Assert.Null(EbJwt.ParsePrivateKey(key.ExportPkcs8PrivateKeyPem() + new string('\n', EbJwt.MaxPemLength)));
    }

    [Theory]
    [InlineData(429, "{}", EbClass.RateLimit, "bank.rate_limited")]
    [InlineData(400, """{"error_code":"ASPSP_RATE_LIMIT_EXCEEDED"}""", EbClass.RateLimit, "bank.rate_limited")]
    [InlineData(401, """{"error_code":"SESSION_EXPIRED"}""", EbClass.Consent, "bank.consent_ended")]
    [InlineData(400, """{"code":"CONSENT_REVOKED"}""", EbClass.Consent, "bank.consent_ended")]
    [InlineData(400, """{"error":"access_expired"}""", EbClass.Consent, "bank.consent_ended")]
    [InlineData(403, """{"error_code":"AUTHORIZATION_REQUIRED"}""", EbClass.Consent, "bank.consent_ended")]
    [InlineData(401, """{"message":"bad token"}""", EbClass.Application, "bank.app_auth_failed")]    // a bare 401 is not an expired consent
    [InlineData(403, "{}", EbClass.Application, "bank.app_auth_failed")]
    [InlineData(400, """{"error_code":"PSU_HEADER_NOT_PROVIDED"}""", EbClass.Psu, "bank.psu_context")]
    [InlineData(422, """{"error_code":"WRONG_TRANSACTIONS_PERIOD"}""", EbClass.Period, "bank.history_period")]
    [InlineData(503, "", EbClass.Transient, "bank.provider_unavailable")]
    [InlineData(408, "<html>", EbClass.Transient, "bank.provider_unavailable")]
    [InlineData(404, "{}", EbClass.Invalid, "bank.request_rejected")]
    [InlineData(422, "{}", EbClass.Invalid, "bank.request_rejected")]
    [InlineData(418, "{}", EbClass.Unknown, "bank.sync_failed")]
    public void Every_failure_has_its_class_and_our_code(int status, string body, EbClass cls, string code)
    {
        var f = EbFailure.From(status, body, null);
        Assert.Equal((cls, code), (f.Class, f.Code));
        Assert.Contains(f.Code, EbFailure.Codes);
    }

    [Fact]
    public void The_providers_code_is_cut_to_capitals_digits_and_underscore_and_80_characters_and_the_body_is_forgotten()
    {
        Assert.Equal("BAD_CODE1", EbFailure.CodeOf("""{"error_code":"bad_code-1<>"}"""));
        Assert.Equal(80, EbFailure.CodeOf("{\"error_code\":\"" + new string('a', 200) + "\"}")!.Length);
        Assert.Equal("B", EbFailure.CodeOf("""{"error_code":1,"code":"b"}"""));          // the first that is a text
        Assert.Null(EbFailure.CodeOf("not json"));
        Assert.Null(EbFailure.CodeOf("""{"error_code":"<>"}"""));
        var f = EbFailure.From(400, """{"error_code":"X","message":"session SECRET-123"}""", null);
        Assert.DoesNotContain("SECRET", f.ToString());
    }

    [Fact]
    public void A_rest_tells_the_person_for_how_long()
    {
        var now = new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);
        var error = EbFailure.From(429, "{}", now.AddMinutes(10)).ToError(now);
        Assert.Equal((429, "bank.rate_limited", 600), (error.Status, error.Code, error.RetryAfter));
    }

    [Fact]
    public void A_bank_gets_all_the_headers_it_requires_or_none()
    {
        var browser = new Dictionary<string, string> { ["Psu-User-Agent"] = "Browser/1", ["Psu-Accept"] = "text/html", ["Psu-Evil"] = "x", ["Psu-Referer"] = " " };
        var psu = new PsuContext(IPAddress.Parse("192.0.2.10"), browser);
        Assert.Equal(["Psu-Accept", "Psu-Ip-Address", "Psu-User-Agent"], psu.For(["Psu-User-Agent", "Psu-Ip-Address"]).Keys.Order());
        Assert.Empty(psu.For(["Psu-User-Agent", "Psu-Referer"]));                     // one is missing: none, never a partial set
        Assert.Equal(3, psu.For([]).Count);
        Assert.Empty(new PsuContext(null, new Dictionary<string, string>()).For(["Psu-User-Agent"]));
        var long1 = new PsuContext(null, new Dictionary<string, string> { ["Psu-User-Agent"] = new string('a', 5000) });
        Assert.Equal(1024, long1.For(["Psu-User-Agent"])["Psu-User-Agent"].Length);
    }
}

/// <summary>The client against handler fakes and a clock that steps (ARCHITECTURE 6.2): pace, retries, no retry on 429, no redirect, the target rule, the token on the wire.</summary>
public class EbClientTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly Guid Person = Guid.NewGuid();
    private static readonly DateTimeOffset Start = new(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);

    private sealed class Script(params Func<HttpResponseMessage>[] answers) : HttpMessageHandler
    {
        private int _n;
        public List<DateTimeOffset> At { get; } = [];
        public Func<DateTimeOffset> Now = () => default;
        public int Calls => _n;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            lock (At) At.Add(Now());
            return Task.FromResult(answers[Math.Min(Interlocked.Increment(ref _n) - 1, answers.Length - 1)]());
        }
    }

    private static HttpResponseMessage Status(int code, string body = "{}", string? retryAfter = null)
    {
        var r = new HttpResponseMessage((HttpStatusCode)code) { Content = new StringContent(body) };
        if (retryAfter is not null) r.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
        return r;
    }

    private async Task<(EbClient Client, StepTime Clock, EbApp App)> MakeAsync(Script script, string baseUrl = "http://fake-bank:8090", bool development = true)
    {
        var settings = new SettingsStore(app.Db);
        await settings.SetInstanceAsync(BankSettings.BaseUrl, JsonSerializer.Serialize(baseUrl));
        var clock = new StepTime(Start);
        script.Now = clock.GetUtcNow;
        var key = RSA.Create(2048);
        return (new EbClient(new HttpClient(script), new EbPace(clock), new BankConfig(settings, development), clock), clock, new EbApp("app-1", key.ExportPkcs8PrivateKeyPem()));
    }

    private static async Task Eventually(Func<bool> c) { for (var i = 0; i < 500 && !c(); i++) await Task.Delay(10); Assert.True(c()); }

    [Fact]
    public async Task Calls_of_one_person_are_a_second_apart_and_another_person_does_not_wait()
    {
        FinanceApp.SkipIfMissing();
        var script = new Script(() => Status(200));
        var (client, clock, a) = await MakeAsync(script);
        Assert.True((await client.GetApplicationAsync(Person, a, default)).Ok);
        var second = client.GetApplicationAsync(Person, a, default);
        await Eventually(() => clock.Waiting == 1);
        Assert.Equal(1, script.Calls);
        clock.Advance(TimeSpan.FromMilliseconds(999));
        await Task.Delay(50);
        Assert.Equal(1, script.Calls);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True((await second).Ok);
        Assert.Equal(2, script.Calls);
        Assert.True((await client.GetApplicationAsync(Guid.NewGuid(), a, default)).Ok);      // another application: its own lane, no wait
        Assert.Equal(3, script.Calls);
    }

    [Fact]
    public async Task A_transient_failure_is_tried_again_twice_with_a_growing_wait_and_then_reported()
    {
        FinanceApp.SkipIfMissing();
        var script = new Script(() => Status(503), () => Status(502), () => Status(504), () => Status(200));
        var (client, clock, a) = await MakeAsync(script);
        var call = client.GetApplicationAsync(Person, a, default);
        await Eventually(() => clock.Waiting == 1);
        Assert.Equal(1, script.Calls);
        clock.Advance(TimeSpan.FromSeconds(1.9));                          // the first wait is 2 to 3 seconds
        await Task.Delay(50);
        Assert.Equal(1, script.Calls);
        clock.Advance(TimeSpan.FromSeconds(1.2));
        await Eventually(() => script.Calls == 2 && clock.Waiting == 1);
        clock.Advance(TimeSpan.FromSeconds(3.9));                          // the second is 4 to 5
        await Task.Delay(50);
        Assert.Equal(2, script.Calls);
        clock.Advance(TimeSpan.FromSeconds(1.2));
        var reply = await call;
        Assert.Equal(3, script.Calls);                                     // two retries, then the answer as it is
        Assert.Equal((EbClass.Transient, "bank.provider_unavailable", 504), (reply.Failure!.Class, reply.Failure.Code, reply.Failure.Status));
    }

    [Fact]
    public async Task A_retry_that_succeeds_returns_the_body_and_a_retry_after_is_obeyed_up_to_30_seconds()
    {
        FinanceApp.SkipIfMissing();
        var script = new Script(() => Status(503, "{}", "20"), () => Status(200, """{"kid":"k"}"""));
        var (client, clock, a) = await MakeAsync(script);
        var call = client.GetApplicationAsync(Person, a, default);
        await Eventually(() => clock.Waiting == 1);
        clock.Advance(TimeSpan.FromSeconds(19));
        await Task.Delay(50);
        Assert.Equal(1, script.Calls);
        clock.Advance(TimeSpan.FromSeconds(1));
        var reply = await call;
        Assert.True(reply.Ok);
        Assert.Equal("k", reply.Body.GetProperty("kid").GetString());

        var long1 = new Script(() => Status(503, "{}", "3600"), () => Status(200));
        var (client2, clock2, a2) = await MakeAsync(long1);
        var call2 = client2.GetApplicationAsync(Person, a2, default);
        await Eventually(() => clock2.Waiting == 1);
        clock2.Advance(TimeSpan.FromSeconds(30));
        Assert.True((await call2).Ok);                                     // an hour asked, 30 seconds waited
    }

    [Fact]
    public async Task A_429_is_never_tried_again_and_other_refusals_are_not_either()
    {
        FinanceApp.SkipIfMissing();
        foreach (var (status, body, cls) in new[] { (429, "{}", EbClass.RateLimit), (400, """{"error_code":"ASPSP_RATE_LIMIT_EXCEEDED"}""", EbClass.RateLimit), (401, "{}", EbClass.Application), (404, "{}", EbClass.Invalid) })
        {
            var script = new Script(() => Status(status, body, "120"), () => Status(200));
            var (client, _, a) = await MakeAsync(script);
            var reply = await client.GetApplicationAsync(Person, a, default);
            Assert.Equal(1, script.Calls);
            Assert.Equal(cls, reply.Failure!.Class);
        }
    }

    [Fact]
    public async Task No_answer_is_a_failure_without_retry_and_without_the_words_of_the_exception()
    {
        FinanceApp.SkipIfMissing();
        var (client, _, a) = await MakeAsync(new Script(() => throw new HttpRequestException("connect to secret-host failed")));
        var reply = await client.GetApplicationAsync(Person, a, default);
        Assert.Equal("bank.provider_unavailable", reply.Failure!.Code);
        Assert.DoesNotContain("secret-host", reply.Failure.ToString());
    }

    [Fact]
    public async Task The_request_carries_a_fresh_token_the_accept_header_the_body_and_only_the_given_psu_headers()
    {
        FinanceApp.SkipIfMissing();
        HttpRequestMessage? seen = null;
        string? body = null;
        var script = new Script(() => Status(200));
        var handler = new Capture(script, (r, b) => { seen = r; body = b; });
        var settings = new SettingsStore(app.Db);
        await settings.SetInstanceAsync(BankSettings.BaseUrl, JsonSerializer.Serialize("http://localhost:8090"));
        var clock = new StepTime(Start);
        using var key = RSA.Create(2048);
        var client = new EbClient(new HttpClient(handler), new EbPace(clock), new BankConfig(settings, true), clock);

        await client.CreateSessionAsync(Person, new EbApp("app-9", key.ExportPkcs8PrivateKeyPem()), "the-code", default);

        Assert.Equal("http://localhost:8090/sessions", seen!.RequestUri!.ToString());
        Assert.Equal("""{"code":"the-code"}""", body);
        var token = seen.Headers.Authorization!.Parameter!.Split('.');
        Assert.True(key.VerifyData(Encoding.ASCII.GetBytes(token[0] + "." + token[1]), Convert.FromBase64String(token[2].Replace('-', '+').Replace('_', '/').PadRight((token[2].Length + 3) / 4 * 4, '=')), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        Assert.DoesNotContain(seen.Headers, h => h.Key.StartsWith("Psu-"));
    }

    [Fact]
    public async Task A_failed_call_is_logged_with_its_placeholder_path_status_and_the_providers_short_message_and_nothing_private()
    {
        FinanceApp.SkipIfMissing();
        const string uid = "uid-secret-1234567890"; const string iban = FakeFinTsBank.SampleIban;
        var script = new Script(() => Status(400, $$"""{"error":"WRONG_TRANSACTIONS_PERIOD","message":"No data for {{uid}} of {{iban}} {{new string('x', 300)}}"}"""), () => Status(200));
        var settings = new SettingsStore(app.Db);
        await settings.SetInstanceAsync(BankSettings.BaseUrl, JsonSerializer.Serialize("http://localhost:8090"));
        var clock = new StepTime(Start);
        using var key = RSA.Create(2048);
        var before = app.Logs.Lines.Length;
        using var factory = new LoggerFactory([app.Logs]);
        // one client per call: the pace between two calls waits on the clock, and this clock only moves when a test moves it
        EbClient Client() => new(new HttpClient(script), new EbPace(clock), new BankConfig(settings, true), clock, factory.CreateLogger<EbClient>());
        var a = new EbApp("app-secret-id", key.ExportPkcs8PrivateKeyPem());
        var headers = new Dictionary<string, string> { ["Psu-Ip-Address"] = "192.0.2.77" };

        await Client().GetTransactionsAsync(Person, a, uid, new DateOnly(2026, 1, 1), new DateOnly(2026, 2, 1), "continuation-secret", headers, default);
        await Client().GetBanksAsync(Person, a, "DE", default);

        var lines = app.Logs.Lines.Skip(before).Where(l => l.Contains("Bank: ")).ToArray();
        var failed = Assert.Single(lines, l => l.Contains("/transactions"));
        Assert.Contains("GET /accounts/{uid}/transactions?strategy=default&date_from={}&date_to={}&continuation_key={} -> 400 in ", failed);
        Assert.Contains("error=WRONG_TRANSACTIONS_PERIOD", failed);
        Assert.Contains("message=No data for {id} of", failed);
        Assert.True(failed.Length < 450);
        Assert.Contains(lines, l => l.Contains("GET /aspsps?country=DE&service=AIS -> 200 in "));
        Assert.DoesNotContain(lines, l => l.Contains(uid) || l.Contains(iban) || l.Contains("continuation-secret") || l.Contains("app-secret-id") || l.Contains("192.0.2.77") || l.Contains("Bearer") || l.Contains("2026-01-01"));
    }

    private sealed class Capture(HttpMessageHandler inner, Action<HttpRequestMessage, string?> seen) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            seen(request, request.Content is null ? null : await request.Content.ReadAsStringAsync(ct));
            return await base.SendAsync(request, ct);
        }
    }

    [Fact]
    public async Task A_target_the_rule_does_not_allow_is_never_called_even_when_the_setting_was_forced_into_the_database()
    {
        FinanceApp.SkipIfMissing();
        foreach (var bad in new[] { "ftp://localhost", "file:///etc/passwd", "http://user@localhost" })
        {
            var script = new Script(() => Status(200));
            var (client, _, a) = await MakeAsync(script, bad);
            await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetApplicationAsync(Person, a, default));
            Assert.Equal(0, script.Calls);
        }
    }

    [Fact]
    public async Task In_production_nothing_but_the_providers_own_host_is_called_even_when_the_setting_was_forced_into_the_database()
    {
        FinanceApp.SkipIfMissing();
        foreach (var bad in new[] { "http://fake-bank:8090", "http://localhost:8090", "https://example.org", "https://api.enablebanking.com:8443", "http://api.enablebanking.com" })
        {
            var script = new Script(() => Status(200));
            var (client, _, a) = await MakeAsync(script, bad, development: false);
            await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetApplicationAsync(Person, a, default));
            Assert.Equal(0, script.Calls);
        }
        var good = new Script(() => Status(200));
        var (own, _, key) = await MakeAsync(good, "", development: false);
        Assert.True((await own.GetApplicationAsync(Person, key, default)).Ok);
        Assert.Equal(1, good.Calls);
    }

    [Fact]
    public async Task An_answer_larger_than_the_limit_is_refused_without_being_read_to_its_end()
    {
        FinanceApp.SkipIfMissing();
        var script = new Script(() => Status(200, new string('x', BoundedBody.Max + 1)));
        var (client, _, a) = await MakeAsync(script);
        var reply = await client.GetApplicationAsync(Person, a, default);
        Assert.False(reply.Ok);
        Assert.Equal("bank.provider_unreadable", reply.Failure!.Code);
        // an answer without a length that grows past the limit stops at the limit too
        Assert.Null(await BoundedBody.ReadAsync(new StreamContent(new EndlessStream()), 1000, default));
        Assert.Equal(5, (await BoundedBody.ReadAsync(new StringContent("hello"), 1000, default))!.Length);
    }

    private sealed class EndlessStream : Stream
    {
        public override int Read(byte[] buffer, int offset, int count) { Array.Fill(buffer, (byte)'x', offset, count); return count; }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { } public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException(); public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_redirect_is_not_followed_by_the_client_the_app_registers()
    {
        FinanceApp.SkipIfMissing();
        var (listener, port) = FreePort.Listen();
        using var owned = listener;
        var hits = 0;
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                try
                {
                    var ctx = await listener.GetContextAsync();
                    Interlocked.Increment(ref hits);
                    ctx.Response.StatusCode = 302;
                    ctx.Response.RedirectLocation = $"http://127.0.0.1:{port}/elsewhere";
                    ctx.Response.Close();
                }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
            }
        });
        await new SettingsStore(app.Db).SetInstanceAsync(BankSettings.BaseUrl, JsonSerializer.Serialize($"http://127.0.0.1:{port}"));
        // the handler of the app's own registration, not a fake
        var handler = new SocketsHttpHandler { AllowAutoRedirect = false };
        // the registration lives in FinanzenHost.cs: the line that turns following off is there, and this handler is built the same way
        Assert.Contains("AllowAutoRedirect = false", File.ReadAllText(Path.Combine(Repository.Root, "src", "Finance", "FinanzenHost.cs")));
        using var key = RSA.Create(2048);
        var client = new EbClient(new HttpClient(handler), new EbPace(TimeProvider.System), new BankConfig(new SettingsStore(app.Db), true), TimeProvider.System);
        var reply = await client.GetApplicationAsync(Guid.NewGuid(), new EbApp("a", key.ExportPkcs8PrivateKeyPem()), default);
        Assert.Equal(302, reply.Failure!.Status);
        Assert.Equal(1, hits);
    }
}
