using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Npgsql;

namespace Finance.Shares;

/// <summary>One share of an account as its owner sees it: the person, what they may do, and whether they have said yes.</summary>
public sealed record ShareDto(Guid AccountId, string Account, Guid PersonId, string Person, string Mode, string State, DateTimeOffset InvitedAt, DateTimeOffset? AcceptedAt);

/// <summary>An open invitation as the invited person sees it: who invites, the account's name and kind, and the mode. Nothing else (ARCHITECTURE 17.3).</summary>
public sealed record InvitationDto(Guid AccountId, string Account, string Kind, string Owner, string Mode, DateTimeOffset InvitedAt);

/// <summary>An account somebody shared with the person, in the list "Einstellungen › Teilen".</summary>
public sealed record ReceivedDto(Guid AccountId, string Account, string Kind, string Owner, string Mode);

/// <summary>
/// The shares of accounts: who invites whom, the answer, the mode, taking back, leaving (ARCHITECTURE 17.3, 17.5). A share is made in two steps and nothing is readable before the
/// second (<c>account_access</c> shows active shares only). Every change is audited in the owner's history and in the other person's (section 8, never an amount).
/// </summary>
public sealed class ShareStore(NpgsqlDataSource db, AppAuditStore audit, ShareConfig config, InviteLimiter limiter, TimeProvider time)
{
    public static readonly Error PersonUnknown = Error.Invalid("share.person_unknown", "This person is not known to Finanzen.");

    private static Dictionary<string, string> Detail(params (string Key, string Value)[] pairs) => pairs.ToDictionary(p => p.Key, p => p.Value);

    /// <summary>Who an account is shared with, the invited ones too. "Not found" for an account that is not the person's own (a guest cannot see who else has it).</summary>
    public async Task<Result<List<ShareDto>>> OfAccountAsync(Guid owner, Guid accountId, CancellationToken ct = default)
    {
        if (!await db.ScalarAsync<bool>("select exists (select 1 from accounts where user_id = $1 and id = $2)", ct, owner, accountId)) return Error.NotFound();
        return await db.QueryAsync(Select + "where a.user_id = $1 and s.account_id = $2 order by s.invited_at, u.name", ReadShare, ct, owner, accountId);
    }

    /// <summary>Everything the person has given away: all shares of all their accounts.</summary>
    public Task<List<ShareDto>> GivenAsync(Guid owner, CancellationToken ct = default) =>
        db.QueryAsync(Select + "where a.user_id = $1 order by a.name, s.invited_at limit 500", ReadShare, ct, owner);

    private const string Select = "select s.account_id, a.name, s.person_id, u.name, s.mode, s.state, s.invited_at, s.accepted_at from account_shares s join accounts a on a.id = s.account_id join users u on u.id = s.person_id ";

    private static ShareDto ReadShare(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetGuid(2), r.GetString(3), r.GetString(4), r.GetString(5), r.Time(6), r.IsDBNull(7) ? null : r.Time(7));

    /// <summary>
    /// Invites a person by their exact sign-in name. An unknown name, a person who never signed in, a blocked one and the owner's own all answer the same <c>share.person_unknown</c>
    /// (no oracle for the names of the installation), and every try counts against the hourly limit, known or not.
    /// </summary>
    public async Task<Result<ShareDto>> InviteAsync(Guid owner, Guid accountId, string name, string mode, CancellationToken ct = default)
    {
        if (limiter.Try(owner, await config.InvitesPerHourAsync(ct)) is > 0 and var wait) return Error.TooMany(wait);
        var (maxPeople, maxOpen, life) = (await config.MaxPeopleAsync(ct), await config.MaxOpenInvitesAsync(ct), await config.InviteLifeAsync(ct));
        return await db.InTransactionAsync<Result<ShareDto>>(async (conn, tx) =>
        {
            // the person's lock first (the caps below are counted under it), like every writer that checks a count and then writes (ARCHITECTURE 3.1)
            await PersonLock.TakeAsync(conn, tx, owner, ct);
            string accountName;
            await using (var own = conn.Cmd(tx, "select name from accounts where user_id = $1 and id = $2", owner, accountId))
                if (await own.ExecuteScalarAsync(ct) is not string found) return Error.NotFound(); else accountName = found;
            var now = time.GetUtcNow();
            // an invitation that ran out is gone before anything is counted: it must not block a new one until the daily job comes
            await ExpireAsync(conn, tx, now - life, owner, ct);
            // both caps before the person is looked up, so the answer to a name never depends on a cap (the caps and the name are no oracle for each other)
            if (await Count(conn, tx, "select count(*) from account_shares where account_id = $1", ct, accountId) >= maxPeople) return Error.Conflict("share.too_many", "The account is shared with as many people as it can be.");
            if (await Count(conn, tx, "select count(*) from account_shares s join accounts a on a.id = s.account_id where a.user_id = $1 and s.state = 'invited'", ct, owner) >= maxOpen)
                return Error.Conflict("share.too_many_invites", "Too many invitations are open.");
            Guid person;
            string personName;
            await using (var find = conn.Cmd(tx, "select id, name from users where lower(name) = lower($1) and id <> $2 and state = 'active' and (totp_confirmed or hub_sub is not null)", name.Trim(), owner))
            await using (var r = await find.ExecuteReaderAsync(ct))
            {
                if (!await r.ReadAsync(ct)) return PersonUnknown;
                (person, personName) = (r.GetGuid(0), r.GetString(1));
            }
            if (await Exists(conn, tx, "select exists (select 1 from account_shares where account_id = $1 and person_id = $2)", ct, accountId, person)) return Error.Conflict("share.exists", "The account is shared with this person already.");
            await conn.ExecAsync(tx, "insert into account_shares (account_id, person_id, mode, state, invited_at) values ($1, $2, $3, 'invited', $4)", ct, accountId, person, mode, now);
            await audit.AddAsync(conn, tx, owner, "share.invited", accountId, Detail(("person", person.ToString()), ("mode", mode)), ct);
            return new ShareDto(accountId, accountName, person, personName, mode, "invited", now, null);
        }, ct);
    }

    /// <summary>The mode of a share, changed by the owner. Takes the share row's lock, so a write that is running finishes first and the next one is judged by the new mode.</summary>
    public Task<Result> SetModeAsync(Guid owner, Guid accountId, Guid person, string mode, CancellationToken ct = default) =>
        db.InTransactionAsync<Result>(async (conn, tx) =>
        {
            var changed = await conn.ExecAsync(tx, "update account_shares s set mode = $4 from accounts a where a.id = s.account_id and a.user_id = $1 and s.account_id = $2 and s.person_id = $3 and s.mode <> $4", ct, owner, accountId, person, mode);
            if (changed == 0 && !await Exists(conn, tx, "select exists (select 1 from account_shares s join accounts a on a.id = s.account_id where a.user_id = $1 and s.account_id = $2 and s.person_id = $3)", ct, owner, accountId, person)) return Error.NotFound();
            if (changed > 0) await BothAsync(conn, tx, "share.mode_changed", owner, accountId, person, ("mode", mode), ct);
            return Result.Success;
        }, ct);

    /// <summary>The owner takes a share back (or an invitation): from this transaction on the person's next request is a 404, and what they made on the account stays the owner's.</summary>
    public Task<Result> RevokeAsync(Guid owner, Guid accountId, Guid person, CancellationToken ct = default) =>
        db.InTransactionAsync<Result>(async (conn, tx) =>
        {
            var removed = await conn.ExecAsync(tx, "delete from account_shares s using accounts a where a.id = s.account_id and a.user_id = $1 and s.account_id = $2 and s.person_id = $3", ct, owner, accountId, person);
            if (removed == 0) return Error.NotFound();
            await BothAsync(conn, tx, "share.revoked", owner, accountId, person, null, ct);
            return Result.Success;
        }, ct);

    /// <summary>The invitations open for the person: those that have not run out. Nothing of the account is read yet.</summary>
    public async Task<List<InvitationDto>> IncomingAsync(Guid me, CancellationToken ct = default) =>
        await db.QueryAsync(
            "select s.account_id, a.name, a.kind, u.name, s.mode, s.invited_at from account_shares s join accounts a on a.id = s.account_id join users u on u.id = a.user_id where s.person_id = $1 and s.state = 'invited' and s.invited_at > $2 order by s.invited_at",
            r => new InvitationDto(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.Time(5)), ct, me, time.GetUtcNow() - await config.InviteLifeAsync(ct));

    /// <summary>The accounts that are shared with the person and accepted.</summary>
    public Task<List<ReceivedDto>> ReceivedAsync(Guid me, CancellationToken ct = default) =>
        db.QueryAsync("select x.id, x.name, x.kind, u.name, x.access from shared_accounts x join users u on u.id = x.owner_id where x.person_id = $1 order by x.name, x.id limit 500",
            r => new ReceivedDto(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4)), ct, me);

    public static readonly Error Changed = Error.Conflict("share.changed", "The invitation was changed after you read it.");

    /// <summary>The yes. <paramref name="mode"/> is the mode the person saw when they said it: an owner who changed it meanwhile makes it <c>share.changed</c>, and the page shows the new mode before anything is accepted.</summary>
    public async Task<Result> AcceptAsync(Guid me, Guid accountId, string mode, CancellationToken ct = default)
    {
        var life = await config.InviteLifeAsync(ct);
        return await db.InTransactionAsync<Result>(async (conn, tx) =>
        {
            var now = time.GetUtcNow();
            await using (var find = conn.Cmd(tx, "select mode from account_shares where account_id = $1 and person_id = $2 and state = 'invited' and invited_at > $3 for update", accountId, me, now - life))
                if (await find.ExecuteScalarAsync(ct) is not string current) return Error.NotFound(); else if (current != mode) return Changed;
            await conn.ExecAsync(tx, "update account_shares set state = 'active', accepted_at = $3 where account_id = $1 and person_id = $2", ct, accountId, me, now);
            await BothAsync(conn, tx, "share.accepted", null, accountId, me, ("mode", mode), ct);
            return Result.Success;
        }, ct);
    }

    /// <summary>The invited person says no, or the one who has it leaves: the same row goes. Nothing the person made on the account is taken away.</summary>
    public Task<Result> LeaveAsync(Guid me, Guid accountId, CancellationToken ct = default) =>
        db.InTransactionAsync<Result>(async (conn, tx) =>
        {
            string state;
            await using (var delete = conn.Cmd(tx, "delete from account_shares where account_id = $1 and person_id = $2 returning state", accountId, me))
                if (await delete.ExecuteScalarAsync(ct) is not string found) return Error.NotFound(); else state = found;
            await BothAsync(conn, tx, state == "invited" ? "share.declined" : "share.left", null, accountId, me, null, ct);
            return Result.Success;
        }, ct);

    /// <summary>The daily job: an invitation nobody answered ends after its days (the check in <see cref="AcceptAsync"/> holds the moment it has run out; this takes the row away).</summary>
    public async Task ExpireInvitesAsync(CancellationToken ct)
    {
        var cut = time.GetUtcNow() - await config.InviteLifeAsync(ct);
        await db.InTransactionAsync(async (conn, tx) => await ExpireAsync(conn, tx, cut, null, ct), ct);
    }

    /// <summary>Takes the invitations that ran out (of one owner, or of all) away, with <c>share.expired</c> in the owner's history and in the invited person's.</summary>
    private async Task ExpireAsync(NpgsqlConnection conn, NpgsqlTransaction tx, DateTimeOffset cut, Guid? owner, CancellationToken ct)
    {
        var gone = new List<(Guid Account, Guid Owner, Guid Person)>();
        await using (var cmd = conn.Cmd(tx, "with d as (delete from account_shares where state = 'invited' and invited_at <= $1 and account_id in (select id from accounts where $2::uuid is null or user_id = $2) returning account_id, person_id) select d.account_id, a.user_id, d.person_id from d join accounts a on a.id = d.account_id", cut, owner))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) gone.Add((r.GetGuid(0), r.GetGuid(1), r.GetGuid(2)));
        foreach (var (account, who, person) in gone) await BothAsync(conn, tx, "share.expired", who, account, person, null, ct);
    }

    /// <summary>The audit rows of a change of a share: in the owner's history (<c>person</c> is the other one) and in the person's (<c>owner</c> is the other one).</summary>
    private async Task BothAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string action, Guid? knownOwner, Guid accountId, Guid person, (string Key, string Value)? extra, CancellationToken ct)
    {
        var owner = knownOwner ?? await OwnerOfAsync(conn, tx, accountId, ct);
        var mine = Detail(("person", person.ToString()));
        var theirs = Detail(("owner", owner.ToString()));
        if (extra is { } e) { mine[e.Key] = e.Value; theirs[e.Key] = e.Value; }
        await audit.AddAsync(conn, tx, owner, action, accountId, mine, ct);
        await audit.AddAsync(conn, tx, person, action, accountId, theirs, ct);
    }

    private static async Task<Guid> OwnerOfAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid accountId, CancellationToken ct)
    {
        await using var cmd = conn.Cmd(tx, "select user_id from accounts where id = $1", accountId);
        return (Guid)(await cmd.ExecuteScalarAsync(ct))!;
    }

    private static async Task<bool> Exists(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, CancellationToken ct, params object[] args)
    {
        await using var cmd = conn.Cmd(tx, sql, args);
        return (bool)(await cmd.ExecuteScalarAsync(ct))!;
    }

    private static async Task<long> Count(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, CancellationToken ct, params object[] args)
    {
        await using var cmd = conn.Cmd(tx, sql, args);
        return (long)(await cmd.ExecuteScalarAsync(ct))!;
    }
}
