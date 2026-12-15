using Finance.Banks.FinTs;
using Microsoft.Extensions.Logging;

namespace Finance.Tests.FinTs;

/// <summary>
/// The owner's order of 15 Dec: every message to the bank and every answer is in the log, so a failed read says at once why. The PIN and the login
/// never are. And the dialog start sends the UPD version the bank gave, the same message that worked with ING on 14 Dec.
/// </summary>
public sealed class FinTsLogTests
{
    private static readonly FinTsBankProfile Bank = new(
        "test", "Testbank", "12345678", "TESTDEFFXXX", new Uri("https://fints.example/fints"), new HashSet<FinTsCapability>());

    private static readonly FinTsCredentials Credentials = new("login4711", "geheim-pin-93", "PRODUCT01");

    private static FinTsBankParameters Stored => new(12, 7, "1234", "999", null,
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
        new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase),
        [], [new FinTsAccount(FakeFinTsBank.SampleIban, "TESTDEFFXXX", "0000000000", null, null, "Girokonto", "EUR")]);

    [Fact]
    public async Task Every_message_and_answer_is_logged_without_the_pin_or_the_login()
    {
        var log = new ListLogger();
        await new FinTsClient(new CapturingTransport(), TimeProvider.System, log).OpenAsync(Bank, Credentials, Stored);

        var lines = string.Join("\n", log.Lines);
        Assert.Contains("FinTS sent to 12345678", lines);
        Assert.Contains("HKIDN:v2", lines);
        Assert.Contains("HKVVB:v3", lines);
        Assert.Contains("FinTS answer from 12345678", lines);
        Assert.Contains("[PIN/TAN hidden]", lines);
        Assert.DoesNotContain("geheim-pin-93", lines);
        Assert.DoesNotContain("login4711", lines);
        Assert.Contains("*******11", lines);
    }

    [Fact]
    public async Task The_dialog_start_sends_the_stored_upd_version_even_while_an_account_has_no_kind()
    {
        var transport = new CapturingTransport();
        await new FinTsClient(transport, TimeProvider.System).OpenAsync(Bank, Credentials, Stored);

        var hkvvb = transport.Sent().Find("HKVVB")!;
        Assert.Equal("12", hkvvb.GetText(1, 0));
        Assert.Equal("7", hkvvb.GetText(2, 0));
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
