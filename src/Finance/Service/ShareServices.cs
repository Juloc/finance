using Base.Core;
using Base.Service;
using Finance.Audit;
using Finance.Logic;
using Finance.Shares;

namespace Finance.Services;

// Teilen (M7, ARCHITECTURE 17): who has my account, invite, change, take back; the invited person's yes and no; what a guest picks from. Every service here is about sharing itself or about the owner's picker for a guest, and has none of the
// AI tools: giving access to a booking list is the person's own step, and what a guest sees is the owner's data (decision 9: the owner's real ids are in every field of the five-role test).
// Every statement names the person it is for (DATA-03): the owner for what the owner does (an account that is not hers is "not found"), the guest for what the guest does.

public sealed record ShareInvite(Guid AccountId, string? Person, string? Mode);
public sealed record ShareRef(Guid AccountId, Guid PersonId);
public sealed record ShareAnswer(Guid AccountId, string? Mode);
public sealed record SharedPickQuery(Guid? AccountId);
public sealed record SharesView(IReadOnlyList<ShareDto> Given, IReadOnlyList<ReceivedDto> Received, IReadOnlyList<InvitationDto> Incoming)
{
    [System.Text.Json.Serialization.JsonIgnore] public IReadOnlyDictionary<Guid, Finance.Accounts.AccountFace> Faces { get; init; } = Finance.Accounts.AccountFaces.None;
}

internal static class ShareChecks
{
    public const int MaxName = 100;

    public static Error? Mode(string? mode) { var v = new Validator(); v.OneOf("mode", mode, Narrowing.Modes); return v.Error; }
}

/// <summary>Who an account is shared with, the invited ones too. "Not found" for an account that is not the person's own (a guest cannot see who else has it).</summary>
[Tool]
public sealed class ReadAccountShares : Service<ById, IReadOnlyList<ShareDto>>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override async ValueTask<Result<IReadOnlyList<ShareDto>>> Run(Call<ById> c)
    {
        var batch = c.Sql.Batch();
        var own = batch.Add("select 1 from accounts where user_id = $1 and id = $2", r => r.GetInt32(0), c.UserId, c.In.Id);
        var shares = batch.Add(SharesLogic.OfAccountSql, SharesLogic.ReadShare, c.UserId, c.In.Id);
        await batch.RunAsync(c.Ct);
        return own.Items.Count == 0 ? Error.NotFound() : shares.Items;
    }
}

/// <summary>Einstellungen › Teilen in one trip: what the person gave away (all shares of all their accounts), what was given to them and accepted, and the invitations that are open for them.</summary>
[Tool]
public sealed class ReadShares(ShareConfig config, ToolReach reach, TimeProvider time) : Service<None, SharesView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override async ValueTask<Result<SharesView>> Run(Call<None> c)
    {
        var cut = time.GetUtcNow() - await config.InviteLifeAsync(c.Ct);
        var hidden = await reach.HiddenOwnersAsync(c.Caller, c.Ct);
        var batch = c.Sql.Batch();
        var given = batch.Add(SharesLogic.GivenSql, SharesLogic.ReadShare, c.UserId);
        var received = batch.Add(SharesLogic.ReceivedSql, SharesLogic.ReadReceived, c.UserId, hidden);
        var incoming = batch.Add(SharesLogic.IncomingSql, SharesLogic.ReadInvitation, c.UserId, cut, hidden);
        var faces = Finance.Accounts.AccountFaces.Add(batch, c.UserId);
        await batch.RunAsync(c.Ct);
        return new SharesView(given.Items, received.Items, incoming.Items) { Faces = faces.Faces };
    }
}

/// <summary>The invitations open for the person: those that have not run out. Nothing of the account is read yet.</summary>
[Tool]
public sealed class ReadInvitations(ShareConfig config, ToolReach reach, TimeProvider time) : Service<None, IReadOnlyList<InvitationDto>>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override async ValueTask<Result<IReadOnlyList<InvitationDto>>> Run(Call<None> c) =>
        await c.Sql.QueryAsync(SharesLogic.IncomingSql, SharesLogic.ReadInvitation, c.Ct, c.UserId, time.GetUtcNow() - await config.InviteLifeAsync(c.Ct), await reach.HiddenOwnersAsync(c.Caller, c.Ct));
}

/// <summary>
/// Invites a person by their exact sign-in name. Giving access to a booking list reaches beyond the person. Every try counts against the hourly limit, whether the name exists or not
/// (no oracle for the names of the installation). The limits are instance settings, read before the transaction takes anything.
/// </summary>
[NoTool("access to an account is given and taken by the person on the page")]
public sealed class InviteToShare(ShareConfig config, InviteLimiter limiter, AppAuditStore audit, TimeProvider time) : Service<ShareInvite, ShareDto>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write);

    protected override Error? Validate(ShareInvite input)
    {
        var v = new Validator();
        v.Text("person", input.Person, ShareChecks.MaxName);
        v.OneOf("mode", input.Mode, Narrowing.Modes);
        return v.Error;
    }

    protected override async ValueTask<Result<ShareDto>> Run(Call<ShareInvite> c)
    {
        if (limiter.Try(c.UserId, await config.InvitesPerHourAsync(c.Ct)) is > 0 and var wait) return Error.TooMany(wait);
        var (maxPeople, maxOpen, life) = (await config.MaxPeopleAsync(c.Ct), await config.MaxOpenInvitesAsync(c.Ct), await config.InviteLifeAsync(c.Ct));
        return await SharesLogic.InviteAsync(new TxDb(c.Tx), audit, time.GetUtcNow(), c.UserId, c.In.AccountId, c.In.Person!.Trim(), c.In.Mode!, maxPeople, maxOpen, life, c.Ct);
    }
}

/// <summary>Gives a person the right to change ("Schreiben"): the step that reaches further, so it asks the person again (decision 10). Lowering is <see cref="LowerShare"/> and is free.</summary>
[NoTool("access to an account is given and taken by the person on the page")]
public sealed class RaiseShare(AppAuditStore audit) : Service<ShareRef, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write);

    protected override async ValueTask<Result<None>> Run(Call<ShareRef> c) =>
        await SharesLogic.SetModeAsync(new TxDb(c.Tx), audit, c.UserId, c.In.AccountId, c.In.PersonId, Narrowing.Editor, c.Ct) is { Ok: false } failed ? failed.Error! : new None();
}

/// <summary>Takes the right to change away ("Lesen"): never asks again.</summary>
[Tool]
public sealed class LowerShare(AppAuditStore audit) : Service<ShareRef, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous, GoesOut = true };

    protected override async ValueTask<Result<None>> Run(Call<ShareRef> c) =>
        await SharesLogic.SetModeAsync(new TxDb(c.Tx), audit, c.UserId, c.In.AccountId, c.In.PersonId, Narrowing.Viewer, c.Ct) is { Ok: false } failed ? failed.Error! : new None();
}

/// <summary>The owner takes a share back (or an invitation): from the commit on the person's next request is a 404, and what they made on the account stays the owner's. Never asks again.</summary>
[Tool]
public sealed class RevokeShare(AppAuditStore audit) : Service<ShareRef, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous, GoesOut = true };

    protected override async ValueTask<Result<None>> Run(Call<ShareRef> c) =>
        await SharesLogic.RevokeAsync(new TxDb(c.Tx), audit, c.UserId, c.In.AccountId, c.In.PersonId, c.Ct) is { Ok: false } failed ? failed.Error! : new None();
}

/// <summary>The yes. It carries the mode the person saw; one the owner changed meanwhile is 409 <c>share.changed</c> and the page reads the invitation again.</summary>
[NoTool("access to an account is given and taken by the person on the page")]
public sealed class AcceptShare(ShareConfig config, AppAuditStore audit, TimeProvider time) : Service<ShareAnswer, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write);

    protected override Error? Validate(ShareAnswer input) => ShareChecks.Mode(input.Mode);

    protected override async ValueTask<Result<None>> Run(Call<ShareAnswer> c) =>
        await SharesLogic.AcceptAsync(new TxDb(c.Tx), audit, time.GetUtcNow(), c.UserId, c.In.AccountId, c.In.Mode!, await config.InviteLifeAsync(c.Ct), c.Ct) is { Ok: false } failed ? failed.Error! : new None();
}

/// <summary>No to an invitation, or leaving a share that was accepted: the same row goes. Nothing the person made on the account is taken away.</summary>
[Tool]
public sealed class LeaveShare(AppAuditStore audit) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous, GoesOut = true };

    protected override async ValueTask<Result<None>> Run(Call<ById> c) =>
        await SharesLogic.LeaveAsync(new TxDb(c.Tx), audit, c.UserId, c.In.Id, c.Ct) is { Ok: false } failed ? failed.Error! : new None();
}

/// <summary>The owner's categories as the picker of a shared account (the ones its bookings use with their ancestors, the whole tree for a person who may change). An account that is not shared with the person is "not found"; no account is the person's own list of shared ones.</summary>
[GuestMay(SharedAction.Read)]
[NoTool("what a guest sees of the owner's categories is the page's picker")]
public sealed class ReadSharedCategories : Service<SharedPickQuery, IReadOnlyList<SharedCategoryDto>>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<IReadOnlyList<SharedCategoryDto>>> Run(Call<SharedPickQuery> c)
    {
        var batch = c.Sql.Batch();
        var mode = batch.Add(SharedReadStore.ModeSql, r => r.GetString(0), c.UserId, c.In.AccountId);
        var items = batch.Add(SharedReadStore.CategoriesSql, SharedReadStore.ReadCategory, c.UserId, c.In.AccountId);
        await batch.RunAsync(c.Ct);
        return c.In.AccountId is not null && mode.Items.Count == 0 ? Error.NotFound() : items.Items;
    }
}

/// <summary>The merchants a shared account's bookings name: name, colour, symbol and the version of the picture, never spellings or rules.</summary>
[GuestMay(SharedAction.Read)]
[NoTool("what a guest sees of the owner's merchants is the page's picker")]
public sealed class ReadSharedMerchants : Service<SharedPickQuery, IReadOnlyList<SharedMerchantDto>>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<IReadOnlyList<SharedMerchantDto>>> Run(Call<SharedPickQuery> c)
    {
        var batch = c.Sql.Batch();
        var mode = batch.Add(SharedReadStore.ModeSql, r => r.GetString(0), c.UserId, c.In.AccountId);
        var items = batch.Add(SharedReadStore.MerchantsSql, SharedReadStore.ReadMerchant, c.UserId, c.In.AccountId);
        await batch.RunAsync(c.Ct);
        return c.In.AccountId is not null && mode.Items.Count == 0 ? Error.NotFound() : items.Items;
    }
}
