namespace Finance.Accounts;

/// <summary>
/// The one-writer-per-account lock (ARCHITECTURE 3.1): whoever writes bookings of an account takes it first, inside its transaction. An import, a
/// booking by hand and, from milestone 2, a sync of the same account all take this one, so they cannot interleave. <c>$1</c> is the account's id.
/// </summary>
public static class AccountLock
{
    public const string Sql = "select pg_advisory_xact_lock(hashtextextended('account:' || $1::text, 0))";
}
