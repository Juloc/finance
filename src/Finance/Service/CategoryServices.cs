using Base.Core;
using Base.Service;
using Finance.Categories;

namespace Finance.Services;

public sealed record CategoryInput(string? Name, Guid? ParentId, int? Color, string? Icon, bool? Archived = null)
{
    private const int MaxName = 100;

    /// <summary>The fields this describes, or the error that names every wrong one.</summary>
    public Error? Check(out CategoryFields fields)
    {
        var v = new Validator();
        var name = v.Text("name", Name, MaxName);
        if (Color is { } c && c is < 0 or > 9) v.Fail("color", Validator.OutOfRange);
        if (!string.IsNullOrEmpty(Icon) && !CategoryDefaults.Symbols.Contains(Icon)) v.Fail("icon", Validator.NotValid);
        fields = new(name, ParentId, Color, string.IsNullOrEmpty(Icon) ? null : Icon);
        return v.Error;
    }
}
public sealed record CategoryUpdate(Guid Id, CategoryInput Fields);
public sealed record CategoryMerge(Guid Id, Guid? TargetId, bool? Archive);
public sealed record CategoryMove(Guid Id, string? Direction);
public sealed record CategoriesMerge(Guid[]? Ids);
public sealed record CategoriesMerged(int Count);
public sealed record LearnQuery(Guid Id, Guid? CategoryId);

/// <summary>The category tree with the bookings and rules each holds, and whether the default set exists yet. One trip.</summary>
[Tool(Main = true)]
public sealed class ReadCategories : Service<None, CategoriesRead>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<CategoriesRead>> Run(Call<None> c) => await CategoriesLogic.ReadAsync(c.Sql, c.UserId, c.Ct);
}

/// <summary>Makes the person's default categories once (a person who has them already costs nothing but the marker's check).</summary>
[Tool]
public sealed class SeedCategories(TimeProvider time) : Service<None, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<None> c)
    {
        await CategoriesLogic.SeedAsync(c.Tx, time, c.UserId, c.Ct);
        return new None();
    }
}

[Tool]
public sealed class CreateCategory(TimeProvider time) : Service<CategoryInput, Category>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(CategoryInput input) => input.Check(out _);

    protected override async ValueTask<Result<Category>> Run(Call<CategoryInput> c)
    {
        c.In.Check(out var fields);
        // a category made before the default set exists would be the first one: the set comes first
        await CategoriesLogic.SeedAsync(c.Tx, time, c.UserId, c.Ct);
        return await CategoriesLogic.CreateAsync(c.Tx, time, c.UserId, fields, c.Ct);
    }
}

[Tool]
public sealed class UpdateCategory(TimeProvider time) : Service<CategoryUpdate, Category>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(CategoryUpdate input)
    {
        if (input.Fields.ParentId == input.Id) { var v = new Validator(); v.Fail("parentId", "category.cycle"); return v.Error; }
        return input.Fields.Check(out _);
    }

    protected override async ValueTask<Result<Category>> Run(Call<CategoryUpdate> c)
    {
        c.In.Fields.Check(out var fields);
        return await CategoriesLogic.UpdateAsync(c.Tx, time, c.UserId, c.In.Id, fields, c.In.Fields.Archived, c.Ct);
    }
}

/// <summary>Deletes a category nothing uses; otherwise <c>category.in_use</c> says what does.</summary>
[Tool]
public sealed class DeleteCategory(TimeProvider time) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        var done = await CategoriesLogic.DeleteAsync(c.Tx, time, c.UserId, c.In.Id, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>Everything of a category goes to another one (bookings, split lines, rules, budgets, contracts, children); the first is archived or deleted.</summary>
[Tool]
public sealed class MergeCategory(TimeProvider time) : Service<CategoryMerge, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override Error? Validate(CategoryMerge input)
    {
        if (input.TargetId is not null) return null;
        var v = new Validator();
        v.Fail("targetId", Validator.Required);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<CategoryMerge> c)
    {
        var done = await CategoriesLogic.MergeAsync(c.Tx, time, c.UserId, c.In.Id, c.In.TargetId!.Value, c.In.Archive ?? false, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

[Tool]
public sealed class MoveCategory : Service<CategoryMove, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(CategoryMove input) { var v = new Validator(); v.OneOf("direction", input.Direction, ["up", "down"]); return v.Error; }

    protected override async ValueTask<Result<None>> Run(Call<CategoryMove> c)
    {
        var done = await CategoriesLogic.MoveAsync(c.Tx, c.UserId, c.In.Id, c.In.Direction == "up", c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>How many other bookings "Immer so zuordnen" would give this category: those that are not protected and have the same merchant (else counterparty) and direction.</summary>
[Tool]
public sealed class ReadLearnPreview : Service<LearnQuery, long>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override Error? Validate(LearnQuery input) { var v = new Validator(); if (input.CategoryId is null) v.Fail("categoryId", Validator.Required); return v.Error; }

    protected override async ValueTask<Result<long>> Run(Call<LearnQuery> c)
    {
        var batch = c.Sql.Batch();
        var find = batch.Add("select merchant_id, counterparty_norm, amount from bookings where user_id = $1 and id = $2",
            r => (Merchant: r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), Norm: r.GetString(1), Amount: r.GetDecimal(2)), c.UserId, c.In.Id);
        // the count asks for the same row's facts in the same statement, so the preview is one trip
        var count = batch.Add(
            """
            select count(*) from bookings o, bookings me
            where me.user_id = $1 and me.id = $2 and me.amount <> 0 and (me.merchant_id is not null or me.counterparty_norm <> '')
              and o.user_id = $1 and o.id <> $2 and coalesce(o.category_source, '') not in ('manual', 'import') and o.category_id is distinct from $3
              and ((me.merchant_id is not null and o.merchant_id = me.merchant_id) or (me.merchant_id is null and o.counterparty_norm = me.counterparty_norm)) and (o.amount > 0) = (me.amount > 0)
            """, r => r.GetInt64(0), c.UserId, c.In.Id, c.In.CategoryId);
        await batch.RunAsync(c.Ct);
        return find.Items.Count == 0 ? Error.NotFound() : count.Items[0];
    }
}

/// <summary>The categories a file import made that the catalogue has already, each with the one it would go into (FileCategoryMap); nothing is changed.</summary>
[NoTool("the person tidies on the page; the notice and the start hint read the count")]
public sealed class ReadCategoryTidy : Service<None, IReadOnlyList<TidyProposal>>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<IReadOnlyList<TidyProposal>>> Run(Call<None> c) => await CategoriesLogic.TidyAsync(c.Sql, c.UserId, c.Ct);
}

/// <summary>Merges the ticked proposals of <see cref="ReadCategoryTidy"/> into their catalogue categories, all in one transaction; the sources are deleted.</summary>
[Tool]
public sealed class MergeCategories(TimeProvider time) : Service<CategoriesMerge, CategoriesMerged>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override Error? Validate(CategoriesMerge input)
    {
        if (input.Ids is { Length: > 0 and <= CategoryStore.MaxCategories }) return null;
        var v = new Validator();
        v.Fail("ids", Validator.Required);
        return v.Error;
    }

    protected override async ValueTask<Result<CategoriesMerged>> Run(Call<CategoriesMerge> c)
    {
        var done = await CategoriesLogic.MergeProposalsAsync(c.Tx, time, c.UserId, c.In.Ids!, c.Ct);
        return done.Ok ? new CategoriesMerged(done.Value) : done.Error!;
    }
}

/// <summary>Which category a file made (the source of a proposal of the tidy) stays beside the one of the catalogue.</summary>
public sealed record CategoriesKeep(Guid SourceId);

/// <summary>The key of the answer, which UndoHint takes back.</summary>
public sealed record CategoriesKept(string Key);

/// <summary>"Beide behalten": the question about this pair stays away. The pair is the one the server proposes, never one the request names; the answer is kept with the other answers to hints.</summary>
[NoTool("the person answers on the page")]
public sealed class KeepCategories(TimeProvider time) : Service<CategoriesKeep, CategoriesKept>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<CategoriesKept>> Run(Call<CategoriesKeep> c)
    {
        var db = new Finance.Logic.TxDb(c.Tx);
        await Finance.Accounts.PersonLock.TakeAsync(db, c.UserId, c.Ct);
        if ((await CategoriesLogic.TidyAsync(c.Tx, c.UserId, c.Ct)).FirstOrDefault(p => p.SourceId == c.In.SourceId) is not { } pair) return Error.NotFound();
        await db.ExecAsync("insert into hint_answers (user_id, key, answer, answered_at) values ($1, $2, $3, $4) on conflict (user_id, key) do update set answer = excluded.answer, answered_at = excluded.answered_at",
            c.Ct, c.UserId, pair.Apart, Finance.Hints.HintStore.Ignored, time.GetUtcNow());
        await db.ExecAsync("delete from hint_answers where user_id = $1 and key in (select key from hint_answers where user_id = $1 order by answered_at desc, key offset $2)", c.Ct, c.UserId, Finance.Hints.HintStore.MaxAnswers);
        return new CategoriesKept(pair.Apart);
    }
}
