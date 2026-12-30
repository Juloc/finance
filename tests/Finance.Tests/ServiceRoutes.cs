using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using Base.Core;
using Base.Service;
using Finance.Accounts;
using Finance.Bookings;
using Finance.Categories;
using Finance.Services;
using Microsoft.AspNetCore.Http;
using Finance.Shares;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// What the JSON addresses of Konten and Buchungen were in 0.x, as the services the pages of 1.0 call (docs/MOVE-1.0.md, decision 11): a test host calls the same service as a person with the same session, and the answer has the shape the
/// test was written against. Nothing is weaker than before: the guard of a service (the session, the permission, the check of the input) is the one of the framework, and the rules under it are the ones the endpoints had.
/// Null when the address is none of these.
/// </summary>
/// <summary>The bodies of the two addresses of 0.x that the services of the pages took over.</summary>
public sealed record SetCategoryBody(Guid? CategoryId, bool? Learn, DateTimeOffset? UpdatedAt);
public sealed record BulkBody(Guid[]? Ids, string? Action, Guid? CategoryId, Guid? CollectionId, string? Note = null);

public sealed partial class ServiceRoutes(IServiceProvider services)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    /// <summary>
    /// The addresses of 0.x that these services took over (the 25 of M1 in docs/MOVE-1.0-REPORT.md), in the form <c>IsolationTests</c> lists every address in: <see cref="Try"/> answers each of them, and
    /// <c>Every_endpoint_of_the_app_is_covered</c> holds this list and the routes still mapped to the one list of what the tests probe.
    /// </summary>
    private static readonly string[] Moved1 =
    [
        "GET /api/groups?limit&cursor",
        "POST /api/groups",
        "PUT /api/groups/{id:guid}",
        "DELETE /api/groups/{id:guid}",
        "GET /api/accounts?limit&cursor",
        "GET /api/accounts/totals?currency",
        "POST /api/accounts",
        "PUT /api/accounts/{id:guid}",
        "POST /api/accounts/{id:guid}/hide",
        "POST /api/accounts/{id:guid}/show",
        "POST /api/accounts/{id:guid}/count",
        "POST /api/accounts/{id:guid}/uncount",
        "DELETE /api/accounts/{id:guid}",
        "POST /api/accounts/{id:guid}/balances",
        "GET /api/balances/day-ends?accountId&currency&days",
        "GET /api/bookings?accountId&q&direction&from&to&categoryIds&merchantId&collectionId&contractId&unconfirmed&transfers&past&counted&uncategorised&accountIds&notSavings&min&max&limit&cursor",
        "POST /api/bookings",
        "PUT /api/bookings/{id:guid}",
        "DELETE /api/bookings/{id:guid}",
        "GET /api/bookings/{id:guid}",
        "PUT /api/bookings/{id:guid}/lines",
        "PUT /api/bookings/{id:guid}/note",
        "PUT /api/bookings/{id:guid}/collections",
        "PUT /api/bookings/{id:guid}/transfer",
        "PUT /api/bookings/{id:guid}/refund-of",
        "GET /api/bookings/{id:guid}/refund-candidates",
        "POST /api/bookings/{id:guid}/refund-candidates/dismiss",
        "PUT /api/bookings/{id:guid}/category",
        "POST /api/bookings/bulk",
        .. BankAddresses,
    ];

    public static string[] Addresses => [.. Moved1, .. ImportAddresses, .. Ordered()];

    [GeneratedRegex(@"^/api/(groups|accounts|bookings)(?:/([0-9a-fA-F-]{36}))?(?:/([a-z-]+(?:/[a-z]+)?))?$")]
    private static partial Regex Path();

    public Task<(HttpStatusCode Status, JsonElement Body)>? Try(string cookie, HttpMethod method, string url, object? body)
    {
        var q = url.IndexOf('?');
        var path = q < 0 ? url : url[..q];
        var query = HttpUtility.ParseQueryString(q < 0 ? "" : url[(q + 1)..]);
        if (TryOrder(cookie, method, path, query, body) is { } ordered) return ordered;
        if (path == "/api/balances/day-ends") return RunAsync(cookie, (scope, _) => DayEndsAsync(scope, query));
        if (TryM2(cookie, method, path, query, body) is { } m2) return m2;
        if (BankTry(cookie, method, path, query, body is null ? default : JsonSerializer.SerializeToElement(body, Json)) is { } bank) return bank;
        if (TryPlan(cookie, method, path, query, body is null ? default : JsonSerializer.SerializeToElement(body, Json)) is { } planned) return planned;
        if (TryShares(cookie, method, path, query, body is null ? default : JsonSerializer.SerializeToElement(body, Json)) is { } shared) return shared;
        if (TryStart(cookie, method, path, query, body is null ? default : JsonSerializer.SerializeToElement(body, Json)) is { } started) return started;
        if (TryWealth(cookie, method, path, query, body is null ? default : JsonSerializer.SerializeToElement(body, Json)) is { } wealth) return wealth;
        if (TryAnalysis(cookie, method, path, query) is { } analysis) return analysis;
        if (TryTax(cookie, method, path, query, body is null ? default : JsonSerializer.SerializeToElement(body, Json)) is { } tax) return tax;
        if (TryDepot(cookie, method, path, query, body is null ? default : JsonSerializer.SerializeToElement(body, Json)) is { } depot) return depot;
        var m = Path().Match(path);
        if (!m.Success) return null;
        var id = m.Groups[2].Success ? Guid.Parse(m.Groups[2].Value) : (Guid?)null;
        var tail = m.Groups[3].Success ? m.Groups[3].Value : "";
        var b = body is null ? default : JsonSerializer.SerializeToElement(body, Json);
        T In<T>() => b.ValueKind == JsonValueKind.Undefined ? Activator.CreateInstance<T>() : b.Deserialize<T>(Json)!;
        var key = $"{method.Method} {m.Groups[1].Value}{(id is null ? "" : "/{id}")}{(tail == "" ? "" : "/" + tail)}";
        return key switch
        {
            "GET groups" => Call<ReadAccounts, AccountsQuery, AccountsView>(cookie, new(null, 1), v => new { items = v.Groups, next = (string?)null }),
            "POST groups" => Call<CreateGroup, GroupRequest, AccountGroup>(cookie, In<GroupRequest>(), g => g),
            "PUT groups/{id}" => Call<RenameGroup, GroupRename, AccountGroup>(cookie, new(id!.Value, In<GroupRequest>().Name), g => g),
            "DELETE groups/{id}" => Call<DeleteGroup, ById, None>(cookie, new(id!.Value), null),
            "GET accounts" => Call<ReadAccounts, AccountsQuery, AccountsView>(cookie, new(query["cursor"], int.TryParse(query["limit"], out var accountLimit) ? accountLimit : null), v => new { items = v.Accounts, next = v.Next, shared = v.Shared }),
            "GET accounts/totals" => RunAsync(cookie, async (scope, sp) =>
            {
                var currency = query["currency"];
                if (currency is not null && (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper))) return Fail(Error.Invalid("invalid", "Some fields are not valid.") with { Fields = new Dictionary<string, string> { ["currency"] = Validator.NotValid } });
                if (scope.Caller is not { } caller) return Fail(Error.Unauthorized());
                return (HttpStatusCode.OK, JsonSerializer.SerializeToElement(await sp.GetRequiredService<AccountTotals>().ForAsync(caller.UserId, currency, CancellationToken.None), Json));
            }),
            "POST accounts" => Call<CreateAccount, AccountRequest, AccountDto>(cookie, In<AccountRequest>(), a => a),
            "PUT accounts/{id}" => ChangeAccountAsync(cookie, new(id!.Value, In<AccountRequest>())),
            "POST accounts/{id}/hide" => Call<SetAccountActive, AccountActive, AccountDto>(cookie, new(id!.Value, false), a => a),
            "POST accounts/{id}/show" => Call<SetAccountActive, AccountActive, AccountDto>(cookie, new(id!.Value, true), a => a),
            "POST accounts/{id}/count" => Call<SetAccountInSum, AccountInSum, AccountDto>(cookie, new(id!.Value, true), a => a),
            "POST accounts/{id}/uncount" => Call<SetAccountInSum, AccountInSum, AccountDto>(cookie, new(id!.Value, false), a => a),
            "DELETE accounts/{id}" => Call<DeleteAccount, ById, None>(cookie, new(id!.Value), null),
            "POST accounts/{id}/balances" => Call<AddBalance, BalanceEntry, BalanceDto>(cookie, new(id!.Value, In<BalanceRequest>()), x => x),
            "GET bookings" => Call<ReadBookings, BookingsQuery, BookingsView>(cookie, ListQuery(query), v => new { items = v.Rows, next = v.Older, newer = v.Newer, ahead = v.Ahead }),
            "POST bookings" => Call<CreateBooking, BookingRequest, BookingDto>(cookie, In<BookingRequest>(), x => x),
            "PUT bookings/{id}" => Call<UpdateBooking, BookingChange, BookingDto>(cookie, new(id!.Value, In<BookingUpdateRequest>().Note, In<BookingUpdateRequest>().IsIgnored), x => x),
            "DELETE bookings/{id}" => Call<DeleteBooking, ById, None>(cookie, new(id!.Value), null),
            "GET bookings/{id}" => RunAsync(cookie, async (scope, sp) =>
            {
                // the page of a booking asks for what it counts toward in a call of its own (the plan's computation, M5): the shape of 0.x had both in one answer
                var read = await scope.Run(sp.GetRequiredService<ReadBooking>(), new ById(id!.Value), CancellationToken.None);
                if (!read.Ok) return Fail(read.Error!);
                var v = read.Value;
                IReadOnlyList<Finance.Budgets.BudgetHit> hits = [];
                if (v.Shared is null && await scope.Run(sp.GetRequiredService<ReadBookingBudgets>(), new ById(id.Value), CancellationToken.None) is { Ok: true } counted) hits = counted.Value;
                return (HttpStatusCode.OK, JsonSerializer.SerializeToElement(new { v.Booking, v.Lines, v.TransferPartner, v.RefundOf, v.Refunds, v.Contract, v.Shared, budgets = hits }, Json));
            }),
            "PUT bookings/{id}/lines" => Call<SetBookingLines, LinesChange, None>(cookie, new(id!.Value, In<LinesRequest>().Lines, In<LinesRequest>().UpdatedAt), null, id),
            "PUT bookings/{id}/note" => Call<SetBookingNote, NoteChange, BookingDto>(cookie, new(id!.Value, In<NoteRequest>().Note, In<NoteRequest>().UpdatedAt), x => x, id),
            "PUT bookings/{id}/category" => Call<SetBookingCategory, CategoryChange, CategorySet>(cookie, new(id!.Value, In<SetCategoryBody>().CategoryId, In<SetCategoryBody>().Learn, In<SetCategoryBody>().UpdatedAt), v => new { booking = v.Booking, learned = v.Learned, changed = v.Changed }, id),
            // the note and the deletion are plain writes of their own; the rest of the actions are the category and collection ones (M4)
            "POST bookings/bulk" => In<BulkBody>().Action switch
            {
                "note" => Call<NoteBookings, NoteBulk, BulkOutcome>(cookie, new(In<BulkBody>().Ids, In<BulkBody>().Note), o => o),
                "delete" => Call<DeleteBookings, IdsBulk, BulkOutcome>(cookie, new(In<BulkBody>().Ids), o => o),
                _ => Call<BulkOrder, BulkChange, BulkOutcome>(cookie, new(In<BulkBody>().Ids, In<BulkBody>().Action, In<BulkBody>().CategoryId, In<BulkBody>().CollectionId), o => o),
            },
            "PUT bookings/{id}/collections" => Call<SetBookingCollections, CollectionsChange, None>(cookie, new(id!.Value, In<CollectionsRequest>().Ids), null),
            "PUT bookings/{id}/transfer" => Call<MarkTransfer, TransferChange, None>(cookie, new(id!.Value, In<TransferMarkRequest>().Mark, In<TransferMarkRequest>().TargetAccountId), null),
            "PUT bookings/{id}/refund-of" => Call<SetRefundOf, RefundChange, None>(cookie, new(id!.Value, In<RefundOfRequest>().Id), null),
            "GET bookings/{id}/refund-candidates" => Call<ReadRefundCandidates, ById, List<RefundCandidate>>(cookie, new(id!.Value), l => new { items = l }),
            "POST bookings/{id}/refund-candidates/dismiss" => Call<DismissRefundCandidate, RefundChange, None>(cookie, new(id!.Value, In<DismissRequest>().OriginalId), null),
            _ => null,
        };
    }

    /// <summary>The query a 0.x address spelled (<c>past=true</c> was the past alone; without it every booking), as the service takes it: pages of exactly <c>limit</c> rows, as the endpoint's were.</summary>
    private static BookingsQuery ListQuery(System.Collections.Specialized.NameValueCollection q)
    {
        static bool On(string? v) => v is "1" or "true";
        static Guid[]? Ids(string? v) => string.IsNullOrEmpty(v) ? null : [.. v.Split(',').Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Distinct()];
        return new BookingsQuery(
            Guid.TryParse(q["accountId"], out var a) ? a : null, q["q"], q["direction"], DateOnly.TryParse(q["from"], out var f) ? f : null, DateOnly.TryParse(q["to"], out var t) ? t : null, Ids(q["categoryIds"]),
            Guid.TryParse(q["merchantId"], out var m) ? m : null, Guid.TryParse(q["collectionId"], out var c) ? c : null, Guid.TryParse(q["contractId"], out var k) ? k : null,
            On(q["unconfirmed"]), On(q["transfers"]), !On(q["past"]), On(q["counted"]), On(q["uncategorised"]), Ids(q["accountIds"]), On(q["notSavings"]),
            q["cursor"], q["before"], int.TryParse(q["limit"], out var limit) ? limit : PageRequest.DefaultLimit, On(q["wholeDays"]),
            decimal.TryParse(q["min"], System.Globalization.CultureInfo.InvariantCulture, out var min) ? min : null, decimal.TryParse(q["max"], System.Globalization.CultureInfo.InvariantCulture, out var max) ? max : null, On(q["withContract"]), On(q["noTransfers"]));
    }

    private static (HttpStatusCode Status, JsonElement Body) Fail(Error e) =>
        ((HttpStatusCode)e.Status, JsonSerializer.SerializeToElement(new { error = e.Code, message = e.Message, fields = e.Fields }, Json));

    /// <summary>The balance at the end of days of an account, or of the accounts in a currency: the real read of Buchungen's second trip (<see cref="DayEnds.ReadAsync"/>), asked for the days of the address as <c>GET /api/balances/day-ends</c> was.</summary>
    private static async Task<(HttpStatusCode Status, JsonElement Body)> DayEndsAsync(RequestScope scope, System.Collections.Specialized.NameValueCollection query)
    {
        if (scope.Caller is not { } caller) return Fail(Error.Unauthorized());
        var days = (query["days"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => DateOnly.TryParseExact(d, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day) ? day : DateOnly.MinValue).Distinct().Order().ToArray();
        var accountId = Guid.TryParse(query["accountId"], out var a) ? a : (Guid?)null;
        var currency = query["currency"] ?? "";
        if (accountId is { } id)
        {
            // the page of an account finds its currency in its own first trip; a stranger's account is not found
            var found = await scope.Sql.QueryAsync("select currency from accounts where user_id = $1 and id = $2", r => r.GetString(0), CancellationToken.None, caller.UserId, id);
            if (found.Count == 0) return Fail(Error.NotFound());
            currency = found[0];
        }
        var v = new Validator();
        if (days.Length is 0 or > 200 || days.Contains(DateOnly.MinValue)) v.Fail("days", Validator.NotValid);
        if (accountId is null) currency = MoneyJson.Currency(v, currency);
        if (v.Error is { } wrong) return Fail(wrong);
        var ends = await DayEnds.ReadAsync(scope.Sql, caller.UserId, accountId, currency, days, CancellationToken.None);
        return (HttpStatusCode.OK, JsonSerializer.SerializeToElement(new DayEndsDto(currency, [.. ends.Select(d => new DayEndDto(d.Day, d.Amount is { } x ? MoneyJson.Text(x) : null, d.Complete))]), Json));
    }

    /// <summary>The change of an account and, when it gave a reference, the look for transfers after it, as the page does.</summary>
    private async Task<(HttpStatusCode Status, JsonElement Body)> ChangeAccountAsync(string cookie, AccountChange change)
    {
        var answer = await Call<UpdateAccount, AccountChange, AccountDto>(cookie, change, a => a);
        if (answer.Status == HttpStatusCode.OK && change.Fields.Iban is { Length: > 0 }) await Call<LookForAccountTransfers, ById, None>(cookie, new(change.Id), null);
        return answer;
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> RunAsync(string cookie, Func<RequestScope, IServiceProvider, Task<(HttpStatusCode Status, JsonElement Body)>> work)
    {
        await using var owner = services.CreateAsyncScope();
        var scope = owner.ServiceProvider.GetRequiredService<RequestScope>();
        await scope.ResolveCallerAsync(cookie[(cookie.IndexOf('=') + 1)..], CancellationToken.None);
        // as in a request: what reads the caller from it (the person's day) finds this one
        if (owner.ServiceProvider.GetService<IHttpContextAccessor>() is { } accessor) accessor.HttpContext = new DefaultHttpContext { RequestServices = owner.ServiceProvider };
        return await work(scope, owner.ServiceProvider);
    }

    /// <summary>One service as the person of <paramref name="cookie"/> calls it. <paramref name="shape"/> turns the answer into what the endpoint answered with (none: 204). <paramref name="changed"/>: the booking whose "somebody else changed it" answer carries the booking as it is now (ARCHITECTURE 17.2).</summary>
    private Task<(HttpStatusCode Status, JsonElement Body)> Call<TService, TIn, TOut>(string cookie, TIn input, Func<TOut, object?>? shape, Guid? changed = null) where TService : Service<TIn, TOut> =>
        RunAsync(cookie, async (scope, sp) =>
        {
            var result = await scope.Run(sp.GetRequiredService<TService>(), input, CancellationToken.None);
            if (!result.Ok)
            {
                var e = result.Error!;
                var booking = changed is { } id && e.Code == BookingStore.Changed.Code && scope.Caller is { } who ? await sp.GetRequiredService<SharedAnswers>().BookingAsync(who.UserId, id, CancellationToken.None) : null;
                return ((HttpStatusCode)e.Status, JsonSerializer.SerializeToElement(new { error = e.Code, message = e.Message, fields = e.Fields, booking }, Json));
            }
            return shape is null ? (HttpStatusCode.NoContent, default) : (HttpStatusCode.OK, JsonSerializer.SerializeToElement(shape(result.Value), Json));
        });
}


public class ServiceRoutesTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    [Fact]
    public async Task Every_address_that_moved_to_a_service_is_answered_by_one()
    {
        FinanceApp.SkipIfMissing();
        var routes = new ServiceRoutes(app.Services);
        foreach (var address in ServiceRoutes.Addresses)
        {
            var space = address.IndexOf(' ');
            var url = System.Text.RegularExpressions.Regex.Replace(address[(space + 1)..].Split('?')[0], @"\{id:guid\}", Guid.NewGuid().ToString());
            var answered = routes.Try(app.Anna.Cookie, new HttpMethod(address[..space]), url, new { });
            Assert.True(answered is not null, address + " is answered by no service");
            var (status, _) = await answered;
            Assert.NotEqual(System.Net.HttpStatusCode.MethodNotAllowed, status);
        }
    }
}
