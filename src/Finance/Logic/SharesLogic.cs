using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Finance.Shares;
using Npgsql;

namespace Finance.Logic;

/// <summary>
/// The shares of accounts: who invites whom, the answer, the mode, taking back, leaving (ARCHITECTURE 17.3, 17.5), inside the transaction of a write service (<see cref="IWriteDb"/>) or on the request's connection for a read.
/// A share is made in two steps and nothing is readable before the second (<c>account_access</c> shows active shares only). Every change is audited in the owner's history and in the other person's (section 8, never an amount).
/// Every statement names the person it is for (DATA-03): the owner for what the owner does, the guest for what the guest does.
/// </summary>
public static class SharesLogic
{
    public static readonly Error PersonUnknown = Error.Invalid("share.person_unknown", "This person is not known to Finanzen.");
    public static readonly Error Changed = Error.Conflict("share.changed", "The invitation was changed after you read it.");

    private static Dictionary<string, string> Detail(params (string Key, string Value)[] pairs) => pairs.ToDictionary(p => p.Key, p => p.Value);

    public const string Select = "select s.account_id, a.name, s.person_id, u.name, s.mode, s.state, s.invited_at, s.accepted_at from account_shares s join accounts a on a.id = s.account_id join users u on u.id = s.person_id ";

    public static ShareDto ReadShare(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetGuid(2), r.GetString(3), r.GetString(4), r.GetString(5), r.Time(6), r.IsDBNull(7) ? null : r.Time(7));

    public const string OfAccountSql = Select + "where a.user_id = $1 and s.account_id = $2 order by s.invited_at, u.name";
    public const string GivenSql = Select + "where a.user_id = $1 order by a.name, s.invited_at limit 500";
    // $2 and $3: the owners the call may not see (ToolReach)
    public const string ReceivedSql = "select x.id, x.name, x.kind, u.name, x.access from shared_accounts x join users u on u.id = x.owner_id where x.person_id = $1 and x.owner_id <> all($2::uuid[]) order by x.name, x.id limit 500";
    public const string IncomingSql =
        "select s.account_id, a.name, a.kind, u.name, s.mode, s.invited_at from account_shares s join accounts a on a.id = s.account_id join users u on u.id = a.user_id where s.person_id = $1 and s.state = 'invited' and s.invited_at > $2 and a.user_id <> all($3::uuid[]) order by s.invited_at";

    public static ReceivedDto ReadReceived(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4));
    public static InvitationDto ReadInvitation(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.Time(5));

    /// <summary>
    /// Invites a person by their exact sign-in name. An unknown name, a person who never signed in, a blocked one and the owner's own all answer the same <c>share.person_unknown</c>
    /// (no oracle for the names of the installation); the caller counted the try against the hourly limit before, known or not.
    /// </summary>
    public static async ValueTask<Result<ShareDto>> InviteAsync(IWriteDb db, AppAuditStore audit, DateTimeOffset now, Guid owner, Guid accountId, string name, string mode, int maxPeople, int maxOpen, TimeSpan life, CancellationToken ct)
    {
        // the person's lock first (the caps below are counted under it), like every writer that checks a count and then writes (ARCHITECTURE 3.1)
        await PersonLock.TakeAsync(db, owner, ct);
        var account = await db.QueryAsync("select name from accounts where user_id = $1 and id = $2", r => r.GetString(0), ct, owner, accountId);
        if (account.Count == 0) return Error.NotFound();
        // an invitation that ran out is gone before anything is counted: it must not block a new one until the daily job comes
        await ExpireAsync(db, audit, now - life, owner, ct);
        // both caps before the person is looked up, so the answer to a name never depends on a cap (the caps and the name are no oracle for each other)
        if (await CountAsync(db, "select count(*) from account_shares where account_id = $1", ct, accountId) >= maxPeople) return Error.Conflict("share.too_many", "The account is shared with as many people as it can be.");
        if (await CountAsync(db, "select count(*) from account_shares s join accounts a on a.id = s.account_id where a.user_id = $1 and s.state = 'invited'", ct, owner) >= maxOpen)
            return Error.Conflict("share.too_many_invites", "Too many invitations are open.");
        var found = await db.QueryAsync("select id, name from users where lower(name) = lower($1) and id <> $2 and state = 'active' and hub_ended_at is null and (totp_confirmed or hub_sub is not null)", r => (Id: r.GetGuid(0), Name: r.GetString(1)), ct, name.Trim(), owner);
        if (found.Count == 0) return PersonUnknown;
        var (person, personName) = found[0];
        if (await CountAsync(db, "select count(*) from account_shares where account_id = $1 and person_id = $2", ct, accountId, person) > 0) return Error.Conflict("share.exists", "The account is shared with this person already.");
        await db.ExecAsync("insert into account_shares (account_id, person_id, mode, state, invited_at) values ($1, $2, $3, 'invited', $4)", ct, accountId, person, mode, now);
        await audit.AddAsync(db, owner, "share.invited", accountId, Detail(("person", person.ToString()), ("mode", mode)), ct);
        return new ShareDto(accountId, account[0], person, personName, mode, "invited", now, null);
    }

    /// <summary>The mode of a share, changed by the owner. Takes the share row's lock, so a write that is running finishes first and the next one is judged by the new mode.</summary>
    public static async ValueTask<Result> SetModeAsync(IWriteDb db, AppAuditStore audit, Guid owner, Guid accountId, Guid person, string mode, CancellationToken ct)
    {
        var changed = await db.ExecAsync("update account_shares s set mode = $4 from accounts a where a.id = s.account_id and a.user_id = $1 and s.account_id = $2 and s.person_id = $3 and s.mode <> $4", ct, owner, accountId, person, mode);
        if (changed == 0 && await CountAsync(db, "select count(*) from account_shares s join accounts a on a.id = s.account_id where a.user_id = $1 and s.account_id = $2 and s.person_id = $3", ct, owner, accountId, person) == 0) return Error.NotFound();
        if (changed > 0) await BothAsync(db, audit, "share.mode_changed", owner, accountId, person, ("mode", mode), ct);
        return Result.Success;
    }

    /// <summary>The owner takes a share back (or an invitation): from this transaction on the person's next request is a 404, and what they made on the account stays the owner's.</summary>
    public static async ValueTask<Result> RevokeAsync(IWriteDb db, AppAuditStore audit, Guid owner, Guid accountId, Guid person, CancellationToken ct)
    {
        var removed = await db.ExecAsync("delete from account_shares s using accounts a where a.id = s.account_id and a.user_id = $1 and s.account_id = $2 and s.person_id = $3", ct, owner, accountId, person);
        if (removed == 0) return Error.NotFound();
        await BothAsync(db, audit, "share.revoked", owner, accountId, person, null, ct);
        return Result.Success;
    }

    /// <summary>The yes. <paramref name="mode"/> is the mode the person saw when they said it: an owner who changed it meanwhile makes it <c>share.changed</c>, and the page shows the new mode before anything is accepted.</summary>
    public static async ValueTask<Result> AcceptAsync(IWriteDb db, AppAuditStore audit, DateTimeOffset now, Guid me, Guid accountId, string mode, TimeSpan life, CancellationToken ct)
    {
        var current = await db.QueryAsync("select mode from account_shares where account_id = $1 and person_id = $2 and state = 'invited' and invited_at > $3 for update", r => r.GetString(0), ct, accountId, me, now - life);
        if (current.Count == 0) return Error.NotFound();
        if (current[0] != mode) return Changed;
        await db.ExecAsync("update account_shares set state = 'active', accepted_at = $3 where account_id = $1 and person_id = $2", ct, accountId, me, now);
        await BothAsync(db, audit, "share.accepted", null, accountId, me, ("mode", mode), ct);
        return Result.Success;
    }

    /// <summary>The invited person says no, or the one who has it leaves: the same row goes. Nothing the person made on the account is taken away.</summary>
    public static async ValueTask<Result> LeaveAsync(IWriteDb db, AppAuditStore audit, Guid me, Guid accountId, CancellationToken ct)
    {
        var state = await db.QueryAsync("delete from account_shares where account_id = $1 and person_id = $2 returning state", r => r.GetString(0), ct, accountId, me);
        if (state.Count == 0) return Error.NotFound();
        await BothAsync(db, audit, state[0] == "invited" ? "share.declined" : "share.left", null, accountId, me, null, ct);
        return Result.Success;
    }

    /// <summary>Takes the invitations that ran out (of one owner, or of all) away, with <c>share.expired</c> in the owner's history and in the invited person's.</summary>
    public static async ValueTask ExpireAsync(IWriteDb db, AppAuditStore audit, DateTimeOffset cut, Guid? owner, CancellationToken ct)
    {
        var gone = await db.QueryAsync(
            "with d as (delete from account_shares where state = 'invited' and invited_at <= $1 and account_id in (select id from accounts where $2::uuid is null or user_id = $2) returning account_id, person_id) select d.account_id, a.user_id, d.person_id from d join accounts a on a.id = d.account_id",
            r => (Account: r.GetGuid(0), Owner: r.GetGuid(1), Person: r.GetGuid(2)), ct, cut, owner);
        foreach (var (account, who, person) in gone) await BothAsync(db, audit, "share.expired", who, account, person, null, ct);
    }

    /// <summary>The audit rows of a change of a share: in the owner's history (<c>person</c> is the other one) and in the person's (<c>owner</c> is the other one).</summary>
    private static async ValueTask BothAsync(IWriteDb db, AppAuditStore audit, string action, Guid? knownOwner, Guid accountId, Guid person, (string Key, string Value)? extra, CancellationToken ct)
    {
        var owner = knownOwner ?? (await db.QueryAsync("select user_id from accounts where id = $1", r => r.GetGuid(0), ct, accountId))[0];
        var mine = Detail(("person", person.ToString()));
        var theirs = Detail(("owner", owner.ToString()));
        if (extra is { } e) { mine[e.Key] = e.Value; theirs[e.Key] = e.Value; }
        await audit.AddAsync(db, owner, action, accountId, mine, ct);
        await audit.AddAsync(db, person, action, accountId, theirs, ct);
    }

    private static async ValueTask<long> CountAsync(IWriteDb db, string sql, CancellationToken ct, params object[] args) =>
        (await db.QueryAsync(sql, r => r.GetInt64(0), ct, args))[0];
}
