using Base.Core;
using Base.Data;
using Npgsql;

namespace Finance.Shares;

/// <summary>Whose rows a request works on: the owner's id the stores are called with, the account, and what the person is there (<see cref="Narrowing.Owner"/> for their own).</summary>
public sealed record Resolved(Guid OwnerId, Guid AccountId, string Mode)
{
    public bool IsOwner => Mode == Narrowing.Owner;
}

/// <summary>
/// <b>The one resolver of a write through a share</b> (ARCHITECTURE 17.2). It runs inside the transaction of the write and reads the share row <c>for share</c>, so a share taken
/// back (or lowered) meanwhile waits for the write and the next write fails: a write racing a revoke completes before it or fails after. The stores are then called with
/// <see cref="Resolved.OwnerId"/>, never with an id the request supplied. The same 404 answers "does not exist", "not yours" and "not shared with you".
/// </summary>
public static class Access
{
    public static readonly Error ReadOnly = Error.Forbidden("share.read_only", "This account is shared with you to read only.");
    public static readonly Error NotAllowed = Error.Forbidden("share.not_allowed", "A shared account allows only booking, splitting, categorising and noting.");

    public static async Task<Result<Resolved>> ForAccountAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid me, Guid accountId, SharedAction action, CancellationToken ct)
    {
        await using (var own = conn.Cmd(tx, "select 1 from accounts where user_id = $1 and id = $2", me, accountId))
            if (await own.ExecuteScalarAsync(ct) is not null) return new Resolved(me, accountId, Narrowing.Owner);
        await using var shared = conn.Cmd(tx,
            "select a.user_id, s.mode from account_shares s join accounts a on a.id = s.account_id where s.account_id = $2 and s.person_id = $1 and s.state = 'active' for share of s", me, accountId);
        return await DecideAsync(shared, accountId, action, ct);
    }

    public static async Task<Result<Resolved>> ForBookingAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid me, Guid bookingId, SharedAction action, CancellationToken ct)
    {
        await using (var own = conn.Cmd(tx, "select account_id from bookings where user_id = $1 and id = $2", me, bookingId))
            if (await own.ExecuteScalarAsync(ct) is Guid account) return new Resolved(me, account, Narrowing.Owner);
        await using var shared = conn.Cmd(tx,
            """
            select b.user_id, s.mode, b.account_id from bookings b join account_shares s on s.account_id = b.account_id
            where b.id = $2 and s.person_id = $1 and s.state = 'active' for share of s
            """, me, bookingId);
        return await DecideAsync(shared, null, action, ct);
    }

    private static async Task<Result<Resolved>> DecideAsync(NpgsqlCommand find, Guid? account, SharedAction action, CancellationToken ct)
    {
        Guid owner, accountId;
        string mode;
        await using (var r = await find.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) return Error.NotFound();
            (owner, mode, accountId) = (r.GetGuid(0), r.GetString(1), account ?? r.GetGuid(2));
        }
        if (Narrowing.Allows(mode, action)) return new Resolved(owner, accountId, mode);
        return mode == Narrowing.Viewer ? ReadOnly : NotAllowed;
    }
}
