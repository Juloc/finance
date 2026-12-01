using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using Base.Core;
using Base.Service;
using Finance.Bookings;
using Finance.Categories;
using Finance.Collections;
using Finance.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

public sealed record IdsBody(Guid[]? Ids);

/// <summary>The addresses of 0.x that M4 (Ordnen) took over, as the services the pages call (docs/MOVE-1.0.md, decision 11).</summary>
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
    ];

    [GeneratedRegex(@"^/api/(collections)(?:/([0-9a-fA-F-]{36}))?(?:/(bookings(?:/remove)?))?$")]
    private static partial Regex OrderPath();

    private Task<(HttpStatusCode Status, JsonElement Body)>? TryOrder(string cookie, HttpMethod method, string path, System.Collections.Specialized.NameValueCollection query, object? body)
    {
        var m = OrderPath().Match(path);
        if (!m.Success) return null;
        var id = m.Groups[2].Success ? Guid.Parse(m.Groups[2].Value) : (Guid?)null;
        var tail = m.Groups[3].Success ? m.Groups[3].Value : "";
        var b = body is null ? default : JsonSerializer.SerializeToElement(body, Json);
        T In<T>() => b.ValueKind == JsonValueKind.Undefined ? Activator.CreateInstance<T>() : b.Deserialize<T>(Json)!;
        var key = $"{method.Method} {m.Groups[1].Value}{(id is null ? "" : "/{id}")}{(tail == "" ? "" : "/" + tail)}";
        return key switch
        {
            "GET collections" => Collections(cookie, null, many: true),
            "GET collections/{id}" => Collections(cookie, id, many: false),
            "POST collections" => Call<CreateCollection, CollectionInput, CollectionRow>(cookie, In<CollectionInput>(), x => x),
            "PUT collections/{id}" => Call<UpdateCollection, CollectionUpdate, CollectionRow>(cookie, new(id!.Value, In<CollectionInput>()), x => x),
            "DELETE collections/{id}" => Call<DeleteCollection, ById, None>(cookie, new(id!.Value), null),
            "POST collections/{id}/bookings" => Call<ChangeCollectionMembers, MembersChange, BulkOutcome>(cookie, new(id!.Value, In<IdsBody>().Ids, false), x => x),
            "POST collections/{id}/bookings/remove" => Call<ChangeCollectionMembers, MembersChange, BulkOutcome>(cookie, new(id!.Value, In<IdsBody>().Ids, true), x => x),
            _ => null,
        };
    }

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
