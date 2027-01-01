using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Base.Accounts;
using Base.Data;
using Base.Service;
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

    private static readonly Lazy<Task<string>> PasswordHash = new(() => new PasswordHasher().HashAsync(Password));
    private readonly string _schema = "t_" + Guid.NewGuid().ToString("N");
    private Factory? _factory;

    public NpgsqlDataSource Db { get; private set; } = null!;
    public Person Anna { get; private set; } = null!;
    public Person Ben { get; private set; } = null!;
    public IServiceProvider Services => _factory!.Services;
    private ServiceRoutes Routes { get; set; } = null!;
    /// <summary>The provider's side of every call the app makes to Enable Banking: nothing real is ever called.</summary>
    public FakeBank Bank { get; } = new();
    /// <summary>The bank's side of FinTS: the app's HTTP transport to the one FinTS bank is this, so nothing real is ever called.</summary>
    public FakeFinTsBank FinTs { get; } = new();
    /// <summary>The other side of "Logo holen": no call to a website ever leaves the machine.</summary>
    public FakeLogoSite Logos { get; } = new();
    /// <summary>The app's clock: the system's, until a test sets it.</summary>
    public SetClock Clock { get; } = new();
    /// <summary>Every line the app logged during the test.</summary>
    public LogCapture Logs { get; } = new();

    /// <summary>
    /// Stands the app's clock on noon UTC of a day and gives that day back: a test whose figures depend on the calendar (a month's budget, a year's sums) names its day, so it holds on every day it runs.
    /// </summary>
    public DateOnly Stand(int year, int month, int day)
    {
        Clock.At = new DateTimeOffset(year, month, day, 12, 0, 0, TimeSpan.Zero);
        return new DateOnly(year, month, day);
    }

    /// <summary>The clock of days for a part a test builds itself, on the test's clock.</summary>
    public Finance.PersonDay Days(TimeProvider time) => new(time, Services.GetRequiredService<Zones>());

    public static void SkipIfMissing() => Assert.SkipWhen(Admin is null, "FINANCE_TEST_DB is not set (use scripts/test.sh)");

    public async ValueTask InitializeAsync()
    {
        if (Admin is null) return;
        await using (var admin = NpgsqlDataSource.Create(Admin)) await admin.ExecAsync($"create schema {_schema}", CancellationToken.None);
        // small, short-lived pools: many test classes side by side must not use up the connections of the test database
        var connection = new NpgsqlConnectionStringBuilder(Admin) { SearchPath = _schema, MaxPoolSize = 20, ConnectionIdleLifetime = 15 }.ConnectionString;
        Db = NpgsqlDataSource.Create(connection);
        _factory = new Factory(connection, Bank, FinTs, Logos, Logs, Clock);
        Routes = new ServiceRoutes(Services);
        // the installation's zone is this machine's, so a test's own "today" (DateTime.Now) is the app's: the tests of the person's day set a person's zone
        Services.GetRequiredService<Zones>().Apply(JsonSerializer.Serialize(TimeZoneInfo.Local.Id));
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

    /// <summary>The base tests its own sign-in and setup (pages of 1.0); here the first person only needs a row (an administrator, as the first account is) and a session.</summary>
    private async Task<Person> FirstPersonAsync(string name)
    {
        // with the real password: the steps that ask "confirm it is you" (the bank key, the export) take it
        var user = await Services.GetRequiredService<UserStore>().CreateAsync(name, await PasswordHash.Value, Totp.NewSecret(), confirmed: true, [], ["admin"], replacePending: false);
        var token = await Services.GetRequiredService<SessionStore>().CreateAsync(user.Id, "127.0.0.1", "test");
        return new Person(Client(), user.Id, Cookies.SessionName(new AppId(FinanzenHost.AppIdValue), https: false) + "=" + token, Handled);
    }

    /// <summary>The base tests its own sign-in; here the second person only needs a row and a session.</summary>
    public async Task<Person> NewPersonAsync(string name) => await SecondPersonAsync(name, Anna.Cookie.Split('=')[0]);

    /// <summary>A signed-in person whose role holds no permission (not even Read): what "without write rights" means in the tests of the no-confirmation rule.</summary>
    public async Task<Person> NewPersonWithoutRightsAsync(string name) => await SecondPersonAsync(name, Anna.Cookie.Split('=')[0], role: "nobody");

    private async Task<Person> SecondPersonAsync(string name, string cookieName, string role = "member")
    {
        var user = await Services.GetRequiredService<UserStore>().CreateAsync(name, "argon2id$x", Totp.NewSecret(), confirmed: true, [], [role], replacePending: false);
        var token = await Services.GetRequiredService<SessionStore>().CreateAsync(user.Id, "127.0.0.1", "test");
        return new Person(Client(), user.Id, cookieName + "=" + token, Handled);
    }

    /// <summary>
    /// What <c>PUT /api/settings/{key}</c>, <c>PUT /api/instance-settings/{key}</c> and <c>GET /api/instance-settings</c> were in 0.x, as the services of the base the pages of 1.0 call: a person's own settings (any signed-in person) and the
    /// installation's (the permission of the settings). Null when the address is none of these.
    /// </summary>
    private Task<(HttpStatusCode Status, JsonElement Body)>? Handled(string cookie, HttpMethod method, string url, object? body) => Settings(cookie, method, url, body) ?? Routes.Try(cookie, method, url, body);

    private Task<(HttpStatusCode Status, JsonElement Body)>? Settings(string cookie, HttpMethod method, string url, object? body)
    {
        var instance = url == "/api/instance-settings" || url.StartsWith("/api/instance-settings/", StringComparison.Ordinal);
        if (!instance && !url.StartsWith("/api/settings/", StringComparison.Ordinal)) return null;
        return CallSettingsAsync(cookie, method, url, body, instance);
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> CallSettingsAsync(string cookie, HttpMethod method, string url, object? body, bool instance)
    {
        await using var scopeOfRequest = Services.CreateAsyncScope();
        var scope = scopeOfRequest.ServiceProvider.GetRequiredService<RequestScope>();
        await scope.ResolveCallerAsync(cookie[(cookie.IndexOf('=') + 1)..], CancellationToken.None);
        var rules = Services.GetRequiredService<Base.Web.Settings.SettingRules>();
        if (method == HttpMethod.Get)
        {
            var read = await scope.Run(Services.GetRequiredService<Base.Web.Settings.ReadInstallationSettings>(), new Base.Service.None(), CancellationToken.None);
            if (!read.Ok) return (HttpStatusCode.Forbidden, default);
            var settings = read.Value.ToDictionary(p => p.Key, p => JsonDocument.Parse(p.Value).RootElement.Clone());
            return (HttpStatusCode.OK, JsonSerializer.SerializeToElement(new { settings }));
        }
        var key = url[(url.LastIndexOf('/') + 1)..];
        var scopeKind = instance ? Base.Web.Settings.SettingScope.Instance : Base.Web.Settings.SettingScope.Person;
        if (scope.Caller is null) return (HttpStatusCode.Unauthorized, default);
        if (rules.Find(scopeKind, key) is null) return (HttpStatusCode.NotFound, default);
        var json = JsonSerializer.SerializeToElement(body).GetProperty("value").GetRawText();
        var input = new Base.Web.Settings.SaveSettingsInput([new Base.Web.Settings.SettingChange(key, json)]);
        var saved = instance
            ? await scope.Run(Services.GetRequiredService<Base.Web.Settings.SaveInstallationSettings>(), input, CancellationToken.None)
            : await scope.Run(Services.GetRequiredService<Base.Web.Settings.SaveSettings>(), input, CancellationToken.None);
        return saved.Ok ? (HttpStatusCode.NoContent, default) : ((HttpStatusCode)saved.Error!.Status, JsonSerializer.SerializeToElement(new { error = saved.Error.Code }));
    }

    private HttpClient Client() => _factory!.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false, BaseAddress = new Uri(Origin) });

    private sealed class Factory(string connection, FakeBank bank, FakeFinTsBank fints, FakeLogoSite logos, LogCapture logs, TimeProvider clock) : WebApplicationFactory<Program>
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
                services.AddSingleton<TimeProvider>(clock);
                // the pause of a second between two requests of the rates job is its own test; here the job does not wait
                services.AddSingleton(new Finance.Rates.RatePace(TimeSpan.Zero));
                services.AddSingleton(new Finance.Depot.PricePace(TimeSpan.Zero));
            });
        }
    }
}

/// <summary>A person with a session, sending what the app's page sends: the own header and origin on everything that changes something (SEC-04).</summary>
public sealed class Person(HttpClient http, Guid id, string cookie, Func<string, HttpMethod, string, object?, Task<(HttpStatusCode Status, JsonElement Body)>?>? settings = null)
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

    /// <summary>A live stream: the response as soon as its headers are there, the body read as it comes.</summary>
    public Task<HttpResponseMessage> StreamAsync(string url) => http.SendAsync(Request(HttpMethod.Get, url, null, Cookie), HttpCompletionOption.ResponseHeadersRead);

    public async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(HttpMethod method, string url, object? body = null)
    {
        // the settings of the base had JSON addresses in 0.x (/api/settings, /api/instance-settings); in 1.0 they are services of the base and pages. The test host calls the same services as a person.
        if (settings?.Invoke(Cookie, method, url, body) is { } viaServices) return await viaServices;
        var res = await http.SendAsync(Request(method, url, body, Cookie));
        var text = await res.Content.ReadAsStringAsync();
        try { return (res.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone()); }
        catch (JsonException e) { throw new InvalidOperationException($"{method} {url} answered {(int)res.StatusCode} with something that is not JSON: {text[..Math.Min(text.Length, 200)]}", e); }
    }

    /// <summary>A file as the page of the import posts it: multipart, with the form fields beside it. The test host starts the upload's service and waits for its job (ServiceRoutes).</summary>
    public Task<(HttpStatusCode Status, JsonElement Body)> UploadAsync(string fileName, byte[] bytes, params (string Name, string Value)[] fields) =>
        SendAsync(HttpMethod.Post, "/api/imports", new UploadBody(fileName, bytes, fields));

    /// <summary>Raw bytes sent to a route that takes a body that is not JSON (a picture), as the page sends it. The answer as it is.</summary>
    public async Task<HttpResponseMessage> PutBytesAsync(string url, byte[] bytes, string type = "image/png")
    {
        // the upload of a picture is a service in 1.0 (the page reads the file and calls it): the test host calls the same one
        if (settings?.Invoke(Cookie, HttpMethod.Put, url, bytes) is { } viaServices)
        {
            var (status, answer) = await viaServices;
            return new HttpResponseMessage(status) { Content = new StringContent(answer.ValueKind == JsonValueKind.Undefined ? "" : answer.GetRawText(), System.Text.Encoding.UTF8, "application/json") };
        }
        var req = Request(HttpMethod.Put, url, null, Cookie);
        req.Content = new ByteArrayContent(bytes) { Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(type) } };
        return await http.SendAsync(req);
    }

    /// <summary>A request as it is, with this person's cookie unless the request has one: for headers a test sets itself.</summary>
    public Task<HttpResponseMessage> SendRawAsync(HttpRequestMessage request) => http.SendAsync(request);

    /// <summary>The same, with the answer handed over as soon as its headers are there and a token that ends the call (a client that leaves).</summary>
    public Task<HttpResponseMessage> SendRawAsync(HttpRequestMessage request, HttpCompletionOption option, CancellationToken ct) => http.SendAsync(request, option, ct);

    /// <summary>A plain GET as a browser sends it, with the cookie or without (the bank sends the browser back from another site, so none arrives).</summary>
    /// <summary>A page as this person's browser asks for it with one more cookie of the device.</summary>
    public Task<HttpResponseMessage> RawGetAsync(string url, string deviceCookie) => http.SendAsync(Request(HttpMethod.Get, url, null, Cookie + "; " + deviceCookie));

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

/// <summary>The system's clock, or the moment a test set: only what the time is, waiting stays real.</summary>
public sealed class SetClock : TimeProvider
{
    public DateTimeOffset? At { get; set; }
    public override DateTimeOffset GetUtcNow() => At ?? base.GetUtcNow();
}
