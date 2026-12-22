using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web.Settings;
using Finance.Categories;
using Finance.Merchants;
using Npgsql;

namespace Finance.Services;

public sealed record MerchantInput(string? Name, int? Color, string? Icon, Guid? CategoryId, string[]? Spellings)
{
    private const int MaxName = 100, MaxSpelling = 200;

    public Error? Check(out MerchantFields fields)
    {
        var v = new Validator();
        var name = v.Text("name", Name, MaxName);
        if (Color is { } c && c is < 0 or > 9) v.Fail("color", Validator.OutOfRange);
        if (!string.IsNullOrEmpty(Icon) && !CategoryDefaults.Symbols.Contains(Icon)) v.Fail("icon", Validator.NotValid);
        var spellings = (Spellings ?? []).Select(s => v.Text("spellings", s, MaxSpelling)).ToArray();
        if (spellings.Length > MerchantStore.MaxSpellings) v.Fail("spellings", Validator.OutOfRange);
        fields = new(name, Color, string.IsNullOrEmpty(Icon) ? null : Icon, CategoryId, spellings);
        return v.Error;
    }
}
public sealed record MerchantUpdate(Guid Id, MerchantInput Fields);
public sealed record MerchantMerge(Guid Id, Guid? TargetId);
public sealed record SpellingInput(Guid Id, string? Text);
public sealed record ProposalAnswer(Guid Id, string? Spelling, bool? Accept);
public sealed record PictureUpload(Guid Id, byte[] Bytes);
public sealed record PictureFetch(Guid Id, string? Domain);
public sealed record PictureFetched(string Version, string Host);

/// <summary>A page of merchants by name (search over the names, cursor to the next page).</summary>
[Tool(Main = true)]
public sealed class ReadMerchants : Service<MerchantsQuery, MerchantsView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<MerchantsView>> Run(Call<MerchantsQuery> c) => await MerchantsRead.ListAsync(c.Sql, c.UserId, c.In, c.Ct);
}

/// <summary>One merchant with its spellings (the proposals are <see cref="ReadMerchantProposals"/>: they scan the bookings).</summary>
[Tool]
public sealed class ReadMerchant : Service<ById, MerchantDetail>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<MerchantDetail>> Run(Call<ById> c) => await MerchantsRead.OneAsync(c.Sql, c.UserId, c.In.Id, c.Ct);
}

[NoTool("only feeds the form of a page")]
public sealed class ReadMerchantProposals : Service<ById, IReadOnlyList<Proposal>>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<IReadOnlyList<Proposal>>> Run(Call<ById> c) => await MerchantsRead.ProposalsAsync(c.Sql, c.UserId, c.In.Id, c.Ct);
}

/// <summary>The counterparties that occur most often without a merchant, so a first visit has a start.</summary>
[NoTool("only feeds the form of a page")]
public sealed class ReadCommonCounterparties : Service<None, List<Proposal>>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<List<Proposal>>> Run(Call<None> c) => await MerchantsRead.CommonAsync(c.Sql, c.UserId, c.Ct);
}

// The merchant writes below are Op.Execute: they decide the bookings again through the Assigner, the one engine of categories that the import and the sync share and that runs on a connection and a transaction of its own;
// stopgap (move to base 1.0): M2/M3 (import and sync become Logic) make the Assigner take the call's transaction, and these become Op.Write.

[NoTool("a StoreWrite wrapper is never a tool (AI-1); it needs a Service over the request transaction first")]
public sealed class CreateMerchant(MerchantStore merchants) : StoreWrite<MerchantInput, MerchantDetail>
{
    protected override Error? Validate(MerchantInput input) => input.Check(out _);

    protected override async ValueTask<Result<MerchantDetail>> Write(Call<MerchantInput> c)
    {
        c.In.Check(out var fields);
        return await merchants.CreateAsync(c.UserId, fields, c.Ct);
    }
}

[NoTool("a StoreWrite wrapper is never a tool (AI-1); it needs a Service over the request transaction first")]
public sealed class UpdateMerchant(MerchantStore merchants) : StoreWrite<MerchantUpdate, MerchantDetail>
{
    protected override Error? Validate(MerchantUpdate input) => input.Fields.Check(out _);

    protected override async ValueTask<Result<MerchantDetail>> Write(Call<MerchantUpdate> c)
    {
        c.In.Fields.Check(out var fields);
        return await merchants.UpdateAsync(c.UserId, c.In.Id, fields, c.Ct);
    }
}

[NoTool("a StoreWrite wrapper is never a tool (AI-1); it needs a Service over the request transaction first")]
public sealed class DeleteMerchant(MerchantStore merchants) : StoreWrite<ById, None>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous };

    protected override async ValueTask<Result<None>> Write(Call<ById> c)
    {
        var done = await merchants.DeleteAsync(c.UserId, c.In.Id, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

[NoTool("a StoreWrite wrapper is never a tool (AI-1); it needs a Service over the request transaction first")]
public sealed class MergeMerchant(MerchantStore merchants) : StoreWrite<MerchantMerge, None>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous };

    protected override Error? Validate(MerchantMerge input) { var v = new Validator(); if (input.TargetId is null) v.Fail("targetId", Validator.Required); return v.Error; }

    protected override async ValueTask<Result<None>> Write(Call<MerchantMerge> c)
    {
        var done = await merchants.MergeAsync(c.UserId, c.In.Id, c.In.TargetId!.Value, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

[NoTool("a StoreWrite wrapper is never a tool (AI-1); it needs a Service over the request transaction first")]
public sealed class AddMerchantSpelling(MerchantStore merchants) : StoreWrite<SpellingInput, MerchantDetail>
{
    protected override Error? Validate(SpellingInput input) { var v = new Validator(); v.Text("text", input.Text, 200); return v.Error; }

    protected override async ValueTask<Result<MerchantDetail>> Write(Call<SpellingInput> c)
    {
        var v = new Validator();
        return await merchants.AddSpellingAsync(c.UserId, c.In.Id, v.Text("text", c.In.Text, 200), c.Ct);
    }
}

[NoTool("a StoreWrite wrapper is never a tool (AI-1); it needs a Service over the request transaction first")]
public sealed class RemoveMerchantSpelling(MerchantStore merchants) : StoreWrite<SpellingInput, MerchantDetail>
{
    protected override Error? Validate(SpellingInput input) { var v = new Validator(); v.Text("spelling", input.Text, 200); return v.Error; }

    protected override async ValueTask<Result<MerchantDetail>> Write(Call<SpellingInput> c)
    {
        var v = new Validator();
        return await merchants.RemoveSpellingAsync(c.UserId, c.In.Id, v.Text("spelling", c.In.Text, 200), c.Ct);
    }
}

/// <summary>"Dazunehmen" adds the proposed text as a spelling; "Nein" remembers it so it is not proposed again.</summary>
[NoTool("a StoreWrite wrapper is never a tool (AI-1); it needs a Service over the request transaction first")]
public sealed class AnswerMerchantProposal(MerchantStore merchants) : StoreWrite<ProposalAnswer, MerchantDetail>
{
    protected override Error? Validate(ProposalAnswer input) { var v = new Validator(); v.Text("spelling", input.Spelling, 200); return v.Error; }

    protected override async ValueTask<Result<MerchantDetail>> Write(Call<ProposalAnswer> c)
    {
        var v = new Validator();
        return await merchants.AnswerProposalAsync(c.UserId, c.In.Id, v.Text("spelling", c.In.Spelling, 200), c.In.Accept ?? false, c.Ct);
    }
}

/// <summary>The person's own picture of a merchant (up to 256 KB, a png, jpeg or webp checked by its signature, size and dimensions, never decoded).</summary>
[NoTool("takes a file; the door passes none")]
public sealed class SetMerchantPicture(TimeProvider time) : Service<PictureUpload, PictureFetched>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write);

    protected override Error? Validate(PictureUpload input)
    {
        if (input.Bytes.Length > PictureCheck.MaxBytes) return new Error(ErrorKind.TooLarge, "picture.too_large", "The picture is larger than 256 KB.");
        var (facts, refusal) = PictureCheck.Check(input.Bytes, fetched: false);
        return facts is null ? Error.Invalid(refusal!, "That picture cannot be used.") : null;
    }

    protected override async ValueTask<Result<PictureFetched>> Run(Call<PictureUpload> c)
    {
        var (facts, _) = PictureCheck.Check(c.In.Bytes, fetched: false);
        var set = await PicturesLogic.SetAsync(c.Tx, time, c.UserId, c.In.Id, c.In.Bytes, facts!, "upload", null, c.Ct);
        return set.Ok ? new PictureFetched(set.Value.Version, "") : set.Error!;
    }
}

[Tool]
public sealed class RemoveMerchantPicture(TimeProvider time) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        var done = await PicturesLogic.RemoveAsync(c.Tx, time, c.UserId, c.In.Id, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>
/// "Logo holen": only on a person's action. The person types the website; the app builds the addresses of a fixed list of icon paths, checks every address it would connect to (a public one only), follows no redirect off the site and
/// keeps the first picture that passes the image checks (<see cref="PictureFetcher"/>). An administrator can switch it off for the installation.
/// </summary>
// Op.Execute: a call to another server (up to 20 seconds) must not hold a connection or a transaction of the request; the picture is written in a transaction of its own after the answer is in
[Tool]
public sealed class FetchMerchantPicture(NpgsqlDataSource db, PictureFetcher fetcher, SettingsStore settings, TimeProvider time) : Service<PictureFetch, PictureFetched>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write);

    protected override async ValueTask<Result<PictureFetched>> Run(Call<PictureFetch> c)
    {
        // the merchant must be the person's before anything is sent anywhere
        if (!await db.ScalarAsync<bool>("select exists (select 1 from merchants where user_id = $1 and id = $2)", c.Ct, c.UserId, c.In.Id)) return Error.NotFound();
        // an administrator can switch every call of this kind off (OPS-03)
        if ((await settings.GetInstanceAsync(c.Ct)).TryGetValue(MerchantSettings.LogoFetch, out var on) && on == "false")
            return Error.Conflict("picture.fetch_off", "Fetching logos is switched off on this installation.");
        var fetched = await fetcher.FetchAsync(c.UserId, c.In.Domain, c.Ct);
        if (!fetched.Ok) return fetched.Error!;
        var (bytes, facts, host) = fetched.Value;
        await using var tx = await SqlTx.BeginAsync(db, c.Ct);
        var set = await PicturesLogic.SetAsync(tx, time, c.UserId, c.In.Id, bytes, facts, "fetched", host, c.Ct);
        if (!set.Ok) return set.Error!;
        await tx.CommitAsync(c.Ct);
        c.Wrote();
        return new PictureFetched(set.Value.Version, host);
    }
}
