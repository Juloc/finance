using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using Base.Core;
using Base.Service;
using Finance.Bookings;
using Finance.Categories;
using Finance.Collections;
using Finance.Merchants;
using Finance.Services;
using Finance.Transfers;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

public sealed record IdsBody(Guid[]? Ids);
public sealed record TargetBody(Guid? TargetId, bool? Archive);
public sealed record DirectionBody(string? Direction);
public sealed record DryRunBody(bool? DryRun);
public sealed record TextBody(string? Text);
public sealed record ProposalBody(string? Spelling, bool? Accept);
public sealed record DomainBody(string? Domain);
public sealed record UnlinkBody(Guid? Id);

/// <summary>The addresses of 0.x that M4 (Ordnen) took over, as the services the pages call.</summary>
public sealed partial class ServiceRoutes
{
    private static IEnumerable<string> Ordered() =>
    [
        "GET /api/collections",
        "POST /api/collections",
        "GET /api/collections/{id:guid}",
        "PUT /api/collections/{id:guid}",
        "DELETE /api/collections/{id:guid}",
        "POST /api/collections/{id:guid}/bookings",
        "POST /api/collections/{id:guid}/bookings/remove",
        "GET /api/categories", "POST /api/categories", "PUT /api/categories/{id:guid}", "DELETE /api/categories/{id:guid}", "POST /api/categories/{id:guid}/merge", "POST /api/categories/{id:guid}/move",
        "GET /api/rules", "POST /api/rules", "PUT /api/rules/{id:guid}", "DELETE /api/rules/{id:guid}", "POST /api/rules/{id:guid}/move", "POST /api/rules/preview", "POST /api/rules/reapply",
        "GET /api/bookings/{id:guid}/learn-preview?categoryId",
        "GET /api/merchants?lite", "GET /api/merchants/proposals", "POST /api/merchants", "GET /api/merchants/{id:guid}", "PUT /api/merchants/{id:guid}", "DELETE /api/merchants/{id:guid}",
        "POST /api/merchants/{id:guid}/merge", "POST /api/merchants/{id:guid}/spellings", "DELETE /api/merchants/{id:guid}/spellings?spelling", "POST /api/merchants/{id:guid}/proposals",
        "PUT /api/merchants/{id:guid}/picture", "DELETE /api/merchants/{id:guid}/picture", "POST /api/merchants/{id:guid}/picture/fetch",
        "GET /api/transfers/candidates", "POST /api/transfers/link", "POST /api/transfers/unlink", "POST /api/transfers/detect", "POST /api/transfers/dismiss", "GET /api/transfers/rules", "DELETE /api/transfers/rules/{id:guid}",
    ];

    [GeneratedRegex(@"^/api/(collections|categories|rules|merchants|transfers|bookings)(?:/([0-9a-fA-F-]{36}|candidates|link|unlink|detect|dismiss|rules|preview|reapply|proposals))?(?:/([a-z0-9-]+(?:/[a-z]+)?))?$")]
    private static partial Regex OrderPath();

    private Task<(HttpStatusCode Status, JsonElement Body)>? TryOrder(string cookie, HttpMethod method, string path, System.Collections.Specialized.NameValueCollection query, object? body)
    {
        var m = OrderPath().Match(path);
        if (!m.Success) return null;
        var area = m.Groups[1].Value;
        var id = m.Groups[2].Success && Guid.TryParse(m.Groups[2].Value, out var g) ? g : (Guid?)null;
        var word = m.Groups[2].Success && id is null ? m.Groups[2].Value : "";
        var tail = m.Groups[3].Success ? m.Groups[3].Value : "";
        // an address that ends in an id after a word (<c>transfers/rules/{id}</c>)
        if (id is null && Guid.TryParse(tail, out var last)) (id, tail) = (last, "");
        var b = body is null || body is byte[] ? default : JsonSerializer.SerializeToElement(body, Json);
        T In<T>() => b.ValueKind == JsonValueKind.Undefined ? Activator.CreateInstance<T>() : b.Deserialize<T>(Json)!;
        var key = $"{method.Method} {area}{(word == "" ? "" : "/" + word)}{(id is null ? "" : "/{id}")}{(tail == "" ? "" : "/" + tail)}";
        return key switch
        {
            "GET collections" => Collections(cookie, null, many: true),
            "GET collections/{id}" => Collections(cookie, id, many: false),
            "POST collections" => Call<CreateCollection, CollectionInput, CollectionRow>(cookie, In<CollectionInput>(), x => x),
            "PUT collections/{id}" => Call<UpdateCollection, CollectionUpdate, CollectionRow>(cookie, new(id!.Value, In<CollectionInput>()), x => x),
            "DELETE collections/{id}" => Call<DeleteCollection, ById, None>(cookie, new(id!.Value), null),
            "POST collections/{id}/bookings" => Call<ChangeCollectionMembers, MembersChange, BulkOutcome>(cookie, new(id!.Value, In<IdsBody>().Ids, false), x => x),
            "POST collections/{id}/bookings/remove" => Call<ChangeCollectionMembers, MembersChange, BulkOutcome>(cookie, new(id!.Value, In<IdsBody>().Ids, true), x => x),

            "GET categories" => Categories(cookie),
            "POST categories" => Call<CreateCategory, CategoryInput, Category>(cookie, In<CategoryInput>(), x => x),
            "PUT categories/{id}" => Call<UpdateCategory, CategoryUpdate, Category>(cookie, new(id!.Value, In<CategoryInput>()), x => x),
            "DELETE categories/{id}" => Call<DeleteCategory, ById, None>(cookie, new(id!.Value), null),
            "POST categories/{id}/merge" => Call<MergeCategory, CategoryMerge, None>(cookie, new(id!.Value, In<TargetBody>().TargetId, In<TargetBody>().Archive), null),
            "POST categories/{id}/move" => Call<MoveCategory, CategoryMove, None>(cookie, new(id!.Value, In<DirectionBody>().Direction), null),

            "GET rules" => Call<ReadRules, None, RulesRead>(cookie, default, x => new { items = x.Rules }),
            "POST rules" => Call<CreateRule, RuleInput, RuleRecord>(cookie, In<RuleInput>(), x => x),
            "PUT rules/{id}" => Call<UpdateRule, RuleUpdate, RuleRecord>(cookie, new(id!.Value, In<RuleInput>()), x => x),
            "DELETE rules/{id}" => Call<DeleteRule, ById, None>(cookie, new(id!.Value), null),
            "POST rules/{id}/move" => Call<MoveRule, RuleMove, None>(cookie, new(id!.Value, In<DirectionBody>().Direction), null),
            "POST rules/preview" => Call<PreviewRule, RuleInput, RulePreview>(cookie, In<RuleInput>(), x => x),
            "POST rules/reapply" => Reapply(cookie, In<DryRunBody>().DryRun),
            "GET bookings/{id}/learn-preview" => Call<ReadLearnPreview, LearnQuery, long>(cookie, new(id!.Value, Guid.TryParse(query["categoryId"], out var learnCategory) ? learnCategory : null), n => new { count = n }),

            "GET merchants" => Call<ReadMerchants, MerchantsQuery, MerchantsView>(cookie, new(null, null, 200), v => new { items = query["lite"] == "true" ? v.Rows.Select(r => (object)new { r.Id, r.Name, r.Color, r.Icon, r.PictureVersion }).ToArray() : (object)v.Rows }),
            "GET merchants/proposals" => Call<ReadCommonCounterparties, None, List<Proposal>>(cookie, default, x => new { items = x }),
            "POST merchants" => Call<CreateMerchant, MerchantInput, MerchantDetail>(cookie, In<MerchantInput>(), x => x),
            "GET merchants/{id}" => Merchant(cookie, id!.Value),
            "PUT merchants/{id}" => Call<UpdateMerchant, MerchantUpdate, MerchantDetail>(cookie, new(id!.Value, In<MerchantInput>()), x => x),
            "DELETE merchants/{id}" => Call<DeleteMerchant, ById, None>(cookie, new(id!.Value), null),
            "POST merchants/{id}/merge" => Call<MergeMerchant, MerchantMerge, None>(cookie, new(id!.Value, In<TargetBody>().TargetId), null),
            "POST merchants/{id}/spellings" => Call<AddMerchantSpelling, SpellingInput, MerchantDetail>(cookie, new(id!.Value, In<TextBody>().Text), x => x),
            "DELETE merchants/{id}/spellings" => Call<RemoveMerchantSpelling, SpellingInput, MerchantDetail>(cookie, new(id!.Value, query["spelling"]), x => x),
            "POST merchants/{id}/proposals" => Call<AnswerMerchantProposal, ProposalAnswer, MerchantDetail>(cookie, new(id!.Value, In<ProposalBody>().Spelling, In<ProposalBody>().Accept), x => x),
            "PUT merchants/{id}/picture" => Call<SetMerchantPicture, PictureUpload, PictureFetched>(cookie, new(id!.Value, body as byte[] ?? []), x => new { version = x.Version }),
            "DELETE merchants/{id}/picture" => Call<RemoveMerchantPicture, ById, None>(cookie, new(id!.Value), null),
            "POST merchants/{id}/picture/fetch" => Call<FetchMerchantPicture, PictureFetch, PictureFetched>(cookie, new(id!.Value, In<DomainBody>().Domain), x => new { version = x.Version, host = x.Host }),

            "GET transfers/candidates" => Call<ReadTransferOffers, TransferQuery, TransferOffers>(cookie, new(query["q"], query["after"]), x => new { items = x.Offers, linked = x.Linked, linkedCount = x.LinkedCount, next = x.Next }),
            "POST transfers/link" => Call<LinkTransfer, PairInput, None>(cookie, In<PairInput>(), null),
            "POST transfers/unlink" => Call<UnlinkTransfer, ById, None>(cookie, new(In<UnlinkBody>().Id ?? Guid.Empty), null),
            "POST transfers/detect" => Call<DetectTransfers, DetectInput, DetectSummary>(cookie, In<DetectInput>(), x => x),
            "POST transfers/dismiss" => Call<DismissTransferPair, PairInput, None>(cookie, In<PairInput>(), null),
            "GET transfers/rules" => Call<ReadRules, None, RulesRead>(cookie, default, x => new { items = x.Memory }),
            "DELETE transfers/rules/{id}" => Call<DeleteTransferMemory, ById, None>(cookie, new(id!.Value), null),
            _ => null,
        };
    }

    /// <summary>"Erneut anwenden" as <c>POST /api/rules/reapply</c> answered it: the run is started and waited for (the page shows its progress; a test wants its outcome).</summary>
    private Task<(HttpStatusCode Status, JsonElement Body)> Reapply(string cookie, bool? dryRun) =>
        RunAsync(cookie, async (scope, sp) =>
        {
            var started = await scope.Run(sp.GetRequiredService<StartReapply>(), new ReapplyInput(dryRun), CancellationToken.None);
            if (!started.Ok) return Fail(started.Error!);
            for (var i = 0; i < 3000; i++)
            {
                var view = await scope.Run(sp.GetRequiredService<ReadJob>(), new ById(started.Value), CancellationToken.None);
                if (!view.Ok) return Fail(view.Error!);
                if (view.Value.State == "failed") return Fail(scope.Caller is { } who ? sp.GetRequiredService<Finance.Jobs.JobRegistry>().Failure(who.UserId, started.Value)! : Error.NotFound());
                if (view.Value.State == "done") return (HttpStatusCode.OK, JsonSerializer.SerializeToElement(view.Value.Result, Json));
                await Task.Delay(20);
            }
            return Fail(Error.Conflict("reapply.timeout", "The run did not end."));
        });

    /// <summary>The tree of the categories as <c>GET /api/categories</c> answered: made on the first read (the default set is the person's from then on).</summary>
    private Task<(HttpStatusCode Status, JsonElement Body)> Categories(string cookie) =>
        RunAsync(cookie, async (scope, sp) =>
        {
            var read = await scope.Run(sp.GetRequiredService<ReadCategories>(), default, CancellationToken.None);
            if (read.Ok && !read.Value.Seeded)
            {
                await scope.Run(sp.GetRequiredService<SeedCategories>(), default, CancellationToken.None);
                read = await scope.Run(sp.GetRequiredService<ReadCategories>(), default, CancellationToken.None);
            }
            return read.Ok ? (HttpStatusCode.OK, JsonSerializer.SerializeToElement(new { items = read.Value.Items }, Json)) : Fail(read.Error!);
        });

    /// <summary>One merchant with its spellings and what might belong to it, as <c>GET /api/merchants/{id}</c> answered.</summary>
    private Task<(HttpStatusCode Status, JsonElement Body)> Merchant(string cookie, Guid id) =>
        RunAsync(cookie, async (scope, sp) =>
        {
            var read = await scope.Run(sp.GetRequiredService<ReadMerchant>(), new ById(id), CancellationToken.None);
            if (!read.Ok) return Fail(read.Error!);
            var proposals = await scope.Run(sp.GetRequiredService<ReadMerchantProposals>(), new ById(id), CancellationToken.None);
            return (HttpStatusCode.OK, JsonSerializer.SerializeToElement(read.Value with { Proposals = proposals.Ok ? proposals.Value : [] }, Json));
        });

    /// <summary>The collections with what they come to in the report currency, as <c>GET /api/collections</c> answered: the list, or the one.</summary>
    private Task<(HttpStatusCode Status, JsonElement Body)> Collections(string cookie, Guid? id, bool many) =>
        RunAsync(cookie, async (scope, sp) =>
        {
            var read = await scope.Run(sp.GetRequiredService<ReadCollections>(), new CollectionsQuery(id), CancellationToken.None);
            if (!read.Ok) return Fail(read.Error!);
            var converted = await scope.Run(sp.GetRequiredService<ConvertCollections>(), read.Value, CancellationToken.None);
            var rows = read.Value.Rows.Select(r => r with { Converted = converted.Ok ? converted.Value.GetValueOrDefault(r.Id) : null }).ToList();
            return (HttpStatusCode.OK, JsonSerializer.SerializeToElement(many ? new { items = rows } : (object)rows[0], Json));
        });
}
