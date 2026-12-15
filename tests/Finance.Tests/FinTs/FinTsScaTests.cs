using Finance.Banks.FinTs;
using Microsoft.Extensions.Logging;

namespace Finance.Tests.FinTs;

/// <summary>
/// ING (PSD2) answers a dialog start without HKTAN with 9942. A two-step login whose stored parameters announce nothing about TAN still sends HKTAN#6;
/// a bank that announced an older HITANS gets none. And the diagnostic line of every dialog start holds nothing secret.
/// </summary>
public sealed class FinTsScaTests
{
    private static readonly FinTsBankProfile Bank = new(
        "test", "Testbank", "12345678", "TESTDEFFXXX", new Uri("https://fints.example/fints"), new HashSet<FinTsCapability>());

    private static readonly FinTsCredentials Credentials = new(FakeFinTsBank.Login, FakeFinTsBank.FirstPin, "PRODUCT01");

    private static FinTsBankParameters Params(string function, IReadOnlyList<FinTsTanMethod> methods, string? medium = null, Dictionary<string, int>? versions = null)
        => new(5, 3, "SYSTEM-ID-1", function, medium, versions ?? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase), methods, []);

    [Fact]
    public async Task A_two_step_login_with_nothing_announced_sends_HKTAN_6_and_the_bank_that_wants_it_accepts()
    {
        var bank = new FakeFinTsBank { RenewWithoutHktan = true };

        var opened = await new FinTsClient(bank, TimeProvider.System).OpenAsync(Bank, Credentials, Params("942", []));

        Assert.Equal(FinTsResultKind.Success, opened.Kind);
        Assert.Contains("HKTAN", bank.Requests[0]);
    }

    [Fact]
    public async Task The_bank_that_wants_HKTAN_refuses_the_one_step_synchronisation()
    {
        var bank = new FakeFinTsBank { RenewWithoutHktan = true };

        var e = await Assert.ThrowsAnyAsync<Exception>(() => new FinTsClient(bank, TimeProvider.System).SynchronizeAsync(Bank, Credentials));

        Assert.Contains(FakeFinTsBank.RenewText, e.ToString());
    }

    [Fact]
    public async Task A_one_step_function_or_an_older_announced_HITANS_sends_no_HKTAN()
    {
        var oneStep = new CapturingTransport();
        await new FinTsClient(oneStep, TimeProvider.System).OpenAsync(Bank, Credentials, Params("999", []));
        var older = new CapturingTransport();
        var versions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["HITANS"] = 5 };
        await new FinTsClient(older, TimeProvider.System).OpenAsync(Bank, Credentials, Params("942", [], versions: versions));

        Assert.Null(oneStep.Sent().Find("HKTAN"));
        Assert.Null(older.Sent().Find("HKTAN"));
    }

    [Fact]
    public async Task The_diagnostic_line_says_what_is_sent_and_holds_no_login_PIN_system_id_or_medium_name()
    {
        var log = new ListLogger();
        var methods = new[] { new FinTsTanMethod("942", "App-Freigabe", "2", true, true, 3, 1, 1, 7) };
        await new FinTsClient(new CapturingTransport(), TimeProvider.System, log).OpenAsync(Bank, Credentials, Params("942", methods, medium: "Mein-Geheimes-Handy"));
        await new FinTsClient(new CapturingTransport(), TimeProvider.System, log).SynchronizeAsync(Bank, Credentials);

        var lines = log.Lines.Where(l => l.StartsWith("FinTS dialog start", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, lines.Length);
        Assert.Contains("942:v7:decoupled:2", lines[0]);
        Assert.Contains("HKTAN sent v7", lines[0]);
        Assert.Contains("TAN medium present", lines[0]);
        Assert.Contains("12345678", lines[0]);
        Assert.Contains("HKTAN not sent", lines[1]);
        foreach (var line in lines)
        {
            Assert.DoesNotContain(FakeFinTsBank.Login, line);
            Assert.DoesNotContain(FakeFinTsBank.FirstPin, line);
            Assert.DoesNotContain("SYSTEM-ID-1", line);
            Assert.DoesNotContain("Mein-Geheimes-Handy", line);
        }
    }

    private sealed class ListLogger : ILogger<FinTsClient>
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Lines.Add(formatter(state, exception));
    }
}
