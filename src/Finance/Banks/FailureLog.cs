using Npgsql;

namespace Finance.Banks;

/// <summary>
/// What the log may say of an exception from a bank read. The type always; for a database exception (<see cref="NpgsqlException"/>, <see cref="PostgresException"/>)
/// also its message (for the server's own error <c>MessageText</c>, since its <c>Message</c> carries <c>Detail</c>, which can hold row values) and <c>SqlState</c>: they say what went wrong and hold no row data. Never the inner exception,
/// the command text, its parameters or <c>Detail</c>; any other exception stays type-only, because its text can hold what the code was working on.
/// </summary>
public static class FailureLog
{
    public static string Describe(Exception e) => e switch
    {
        PostgresException p => $"{p.GetType().Name} (SqlState {p.SqlState}: {p.MessageText})",
        NpgsqlException n => $"{n.GetType().Name} ({n.Message})",
        _ => e.GetType().Name,
    };
}
