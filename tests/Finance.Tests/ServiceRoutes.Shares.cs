using System.Collections.Specialized;
using System.Net;
using System.Text.Json;
using Base.Core;
using Base.Service;
using Finance.Services;
using Finance.Shares;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// The addresses of Teilen (M7): what the JSON of 0.x said about inviting, answering, the mode, taking back, and the picker of a guest, as the services the pages of 1.0 call. The guard under it is the framework's (the session, the permission, the step-up the
/// invitation and the raise to "Schreiben" declare), so a call without the proof of the last minutes answers <c>stepup.needed</c> as the endpoint did.
/// </summary>
public sealed partial class ServiceRoutes
{
    public static readonly string[] ShareAddresses =
    [
        "GET /api/accounts/{id:guid}/shares", "POST /api/accounts/{id:guid}/shares", "PUT /api/accounts/{id:guid}/shares/{personId:guid}", "DELETE /api/accounts/{id:guid}/shares/{personId:guid}",
        "GET /api/shares", "GET /api/shares/incoming", "GET /api/shares/categories?accountId", "GET /api/shares/merchants?accountId", "POST /api/shares/{accountId:guid}/accept", "DELETE /api/shares/{accountId:guid}/mine",
    ];

    private sealed record ShareInviteBody(string? Person, string? Mode);
    private sealed record ShareModeBody(string? Mode);

    private Task<(HttpStatusCode Status, JsonElement Body)>? TryShares(string cookie, HttpMethod method, string path, NameValueCollection query, JsonElement b)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts[0] != "api" || (parts[1] != "shares" && parts[1] != "accounts")) return null;
        T In<T>() => b.ValueKind == JsonValueKind.Undefined ? Activator.CreateInstance<T>() : b.Deserialize<T>(Json)!;
        static Guid? G(string s) => Guid.TryParse(s, out var g) ? g : null;
        var m = method.Method;
        if (parts[1] == "accounts")
        {
            if (parts.Length is not (4 or 5) || parts[3] != "shares" || G(parts[2]) is not { } account) return null;
            if (parts.Length == 4)
                return m switch
                {
                    "GET" => Call<ReadAccountShares, ById, IReadOnlyList<ShareDto>>(cookie, new(account), items => new { items }),
                    "POST" => Call<InviteToShare, ShareInvite, ShareDto>(cookie, new(account, In<ShareInviteBody>().Person, In<ShareInviteBody>().Mode), s => s),
                    _ => null,
                };
            if (G(parts[4]) is not { } person) return null;
            return m switch
            {
                "PUT" => In<ShareModeBody>().Mode switch
                {
                    Narrowing.Editor => Call<RaiseShare, ShareRef, None>(cookie, new(account, person), null),
                    Narrowing.Viewer => Call<LowerShare, ShareRef, None>(cookie, new(account, person), null),
                    _ => Task.FromResult(Fail(Error.Invalid("invalid", "Some fields are not valid.") with { Fields = new Dictionary<string, string> { ["mode"] = Validator.NotValid } })),
                },
                "DELETE" => Call<RevokeShare, ShareRef, None>(cookie, new(account, person), null),
                _ => null,
            };
        }
        return (parts.Length, m) switch
        {
            (2, "GET") => RunAsync(cookie, async (scope, sp) =>
            {
                var read = await scope.Run(sp.GetRequiredService<ReadShares>(), new None(), CancellationToken.None);
                return read.Ok ? (HttpStatusCode.OK, JsonSerializer.SerializeToElement(new { given = read.Value.Given, received = read.Value.Received }, Json)) : Fail(read.Error!);
            }),
            (3, "GET") when parts[2] == "incoming" => Call<ReadInvitations, None, IReadOnlyList<InvitationDto>>(cookie, new(), items => new { items }),
            (3, "GET") when parts[2] == "categories" => Call<ReadSharedCategories, SharedPickQuery, IReadOnlyList<SharedCategoryDto>>(cookie, new(G(query["accountId"] ?? "")), items => new { items }),
            (3, "GET") when parts[2] == "merchants" => Call<ReadSharedMerchants, SharedPickQuery, IReadOnlyList<SharedMerchantDto>>(cookie, new(G(query["accountId"] ?? "")), items => new { items }),
            (4, "POST") when parts[3] == "accept" && G(parts[2]) is { } accepted => Call<AcceptShare, ShareAnswer, None>(cookie, new(accepted, In<ShareModeBody>().Mode), null),
            (4, "DELETE") when parts[3] == "mine" && G(parts[2]) is { } left => Call<LeaveShare, ById, None>(cookie, new(left), null),
            _ => null,
        };
    }
}
