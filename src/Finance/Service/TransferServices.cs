using Finance.Logic;
using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Accounts;
using Finance.Audit;
using Finance.Bookings;
using Finance.Transfers;
using Npgsql;

namespace Finance.Services;

public sealed record PairInput(Guid? FirstId, Guid? SecondId)
{
    public Error? Check()
    {
        var v = new Validator();
        if (FirstId is null) v.Fail("firstId", Validator.Required);
        if (SecondId is null) v.Fail("secondId", Validator.Required);
        return v.Error;
    }
}
public sealed record DetectInput(bool? Apply);

/// <summary>The pairs of bookings the app thinks are transfers between the person's own accounts but is not sure of, sure ones first, each with both legs. Two trips.</summary>
[Tool]
public sealed class ReadTransferOffers : Service<TransferQuery, TransferOffers>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override async ValueTask<Result<TransferOffers>> Run(Call<TransferQuery> c) =>
        await TransfersLogic.OffersAsync(c.Sql, c.UserId, c.Ct, c.In);
}

/// <summary>The bookings of the other accounts that could be the other leg of this one, the best first, and why there is none.</summary>
[Tool]
public sealed class ReadTransferMatches : Service<ById, TransferMatches>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override async ValueTask<Result<TransferMatches>> Run(Call<ById> c) => await TransfersLogic.MatchesAsync(c.Sql, c.UserId, c.In.Id, c.Ct);
}

/// <summary>"Verknüpfen": the person says these two bookings are the two legs of one transfer.</summary>
[Tool]
public sealed class LinkTransfer(TimeProvider time) : Service<PairInput, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(PairInput input) => input.Check();

    protected override async ValueTask<Result<None>> Run(Call<PairInput> c)
    {
        await PayLaterStore.LockAsync(new TxDb(c.Tx), c.UserId, c.Ct);
        var done = await TransfersLogic.LinkAsync(c.Tx, time, c.UserId, c.In.FirstId!.Value, c.In.SecondId!.Value, "manual", c.Ct);
        if (!done.Ok) return done.Error!;
        await PayLaterStore.ApplyAsync(c.Tx, time, c.UserId, c.Ct);
        return new None();
    }
}

/// <summary>Takes a transfer apart (either leg names it); the two are not linked by themselves again.</summary>
[Tool]
public sealed class UnlinkTransfer(TimeProvider time) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        await PayLaterStore.LockAsync(new TxDb(c.Tx), c.UserId, c.Ct);
        var legs = await c.Tx.QueryAsync("select b.id from bookings a join bookings b on b.user_id = a.user_id and b.transfer_id = a.transfer_id where a.user_id = $1 and a.id = $2 order by 1", r => r.GetGuid(0), c.Ct, c.UserId, c.In.Id);
        var done = await TransfersLogic.UnlinkAsync(c.Tx, time, c.UserId, c.In.Id, c.Ct);
        if (!done.Ok) return done.Error!;
        await TransfersLogic.ForgetAnswersAsync(c.Tx, c.UserId, [.. legs, c.In.Id], c.Ct);
        // the person's "no" holds: without it the next look would link the two again
        if (legs.Count == 2) await TransfersLogic.DismissAsync(c.Tx, time, c.UserId, legs[0], legs[1], c.Ct);
        await PayLaterStore.ApplyAsync(c.Tx, time, c.UserId, c.Ct);
        return new None();
    }
}

/// <summary>"Keine Umbuchung" (ARCHITECTURE 16.11): the pair is never offered again and never counted by the hint. A person with a share cannot say it (the owner's own work).</summary>
[Tool]
public sealed class DismissTransferPair(TimeProvider time) : Service<PairInput, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(PairInput input) => input.Check();

    protected override async ValueTask<Result<None>> Run(Call<PairInput> c)
    {
        var done = await TransfersLogic.DismissAsync(c.Tx, time, c.UserId, c.In.FirstId!.Value, c.In.SecondId!.Value, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>"Rückgängig" right after "Umbuchung": apart again, and what the link taught goes with it.</summary>
[NoTool("the undo of the message after linking; the tool takes a transfer apart: UnlinkTransfer")]
public sealed class UndoLinkTransfer(TimeProvider time) : Service<PairInput, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(PairInput input) => input.Check();

    protected override async ValueTask<Result<None>> Run(Call<PairInput> c)
    {
        await PayLaterStore.LockAsync(new TxDb(c.Tx), c.UserId, c.Ct);
        var done = await TransfersLogic.UndoLinkAsync(c.Tx, time, c.UserId, c.In.FirstId!.Value, c.In.SecondId!.Value, c.Ct);
        if (!done.Ok) return done.Error!;
        await PayLaterStore.ApplyAsync(c.Tx, time, c.UserId, c.Ct);
        return new None();
    }
}

/// <summary>"Rückgängig" of "Keine Umbuchung": the pair may be offered again.</summary>
[NoTool("the undo of the message after \"Keine Umbuchung\"")]
public sealed class OfferTransferPairAgain : Service<PairInput, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(PairInput input) => input.Check();

    protected override async ValueTask<Result<None>> Run(Call<PairInput> c)
    {
        var done = await TransfersLogic.OfferAgainAsync(c.Tx, c.UserId, c.In.FirstId!.Value, c.In.SecondId!.Value, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>Looks again for transfers after, for instance, an account got its reference: the preview says how many pairs would link, the apply links them.</summary>
// Op.Execute: it reads every candidate on a connection of its own and links the sure pairs one transaction each under their accounts' locks (the same flow the import and the sync run after their writes)
[Tool]
public sealed class DetectTransfers(TransferService transfers) : Service<DetectInput, DetectSummary>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<DetectSummary>> Run(Call<DetectInput> c)
    {
        var (summary, _) = await transfers.DetectAsync(c.UserId, null, c.In.Apply ?? false, c.Ct);
        if (summary.Linked > 0) c.Wrote();
        return summary;
    }
}

/// <summary>
/// "Ist eine Umbuchung" / "Konto nicht hier geführt" on one booking (<see cref="TransfersLogic.MarkAsync"/>). A partner may already be there: after the commit it is looked for, outside the account's lock; so the service commits its own
/// transaction first.
/// </summary>
// Op.Execute: the look for a partner must come after the commit (it links in transactions of its own, which would wait for this one's row locks), so the service owns its transaction
[Tool]
public sealed class MarkTransfer(NpgsqlDataSource db, TimeProvider time, TransferService transfers) : Service<TransferChange, None>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<TransferChange> c)
    {
        var mark = c.In.Mark ?? true;
        await using (var tx = await SqlTx.BeginAsync(db, c.Ct))
        {
            var done = await TransfersLogic.MarkAsync(tx, time, c.UserId, c.In.Id, mark, c.In.TargetAccountId, c.Ct);
            if (!done.Ok) return done.Error!;
            await tx.CommitAsync(c.Ct);
        }
        c.Wrote();
        if (mark && c.In.TargetAccountId is { } other) await transfers.DetectAfterAsync(c.UserId, [other]);
        // a mark, or its end, changes which purchase is paid
        else await transfers.PayLaterAsync(c.UserId, c.Ct);
        return new None();
    }
}

/// <summary>Makes a positive booking the refund of an outgoing one, or lets it go (no original).</summary>
[Tool]
public sealed class SetRefundOf(TimeProvider time) : Service<RefundChange, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<RefundChange> c)
    {
        var done = await RefundsLogic.LinkAsync(c.Tx, time, c.UserId, c.In.Id, c.In.OriginalId, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>The outgoing bookings a refund might refund, the best guesses first.</summary>
[Tool]
public sealed class ReadRefundCandidates : Service<ById, List<RefundCandidate>>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override async ValueTask<Result<List<RefundCandidate>>> Run(Call<ById> c) => await RefundsLogic.CandidatesAsync(c.Sql, c.UserId, c.In.Id, c.Ct);
}

/// <summary>"Nicht diese Ausgabe": the original is not offered for this refund again.</summary>
[Tool]
public sealed class DismissRefundCandidate : Service<RefundChange, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(RefundChange input) { var v = new Validator(); if (input.OriginalId is null) v.Fail("originalId", Validator.Required); return v.Error; }

    protected override async ValueTask<Result<None>> Run(Call<RefundChange> c)
    {
        var done = await RefundsLogic.DismissAsync(c.Tx, c.UserId, c.In.Id, c.In.OriginalId!.Value, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>"Alle zurücknehmen": takes back exactly the number the person was shown, in portions; a conflict when the number has changed.</summary>
[NoTool("the key of the page after its question; the tool takes one transfer apart: UnlinkTransfer")]
public sealed class TakeBackTransferRun(NpgsqlDataSource db, TimeProvider time, TransferService transfers) : Service<RunCount, None>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<RunCount> c)
    {
        var there = (await db.QueryAsync(TransfersLogic.RunCountSql, r => r.GetInt64(0), c.Ct, c.UserId))[0];
        if (there != c.In.Count) return Error.Conflict("transfer.run_changed", "The number of linked transfers has changed.");
        while (true)
        {
            await using var tx = await SqlTx.BeginAsync(db, c.Ct);
            if (await TransfersLogic.TakeBackRunAsync(tx, time, c.UserId, c.Ct) == 0) break;
            await tx.CommitAsync(c.Ct);
            c.Wrote();
        }
        await transfers.PayLaterAsync(c.UserId, c.Ct);
        return new None();
    }
}

public sealed record RunCount(long Count);

public sealed record GroupAnswer(Guid Id, bool Yes, long Count, string? Card, Guid? AccountId, Guid? Only);

public sealed record Answered(Guid Answer);

/// <summary>One answer to equal questions: exactly the number the person was shown, or one of them.</summary>
[NoTool("the keys of the page; the tools answer one pair or booking at a time: LinkTransfer, DismissTransferPair, MarkTransfer")]
public sealed class AnswerTransferQuestion(TimeProvider time) : Service<GroupAnswer, Answered>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<Answered>> Run(Call<GroupAnswer> c)
    {
        // the database keeps microseconds: the moment must read back as it was written
        var ticks = time.GetUtcNow().UtcTicks;
        var now = new DateTimeOffset(ticks - ticks % 10, TimeSpan.Zero);
        var answer = Ids.New();
        await PayLaterStore.LockAsync(new TxDb(c.Tx), c.UserId, c.Ct);
        var open = await TransferService.GroupsAsync(new TxDb(c.Tx), c.UserId, c.Ct);
        var done = await TransfersLogic.AnswerAsync(c.Tx, open, answer, now, c.UserId, c.In.Id, c.In.Yes, c.In.Count, c.In.Card, c.In.AccountId, c.In.Only, c.Ct);
        if (!done.Ok) return done.Error!;
        await PayLaterStore.ApplyAsync(c.Tx, time, c.UserId, c.Ct);
        return new Answered(answer);
    }
}

/// <summary>"Rückgängig" of an answer, the whole of it.</summary>
[NoTool("the undo of the message after an answer on the page")]
public sealed class UndoTransferAnswer(TimeProvider time) : Service<Answered, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<Answered> c)
    {
        await PayLaterStore.LockAsync(new TxDb(c.Tx), c.UserId, c.Ct);
        var done = await TransfersLogic.UndoAnswerAsync(c.Tx, time, c.UserId, c.In.Answer, c.Ct);
        if (!done.Ok) return done.Error!;
        await PayLaterStore.ApplyAsync(c.Tx, time, c.UserId, c.Ct);
        return new None();
    }
}
