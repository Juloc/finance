using Finance.Banks;
using Npgsql;

namespace Finance.Tests;

public sealed class FailureLogTests
{
    [Fact]
    public void ADatabaseExceptionShowsItsMessageAndSqlStateOnly()
    {
        var pg = new PostgresException("deadlock detected", "ERROR", "ERROR", "40P01", detail: "Key (iban)=(DE00 invented)");
        var text = FailureLog.Describe(pg);

        Assert.Contains("PostgresException", text);
        Assert.Contains("40P01", text);
        Assert.Contains("deadlock detected", text);
        Assert.DoesNotContain("invented", text);
        Assert.Equal("NpgsqlException (connection lost)", FailureLog.Describe(new NpgsqlException("connection lost", new InvalidOperationException("secret row value"))));
    }

    [Fact]
    public void AnyOtherExceptionStaysTypeOnly()
    {
        Assert.Equal("InvalidOperationException", FailureLog.Describe(new InvalidOperationException("secret row value")));
    }
}
