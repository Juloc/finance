using Base.Data;
using Finance.Audit;
using Finance.Logic;
using Npgsql;

namespace Finance.Shares;

/// <summary>One share of an account as its owner sees it: the person, what they may do, and whether they have said yes.</summary>
public sealed record ShareDto(Guid AccountId, string Account, Guid PersonId, string Person, string Mode, string State, DateTimeOffset InvitedAt, DateTimeOffset? AcceptedAt);

/// <summary>An open invitation as the invited person sees it: who invites, the account's name and kind, and the mode. Nothing else (ARCHITECTURE 17.3).</summary>
public sealed record InvitationDto(Guid AccountId, string Account, string Kind, string Owner, string Mode, DateTimeOffset InvitedAt);

/// <summary>An account somebody shared with the person, in the list "Einstellungen › Teilen".</summary>
public sealed record ReceivedDto(Guid AccountId, string Account, string Kind, string Owner, string Mode);

/// <summary>
/// What is left of the store of shares since the move (M7): the daily job that takes unanswered invitations away. The work of sharing is <see cref="SharesLogic"/>, called by the services of <c>Service/ShareServices.cs</c>.
/// </summary>
public sealed class ShareStore(NpgsqlDataSource db, AppAuditStore audit, ShareConfig config, TimeProvider time)
{
    /// <summary>The daily job: an invitation nobody answered ends after its days (the check of the yes holds the moment it has run out; this takes the row away).</summary>
    public async Task ExpireInvitesAsync(CancellationToken ct)
    {
        var cut = time.GetUtcNow() - await config.InviteLifeAsync(ct);
        await db.InTransactionAsync(async (conn, tx) => await SharesLogic.ExpireAsync(new ConnDb(conn, tx), audit, cut, null, ct), ct);
    }
}
