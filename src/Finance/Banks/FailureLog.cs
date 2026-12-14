using Npgsql;

namespace Finance.Banks;

/// <summary>
/// What the log may say of an exception from a bank read. The type always; for a database exception (<see cref="NpgsqlException"/>, <see cref="PostgresException"/>)
/// also its <c>Message</c> and, for the server's own error, its <c>SqlState</c>: they say what went wrong and hold no row data. Never the inner exception,
/// the command text, its parameters or <c>Detail</c>; any other exception stays type-only, because its text can hold what the code was working on.
/// </summary>
public static class FailureLog
{
    public static string Describe(Exception e) => e switch
    {
        PostgresException p => $"{p.GetType().Name} (SqlState {p.SqlState}: {p.Message})",
        NpgsqlException n => $"{n.GetType().Name} ({n.Message})",
        _ => e.GetType().Name,
    };
}
