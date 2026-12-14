using Base.Core;
using Finance.Logic;

namespace Finance.Shares;

/// <summary>Whose rows a request works on: the owner's id the stores are called with, the account, and what the person is there (<see cref="Narrowing.Owner"/> for their own).</summary>
public sealed record Resolved(Guid OwnerId, Guid AccountId, string Mode)
{
    public bool IsOwner => Mode == Narrowing.Owner;
}

/// <summary>
/// <b>The one resolver of a write through a share</b> (ARCHITECTURE 17.2). It runs inside the transaction of the write and reads the share row <c>for share</c>, so a share taken
/// back (or lowered) meanwhile waits for the write and the next write fails: a write racing a revoke completes before it or fails after. The stores are then called with
/// <see cref="Resolved.OwnerId"/>, never with an id the request supplied. The same 404 answers (and, for a tool call, an owner whose AI switch is off, <see cref="ToolReach"/>) "does not exist", "not yours" and "not shared with you".
/// </summary>
public static class Access
{
    public static readonly Error ReadOnly = Error.Forbidden("share.read_only", "This account is shared with you to read only.");
    public static readonly Error NotAllowed = Error.Forbidden("share.not_allowed", "A shared account allows only booking, splitting, categorising and noting.");

    public static async ValueTask<Result<Resolved>> ForAccountAsync(IWriteDb db, Guid me, Guid accountId, SharedAction action, CancellationToken ct, Guid[]? hidden = null)
    {
        if ((await db.QueryAsync("select 1 from accounts where user_id = $1 and id = $2", r => r.GetInt32(0), ct, me, accountId)).Count > 0) return new Resolved(me, accountId, Narrowing.Owner);
        var shared = await db.QueryAsync(
            "select a.user_id, s.mode from account_shares s join accounts a on a.id = s.account_id where s.account_id = $2 and s.person_id = $1 and s.state = 'active' for share of s",
            r => (Owner: r.GetGuid(0), Mode: r.GetString(1)), ct, me, accountId);
        return Decide(shared.Count == 0 ? null : (shared[0].Owner, shared[0].Mode, accountId), action, hidden);
    }

    public static async ValueTask<Result<Resolved>> ForBookingAsync(IWriteDb db, Guid me, Guid bookingId, SharedAction action, CancellationToken ct, Guid[]? hidden = null)
    {
        var own = await db.QueryAsync("select account_id from bookings where user_id = $1 and id = $2", r => r.GetGuid(0), ct, me, bookingId);
        if (own.Count > 0) return new Resolved(me, own[0], Narrowing.Owner);
        var shared = await db.QueryAsync(
            """
            select b.user_id, s.mode, b.account_id from bookings b join account_shares s on s.account_id = b.account_id
            where b.id = $2 and s.person_id = $1 and s.state = 'active' for share of s
            """, r => (Owner: r.GetGuid(0), Mode: r.GetString(1), Account: r.GetGuid(2)), ct, me, bookingId);
        return Decide(shared.Count == 0 ? null : shared[0], action, hidden);
    }

    private static Result<Resolved> Decide((Guid Owner, string Mode, Guid Account)? found, SharedAction action, Guid[]? hidden)
    {
        // an owner whose AI switch is off is out of reach of a call that did not come from the browser: the same answer as no account (AI-3, ToolReach)
        if (found is not { } f || hidden?.Contains(f.Owner) == true) return Error.NotFound();
        if (Narrowing.Allows(f.Mode, action)) return new Resolved(f.Owner, f.Account, f.Mode);
        return f.Mode == Narrowing.Viewer ? ReadOnly : NotAllowed;
    }
}
