using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Base.Accounts;
using Base.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Finance.Tests;

/// <summary>
/// The app as a real server in memory on a real PostgreSQL (TEST-01): one schema per test class (<c>IClassFixture&lt;FinanceApp&gt;</c>), migrated by the
/// app's own start, dropped afterwards. Two people: Anna through the real first setup, Ben as a second person with a session of his own.
/// Without FINANCE_TEST_DB (set by scripts/test.sh) the database tests are skipped.
/// </summary>
public sealed class FinanceApp : IAsyncLifetime
{
    private static readonly string? Admin = Environment.GetEnvironmentVariable("FINANCE_TEST_DB");
    public const string Origin = "http://localhost";
    private const string SetupCode = "TEST-CODE-0000";
    public const string Password = "correct horse battery";

    private readonly string _schema = "t_" + Guid.NewGuid().ToString("N");
    private Factory? _factory;

    public NpgsqlDataSource Db { get; private set; } = null!;
    public Person Anna { get; private set; } = null!;
    public Person Ben { get; private set; } = null!;
    public IServiceProvider Services => _factory!.Services;
    /// <summary>The provider's side of every call the app makes to Enable Banking: nothing real is ever called.</summary>
    public FakeBank Bank { get; } = new();
    /// <summary>The bank's side of FinTS: the app's HTTP transport to the one FinTS bank is this, so nothing real is ever called.</summary>
    public FakeFinTsBank FinTs { get; } = new();
    /// <summary>The other side of "Logo holen": no call to a website ever leaves the machine.</summary>
    public FakeLogoSite Logos { get; } = new();
    /// <summary>Every line the app logged during the test.</summary>
    public LogCapture Logs { get; } = new();

    public static void SkipIfMissing() => Assert.SkipWhen(Admin is null, "FINANCE_TEST_DB is not set (use scripts/test.sh)");

    public async ValueTask InitializeAsync()
    {
        if (Admin is null) return;
        await using (var admin = NpgsqlDataSource.Create(Admin)) await admin.ExecAsync($"create schema {_schema}", CancellationToken.None);
        // small, short-lived pools: many test classes side by side must not use up the connections of the test database
        var connection = new NpgsqlConnectionStringBuilder(Admin) { SearchPath = _schema, MaxPoolSize = 20, ConnectionIdleLifetime = 15 }.ConnectionString;
        Db = NpgsqlDataSource.Create(connection);
        _factory = new Factory(connection, Bank, FinTs, Logos, Logs);
        Anna = await FirstPersonAsync("anna");
        Ben = await SecondPersonAsync("ben", Anna.Cookie.Split('=')[0]);
    }

    public async ValueTask DisposeAsync()
    {
        if (Admin is null) return;
        if (_factory is not null) await _factory.DisposeAsync();
        await Db.DisposeAsync();
        await using var admin = NpgsqlDataSource.Create(Admin);
        await admin.ExecAsync($"drop schema {_schema} cascade", CancellationToken.None);
    }

    private async Task<Person> FirstPersonAsync(string name)
    {
        var http = Client();
        var begin = await http.SendAsync(Person.Request(HttpMethod.Post, "/api/setup/begin", new { code = SetupCode, user = name, password = Password }, null));
        Assert.Equal(HttpStatusCode.OK, begin.StatusCode);
        var secret = JsonDocument.Parse(await begin.Content.ReadAsStringAsync()).RootElement.GetProperty("secret").GetString()!;
        // the test passes the code of this moment, as an authenticator app would; the server checks it with its own clock
        var totp = Totp.Hotp(Base32.Decode(secret), TimeProvider.System.GetUtcNow().ToUnixTimeSeconds() / Totp.StepSeconds);
        var finish = await http.SendAsync(Person.Request(HttpMethod.Post, "/api/setup/finish", new { code = SetupCode, user = name, totp }, null));
        Assert.Equal(HttpStatusCode.OK, finish.StatusCode);
        var id = await Db.ScalarAsync<Guid>("select id from users where name = $1", CancellationToken.None, name);
        return new Person(http, id, finish.Headers.GetValues("Set-Cookie").First().Split(';')[0]);
    }

    /// <summary>The base tests its own sign-in; here the second person only needs a row and a session.</summary>
    public async Task<Person> NewPersonAsync(string name) => await SecondPersonAsync(name, Anna.Cookie.Split('=')[0]);

    private async Task<Person> SecondPersonAsync(string name, string cookieName)
    {
        var user = await Services.GetRequiredService<UserStore>().CreateAsync(name, "argon2id$x", Totp.NewSecret(), confirmed: true, [], ["member"], replacePending: false);
        var token = await Services.GetRequiredService<SessionStore>().CreateAsync(user.Id, "127.0.0.1", "test");
        return new Person(Client(), user.Id, cookieName + "=" + token);
    }

    private HttpClient Client() => _factory!.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false, BaseAddress = new Uri(Origin) });

    private sealed class Factory(string connection, FakeBank bank, FakeFinTsBank fints, FakeLogoSite logos, LogCapture logs) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("BASE_DB", connection);
            builder.UseSetting("BASE_SETUP_CODE", SetupCode);
            builder.UseSetting("BASE_SECRET_KEY", Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray()));
            // the runner must not tick under a test on its own: a test that wants one makes it (RunnerTests) and moves its clock itself
            builder.ConfigureLogging(l => l.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
            builder.ConfigureTestServices(services =>
            {
                services.Remove(services.Single(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(Finance.Banks.BankRunner)));
                // the provider is the fake, and the pace of a second between calls is the client's own test (EbClientTests)
                services.AddHttpClient<Finance.Banks.EnableBanking.EbClient>().ConfigurePrimaryHttpMessageHandler(() => bank);
                services.AddSingleton(new Finance.Banks.EnableBanking.EbPace(TimeProvider.System, TimeSpan.Zero));
                services.AddSingleton<Finance.Banks.FinTs.IFinTsTransport>(fints);
                services.AddSingleton(logos.Http);
                // the pause of a second between two requests of the rates job is its own test; here the job does not wait
                services.AddSingleton(new Finance.Rates.RatePace(TimeSpan.Zero));
                services.AddSingleton(new Finance.Depot.PricePace(TimeSpan.Zero));
            });
        }
    }
}

/// <summary>A person with a session, sending what the app's page sends: the own header and origin on everything that changes something (SEC-04).</summary>
public sealed class Person(HttpClient http, Guid id, string cookie)
{
    public Guid Id { get; } = id;
    public string Cookie { get; } = cookie;

    public static HttpRequestMessage Request(HttpMethod method, string url, object? body, string? cookie)
    {
        var req = new HttpRequestMessage(method, url);
        if (body is not null) req.Content = JsonContent.Create(body);
        if (method != HttpMethod.Get) { req.Headers.Add("X-Base", "1"); req.Headers.Add("Origin", FinanceApp.Origin); }
        if (cookie is not null) req.Headers.Add("Cookie", cookie);
        return req;
    }

    public async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(HttpMethod method, string url, object? body = null)
    {
        var res = await http.SendAsync(Request(method, url, body, Cookie));
        var text = await res.Content.ReadAsStringAsync();
        return (res.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    /// <summary>A file sent to <c>POST /api/imports</c> as the page sends it: multipart, with the form fields beside it.</summary>
    public async Task<(HttpStatusCode Status, JsonElement Body)> UploadAsync(string fileName, byte[] bytes, params (string Name, string Value)[] fields)
    {
        var req = Request(HttpMethod.Post, "/api/imports", null, Cookie);
        var form = new MultipartFormDataContent { { new ByteArrayContent(bytes), "file", fileName } };
        foreach (var (name, value) in fields) form.Add(new StringContent(value), name);
        req.Content = form;
        var res = await http.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        return (res.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    /// <summary>Raw bytes sent to a route that takes a body that is not JSON (a picture), as the page sends it. The answer as it is.</summary>
    public Task<HttpResponseMessage> PutBytesAsync(string url, byte[] bytes, string type = "image/png")
    {
        var req = Request(HttpMethod.Put, url, null, Cookie);
        req.Content = new ByteArrayContent(bytes) { Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(type) } };
        return http.SendAsync(req);
    }

    /// <summary>A request as it is, with this person's cookie unless the request has one: for headers a test sets itself.</summary>
    public Task<HttpResponseMessage> SendRawAsync(HttpRequestMessage request) => http.SendAsync(request);

    /// <summary>The same, with the answer handed over as soon as its headers are there and a token that ends the call (a client that leaves).</summary>
    public Task<HttpResponseMessage> SendRawAsync(HttpRequestMessage request, HttpCompletionOption option, CancellationToken ct) => http.SendAsync(request, option, ct);

    /// <summary>A plain GET as a browser sends it, with the cookie or without (the bank sends the browser back from another site, so none arrives).</summary>
    public Task<HttpResponseMessage> RawGetAsync(string url, bool withCookie) => http.SendAsync(Request(HttpMethod.Get, url, null, withCookie ? Cookie : null));

    public Task<(HttpStatusCode Status, JsonElement Body)> Get(string url) => SendAsync(HttpMethod.Get, url);
    public Task<(HttpStatusCode Status, JsonElement Body)> Post(string url, object? body = null) => SendAsync(HttpMethod.Post, url, body ?? new { });
    public Task<(HttpStatusCode Status, JsonElement Body)> Put(string url, object body) => SendAsync(HttpMethod.Put, url, body);
    public Task<(HttpStatusCode Status, JsonElement Body)> Delete(string url) => SendAsync(HttpMethod.Delete, url);

    /// <summary>The body of an answer that must have succeeded.</summary>
    public async Task<JsonElement> OkAsync(Task<(HttpStatusCode Status, JsonElement Body)> call)
    {
        var (status, body) = await call;
        Assert.True(status == HttpStatusCode.OK, $"expected 200, got {(int)status}: {body}");
        return body;
    }

    /// <summary>A call that must have succeeded without an answer (204): a change that has nothing to tell.</summary>
    public async Task DoneAsync(Task<(HttpStatusCode Status, JsonElement Body)> call)
    {
        var (status, body) = await call;
        Assert.True(status == HttpStatusCode.NoContent, $"expected 204, got {(int)status}: {body}");
    }

    /// <summary>A manual account, as the page makes it. Its id.</summary>
    public async Task<Guid> AccountAsync(string name = "Girokonto", string currency = "EUR", Guid? groupId = null) =>
        (await OkAsync(Post("/api/accounts", new { name, kind = "current", currency, groupId }))).GetProperty("id").GetGuid();

    /// <summary>A booking by hand on one of the person's manual accounts. Its id.</summary>
    public async Task<Guid> BookingAsync(Guid accountId, string day, decimal amount, string counterparty = "Bäckerei Beispiel") =>
        (await OkAsync(Post("/api/bookings", new { accountId, day, amount, currency = "EUR", counterparty }))).GetProperty("id").GetGuid();
}
