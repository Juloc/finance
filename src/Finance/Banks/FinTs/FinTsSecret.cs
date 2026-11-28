namespace Finance.Banks.FinTs;

/// <summary>
/// What a FinTS connection keeps sealed in <c>bank_connections.secret</c> (ARCHITECTURE 1.2, 6.9): the login and the PIN, what the bank announced about
/// itself (system id, TAN medium, the versions and the accounts it listed), and a TAN that is parked. The product id is not in it: it is the
/// installation's setting. The text of this record never leaves the store: no answer, no log and no audit line carries any of it.
/// </summary>
public sealed record FinTsSecret(string Login, string Pin, FinTsBankParameters Parameters, FinTsParked? Parked = null);

/// <summary>A dialog the bank opened and wants a TAN for: where it stands, and what the person is asked. Without it a <c>tan_needed</c> connection has no challenge.</summary>
public sealed record FinTsParked(FinTsSessionState Session, FinTsTanChallenge Challenge);
