using Base.Core;
using Base.Service;
using Finance.Categories;
using Finance.Jobs;

namespace Finance.Services;

public sealed record RuleInput(
    bool? IsEnabled, string? MatchField, string? MatchMode, string? Pattern, Guid? MerchantId, string? Iban, string? Direction, decimal? MinAmount, decimal? MaxAmount, string? Mcc,
    Guid? CategoryId, bool? MarkTransfer, bool? Stop)
{
    private const int MaxPattern = 200;

    /// <summary>The rule this describes, or the error that names every wrong field. A preview needs no category and no target; an IBAN is typed in clear only here and checked for its shape.</summary>
    public Error? Check(bool create, bool preview, out RuleFields fields)
    {
        var v = new Validator();
        var field = v.OneOf("matchField", MatchField, CategoryRule.Fields);
        var mode = v.OneOf("matchMode", MatchMode ?? "contains", CategoryRule.Modes);
        var direction = v.OneOf("direction", Direction ?? "any", CategoryRule.Directions);
        var pattern = field is "merchant" or "iban" ? "" : v.OptionalText("pattern", Pattern, MaxPattern);
        if (field == "merchant" != (MerchantId is not null)) v.Fail("merchantId", field == "merchant" ? Validator.Required : Validator.NotValid);
        var iban = Iban is { Length: > 0 } typed ? IbanToken.Normalise(typed) : null;
        if (field == "iban" && iban is null && create) v.Fail("iban", Validator.Required);
        if (iban is not null && (field != "iban" || iban.Length is < 15 or > 34 || !iban.All(char.IsAsciiLetterOrDigit))) v.Fail("iban", Validator.NotValid);
        if (MinAmount is < 0) v.Fail("minAmount", Validator.OutOfRange);
        if (MaxAmount is < 0 || MinAmount > MaxAmount) v.Fail("maxAmount", Validator.OutOfRange);
        var mcc = v.OptionalText("mcc", Mcc, 10);
        if (!preview && CategoryId is null && MarkTransfer != true) v.Fail("categoryId", Validator.Required);
        fields = new(IsEnabled ?? true, field, mode, pattern, MerchantId, iban, direction, MinAmount, MaxAmount, mcc.Length == 0 ? null : mcc, CategoryId, MarkTransfer ?? false, Stop ?? true);
        return v.Error;
    }
}
public sealed record RuleUpdate(Guid Id, RuleInput Fields);
public sealed record RuleEnabled(Guid Id, bool Enabled);
public sealed record RuleMove(Guid Id, string? Direction);
public sealed record ReapplyInput(bool? DryRun);

/// <summary>The rules of the person (their own in the order they apply, then the learned ones), what transfers taught and the merchants the rules name. One trip.</summary>
public sealed class ReadRules : Service<None, RulesRead>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<RulesRead>> Run(Call<None> c) => await RulesLogic.ReadAsync(c.Sql, c.UserId, c.Ct);
}

public sealed class CreateRule(TimeProvider time, IbanToken tokens) : Service<RuleInput, RuleRecord>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write);

    protected override Error? Validate(RuleInput input) => input.Check(create: true, preview: false, out _);

    protected override async ValueTask<Result<RuleRecord>> Run(Call<RuleInput> c)
    {
        c.In.Check(true, false, out var fields);
        return await RulesLogic.CreateAsync(c.Tx, time, tokens, c.UserId, fields, c.Ct);
    }
}

public sealed class UpdateRule(TimeProvider time, IbanToken tokens) : Service<RuleUpdate, RuleRecord>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write);

    protected override Error? Validate(RuleUpdate input) => input.Fields.Check(create: false, preview: false, out _);

    protected override async ValueTask<Result<RuleRecord>> Run(Call<RuleUpdate> c)
    {
        c.In.Fields.Check(false, false, out var fields);
        return await RulesLogic.UpdateAsync(c.Tx, time, tokens, c.UserId, c.In.Id, fields, c.Ct);
    }
}

/// <summary>Switches a rule of the person's own on or off (the switch on the page); the rest of it stays.</summary>
public sealed class SetRuleEnabled(TimeProvider time) : Service<RuleEnabled, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write);

    protected override async ValueTask<Result<None>> Run(Call<RuleEnabled> c) =>
        await RulesLogic.SetEnabledAsync(c.Tx, time, c.UserId, c.In.Id, c.In.Enabled, c.Ct) ? new None() : Error.NotFound();
}

public sealed class DeleteRule : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write);

    protected override async ValueTask<Result<None>> Run(Call<ById> c) => await RulesLogic.DeleteAsync(c.Tx, c.UserId, c.In.Id, c.Ct) ? new None() : Error.NotFound();
}

public sealed class MoveRule : Service<RuleMove, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write);

    protected override Error? Validate(RuleMove input) { var v = new Validator(); v.OneOf("direction", input.Direction, ["up", "down"]); return v.Error; }

    protected override async ValueTask<Result<None>> Run(Call<RuleMove> c)
    {
        var done = await RulesLogic.MoveAsync(c.Tx, c.UserId, c.In.Id, c.In.Direction == "up", c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>"Vergessen": what a confirmed transfer taught is forgotten.</summary>
public sealed class DeleteTransferMemory : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write);

    protected override async ValueTask<Result<None>> Run(Call<ById> c) => await RulesLogic.DeleteMemoryAsync(c.Tx, c.UserId, c.In.Id, c.Ct) ? new None() : Error.NotFound();
}

/// <summary>"Passt auf n von m": the same matching the engine uses, over the person's bookings, with three examples. Streamed row by row on a connection of its own under the person's scan lock (one at a time), so it holds no transaction of the request.</summary>
// Op.Execute: a scan that streams every booking and holds a session lock must not sit inside the request's connection or a transaction (docs/ARCHITECTURE 13.3)
public sealed class PreviewRule(RuleStore rules) : Service<RuleInput, RulePreview>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Read);

    protected override Error? Validate(RuleInput input) => input.Check(create: true, preview: true, out _);

    protected override async ValueTask<Result<RulePreview>> Run(Call<RuleInput> c)
    {
        c.In.Check(true, true, out var fields);
        return await rules.PreviewAsync(c.UserId, fields, c.Ct);
    }
}

/// <summary>
/// "Erneut anwenden": every booking that is not protected is decided again. A dry run only counts; the apply is one transaction per account under that account's lock. The work runs beside the request (<see cref="ReapplyRuns"/>),
/// so the page that asked answers at once and the page it leads to shows the progress; the answer is the id of the run.
/// </summary>
// Op.Execute: it starts work that outlives the request and holds no connection of it; the run itself takes the person's scan lock and works through the accounts one transaction each
public sealed class StartReapply(ReapplyRuns runs) : Service<ReapplyInput, Guid>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write);

    protected override ValueTask<Result<Guid>> Run(Call<ReapplyInput> c) => ValueTask.FromResult<Result<Guid>>(runs.Start(c.UserId, c.In.DryRun ?? true));
}

/// <summary>Where a run is (running with its step, or ended with its outcome); not found for an id that is not the person's.</summary>
// Op.Execute: it reads the memory of this process only (docs/MOVE-1.0.md: the job registry feeds the live part), no database
public sealed class ReadReapply(ReapplyRuns runs) : Service<ById, ReapplyView>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Read);

    protected override ValueTask<Result<ReapplyView>> Run(Call<ById> c) =>
        ValueTask.FromResult<Result<ReapplyView>>(runs.Find(c.UserId, c.In.Id) is { } view ? view : Error.NotFound());
}
