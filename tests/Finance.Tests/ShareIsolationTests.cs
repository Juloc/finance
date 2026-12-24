using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Data;
using Finance.Logic;
using Finance.Shares;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// DATA-03 in both directions for sharing (ARCHITECTURE 17.8), on every route of the app, for four people: the owner, a person who may change a shared account, one who may only read it, a stranger (and a
/// fifth who is only invited). A route is one of three kinds and the kind is data: <b>shared</b> (marked <c>.SharedAction()</c>, the only ones that work for a guest, held to an exact list below and to
/// a handler that goes through the shared stores), <b>sharing itself</b> (services and pages since M7, held in five roles by the last test of this class) or <b>own</b> (all the others: the person's own rows only). A new route is own
/// until it is marked; an own route is probed here with the ids of the owner and has to refuse every one of them, so a new route without the four cases cannot be added unnoticed.
/// </summary>
public class ShareIsolationTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>The routes that also work on a shared account, and what each needs. Nothing else may be marked.</summary>
    private static readonly Dictionary<string, SharedAction> SharedRoutesOfTheApp = new()
    {
        ["GET /api/merchants/{id:guid}/picture"] = SharedAction.Read,
    };

    /// <summary>The services of Konten and Buchungen (M1) that also work on a shared account (<c>[GuestMay]</c>, what <c>.SharedAction()</c> said of their routes in 0.x), and what each needs. Nothing else may be marked.</summary>
    private static readonly Dictionary<string, SharedAction> SharedServicesOfTheApp = new()
    {
        ["ReadAccounts"] = SharedAction.Read, ["ReadBookings"] = SharedAction.Read, ["ReadBooking"] = SharedAction.Read,
        ["ReadBudgets"] = SharedAction.Read, ["ReadContracts"] = SharedAction.Read,
        ["ReadSharedCategories"] = SharedAction.Read, ["ReadSharedMerchants"] = SharedAction.Read,
        ["CreateBooking"] = SharedAction.Book, ["SetBookingLines"] = SharedAction.Split, ["SetBookingNote"] = SharedAction.Note, ["SetBookingCategory"] = SharedAction.Categorise,
    };

    private IEnumerable<(RouteEndpoint Endpoint, string Method, string Key, MethodInfo Handler)> Routes() =>
        app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<MethodInfo>()?.DeclaringType?.Assembly == typeof(Program).Assembly && e.RoutePattern.RawText!.StartsWith("/api/"))
            .SelectMany(e => e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Select(m => (e, m, m + " " + e.RoutePattern.RawText, e.Metadata.GetMetadata<MethodInfo>()!)));

    [Fact]
    public void The_routes_that_work_on_a_shared_account_are_exactly_the_marked_ones_each_with_a_handler_that_goes_through_the_shared_stores()
    {
        FinanceApp.SkipIfMissing();
        var marked = Routes().Where(r => r.Endpoint.Metadata.GetMetadata<SharedRoute>() is not null).ToDictionary(r => r.Key, r => r.Endpoint.Metadata.GetMetadata<SharedRoute>()!.Action);
        Assert.Equal(SharedRoutesOfTheApp.OrderBy(x => x.Key), marked.OrderBy(x => x.Key));
        foreach (var (_, _, key, handler) in Routes().Where(r => r.Endpoint.Metadata.GetMetadata<SharedRoute>() is not null))
        {
            var services = handler.GetParameters().Select(p => p.ParameterType).ToArray();
            var action = marked[key];
            // the writes resolve their owner with Access inside SharedWrites; the reads go through the shared views
            if (Narrowing.Writes.Contains(action)) Assert.Contains(typeof(SharedWrites), services);
            else Assert.Contains(services, t => t == typeof(SharedReadStore) || t == typeof(SharedPlanning));
        }
        // the same for the services: exactly these are declared, each write resolves its owner through SharedWrites, each read through the shared views
        var declared = typeof(Program).Assembly.GetTypes().Where(t => t.GetCustomAttribute<GuestMayAttribute>() is not null).ToDictionary(t => t.Name, t => t.GetCustomAttribute<GuestMayAttribute>()!.Action);
        Assert.Equal(SharedServicesOfTheApp.OrderBy(x => x.Key), declared.OrderBy(x => x.Key));
        foreach (var type in typeof(Program).Assembly.GetTypes().Where(t => t.GetCustomAttribute<GuestMayAttribute>() is not null))
        {
            var parameters = type.GetConstructors().Single().GetParameters().Select(p => p.ParameterType).ToArray();
            if (Narrowing.Writes.Contains(declared[type.Name])) Assert.Contains(typeof(SharedWrites), parameters);
            else Assert.True(parameters.Contains(typeof(SharedReadStore)) || parameters.Contains(typeof(SharedPlanning)) || type.Name is "ReadAccounts" or "ReadBookings" or "ReadBooking" or "ReadSharedCategories" or "ReadSharedMerchants", type.Name + " reads a shared account without the shared views");
        }
        Assert.Contains("shared_accounts", File.ReadAllText(Path.Combine(Repository.Root, "src", "Finance", "Shares", "SharedReadStore.cs")));
        Assert.Contains("SharedReadStore.AccountsSql", File.ReadAllText(Path.Combine(Repository.Root, "src", "Finance", "Logic", "AccountsRead.cs")));
        // the two reads that make their own statements read the shared views, in both directions of the list
        Assert.Contains("SharedReadStore.BookingsSqlFor", File.ReadAllText(Path.Combine(Repository.Root, "src", "Finance", "Logic", "BookingsRead.cs")));
        Assert.Contains("from shared_bookings", File.ReadAllText(Path.Combine(Repository.Root, "src", "Finance", "Service", "BookingServices.cs")));
        // no write is marked that the narrowing does not know, and nothing marked is one of the owner's acts
        Assert.All(marked.Values, a => Assert.True(a == SharedAction.Read || Narrowing.Writes.Contains(a)));
        // sharing itself is services and pages since M7: no route of the app is left that manages it (the five-role probe of the services and pages is below)
        Assert.DoesNotContain(Routes(), r => r.Key.Contains("/shares", StringComparison.Ordinal));
        string[] sharingServices = ["InviteToShare", "RaiseShare", "LowerShare", "RevokeShare", "AcceptShare", "LeaveShare", "ReadAccountShares", "ReadShares", "ReadInvitations"];
        foreach (var type in typeof(Program).Assembly.GetTypes().Where(t => sharingServices.Contains(t.Name)))
            Assert.Null(type.GetCustomAttribute<GuestMayAttribute>());
    }

    [Fact]
    public void The_narrowing_table_is_the_scopes_four_and_nothing_else()
    {
        Assert.Equal([SharedAction.Book, SharedAction.Split, SharedAction.Categorise, SharedAction.Note], Narrowing.Writes);
        foreach (var action in Enum.GetValues<SharedAction>())
        {
            Assert.True(Narrowing.Allows(Narrowing.Owner, action));
            Assert.Equal(action == SharedAction.Read, Narrowing.Allows(Narrowing.Viewer, action));
            Assert.True(Narrowing.Allows(Narrowing.Editor, action));
            Assert.False(Narrowing.Allows("nobody", action));
        }
    }

    [Fact]
    public async Task Every_own_route_refuses_the_owners_ids_to_an_editor_a_reader_a_stranger_and_an_invited_person_and_leaves_her_rows_as_they_were()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        var anna = w.Owner;
        var ids = await ProbeIdsAsync(w);
        var herIds = await IdsOfAsync(anna.Id);
        var canaries = new[] { w.CanaryAccount, w.CanaryPrivate };
        // the owner's side first: a GET address with a real id of the right kind answers (so the probe is not a probe of an id that exists nowhere), and then her rows are measured
        var own = OwnAddresses().Select(a => Probe.Of(a, ids)).ToArray();
        var missing = new List<string>();
        foreach (var r in own.Where(r => r.Method == "GET" && r.HasId && r.Real && r.Address != "GET /api/bank/connections/{id:guid}/challenge"))
        {
            var (status, _) = await anna.Get(r.Url);
            if (status != HttpStatusCode.OK) missing.Add($"{r.Address} -> {(int)status}");
        }
        Assert.True(missing.Count == 0, "the probe's ids of the owner are not the right kind for: " + string.Join("; ", missing));
        var before = await SnapshotAsync(anna.Id);

        var bad = new List<string>();
        var probed = 0;
        foreach (var (person, role) in new[] { (w.Editor, "editor"), (w.Viewer, "viewer"), (w.Stranger, "stranger"), (w.Invited, "invited") })
        {
            foreach (var r in own)
            {
                var (status, body) = await person.SendAsync(new HttpMethod(r.Method), r.Url, r.Method is "GET" or "DELETE" ? null : r.Path.EndsWith("/picture") ? Images.RealPng(64) : BodyWithHerIds(r, ids));
                probed++;
                var text = body.ValueKind == JsonValueKind.Undefined ? "" : body.GetRawText();
                if (r.HasId && r.Real && status != HttpStatusCode.NotFound) bad.Add($"{role} {r.Address} answered {(int)status} for her id, not 404: {text}");
                if ((int)status >= 500) bad.Add($"{role} {r.Address} answered {(int)status}");
                foreach (var secret in herIds.Select(i => i.ToString()).Concat(canaries).Where(text.Contains)) bad.Add($"{role} {r.Address} shows {secret}");
            }
        }
        Assert.True(bad.Count == 0, string.Join("\n", bad.Distinct()));
        // every own address of the app (the services that took over the JSON addresses of 0.x, held by ServiceRoutes, and what is still mapped), for four people each, with the owner's ids in the path and the query; the shared ones stay out (OwnAddresses)
        Assert.True(own.Length >= 165, "the probe covered only " + own.Length + " routes");
        Assert.Equal(4 * own.Length, probed);
        Assert.Equal(before, await SnapshotAsync(anna.Id));
    }

    /// <summary>
    /// The own services of Konten and Buchungen (the routes of 0.x that were not marked) in four roles, with the owner's real ids in the address and in every field of the body (what the two probes above do for every address of the app, these services included;
    /// this one keeps its hand-written bodies as a second, independent list). Each answers "not found" or refuses, shows nothing of hers, and her rows stay byte for byte.
    /// </summary>
    [Fact]
    public async Task Every_own_service_of_Konten_and_Buchungen_refuses_the_owners_ids_to_an_editor_a_reader_a_stranger_and_an_invited_person_and_her_rows_stay_as_they_were()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        var anna = w.Owner;
        var ids = await ProbeIdsAsync(w);
        var herIds = await IdsOfAsync(anna.Id);
        var canaries = new[] { w.CanaryAccount, w.CanaryPrivate };
        var (group, account, booking, collection) = (ids["groups"], ids["accounts"], ids["bookings"], ids["collections"]);
        var (category, merchant, rule) = (ids["categories"], ids["merchants"], ids["rules"]);
        (string Method, string Url, object? Body)[] own =
        [
            ("PUT", $"/api/groups/{group}", new { name = "Probe" }), ("DELETE", $"/api/groups/{group}", null), ("POST", "/api/accounts", new { name = "Probe", kind = "current", currency = "EUR", groupId = group, countsAsId = account }),
            ("PUT", $"/api/accounts/{account}", new { name = "Probe", kind = "current", groupId = group, countsAsId = account }), ("POST", $"/api/accounts/{account}/hide", new { }), ("POST", $"/api/accounts/{account}/show", new { }),
            ("DELETE", $"/api/accounts/{account}", null), ("POST", $"/api/accounts/{account}/balances", new { amount = 1m, currency = "EUR", asOf = "2026-11-01" }), ("GET", "/api/accounts/totals", null),
            ("GET", $"/api/balances/day-ends?accountId={account}&days=2026-11-10", null), ("PUT", $"/api/bookings/{booking}", new { note = "Probe" }), ("DELETE", $"/api/bookings/{booking}", null),
            ("PUT", $"/api/bookings/{booking}/collections", new { ids = new[] { collection } }), ("PUT", $"/api/bookings/{booking}/transfer", new { mark = true, targetAccountId = account }),
            ("PUT", $"/api/bookings/{booking}/refund-of", new { id = booking }), ("GET", $"/api/bookings/{booking}/refund-candidates", null), ("POST", $"/api/bookings/{booking}/refund-candidates/dismiss", new { originalId = booking }),
            ("GET", $"/api/bookings?accountId={account}&categoryIds={ids["categories"]}&merchantId={ids["merchants"]}&collectionId={collection}&contractId={ids["contracts"]}&accountIds={account}", null),
            // Ordnen (M4): categories, rules, merchants, collections and transfers
            ("POST", "/api/categories", new { name = "Probe", parentId = category }), ("PUT", $"/api/categories/{category}", new { name = "Probe", parentId = category }), ("DELETE", $"/api/categories/{category}", null),
            ("POST", $"/api/categories/{category}/merge", new { targetId = category }), ("POST", $"/api/categories/{category}/move", new { direction = "up" }),
            ("POST", "/api/rules", new { matchField = "merchant", merchantId = merchant, categoryId = category }), ("PUT", $"/api/rules/{rule}", new { matchField = "counterparty", pattern = "Probe", categoryId = category }),
            ("DELETE", $"/api/rules/{rule}", null), ("POST", $"/api/rules/{rule}/move", new { direction = "up" }), ("GET", $"/api/bookings/{booking}/learn-preview?categoryId={category}", null),
            ("GET", $"/api/merchants/{merchant}", null), ("PUT", $"/api/merchants/{merchant}", new { name = "Probe", categoryId = category }), ("DELETE", $"/api/merchants/{merchant}", null),
            ("POST", $"/api/merchants/{merchant}/merge", new { targetId = merchant }), ("POST", $"/api/merchants/{merchant}/spellings", new { text = "Probe" }), ("DELETE", $"/api/merchants/{merchant}/spellings?spelling=probe", null),
            ("POST", $"/api/merchants/{merchant}/proposals", new { spelling = "probe", accept = true }), ("DELETE", $"/api/merchants/{merchant}/picture", null), ("POST", $"/api/merchants/{merchant}/picture/fetch", new { domain = "probe.example" }),
            ("GET", $"/api/collections/{collection}", null), ("PUT", $"/api/collections/{collection}", new { name = "Probe" }), ("DELETE", $"/api/collections/{collection}", null),
            ("POST", $"/api/collections/{collection}/bookings", new { ids = new[] { booking } }), ("POST", $"/api/collections/{collection}/bookings/remove", new { ids = new[] { booking } }),
            ("POST", "/api/transfers/link", new { firstId = booking, secondId = booking }), ("POST", "/api/transfers/unlink", new { id = booking }), ("POST", "/api/transfers/dismiss", new { firstId = booking, secondId = Guid.NewGuid() }),
            ("DELETE", $"/api/transfers/rules/{rule}", null),
        ];
        var before = await SnapshotAsync(anna.Id);
        var bad = new List<string>();
        foreach (var (person, role) in new[] { (w.Editor, "editor"), (w.Viewer, "viewer"), (w.Stranger, "stranger"), (w.Invited, "invited") })
            foreach (var (method, url, body) in own)
            {
                var (status, answer) = await person.SendAsync(new HttpMethod(method), url, body);
                var text = answer.ValueKind == JsonValueKind.Undefined ? "" : answer.GetRawText();
                if ((int)status is >= 200 and < 400 && !(method == "GET" && url.StartsWith("/api/accounts/totals", StringComparison.Ordinal)) && !url.Contains("day-ends", StringComparison.Ordinal)) bad.Add($"{role} {method} {url} answered {(int)status}");
                if ((int)status >= 500) bad.Add($"{role} {method} {url} answered {(int)status}");
                foreach (var secret in herIds.Select(i => i.ToString()).Concat(canaries).Where(text.Contains)) bad.Add($"{role} {method} {url} shows {secret}");
            }
        Assert.True(bad.Count == 0, string.Join("\n", bad.Distinct()));
        Assert.Equal(before, await SnapshotAsync(anna.Id));
    }

    /// <summary>
    /// The own services of Planung (M5: budgets, contracts, the future and the forecast; the routes of 0.x that were not marked) in four roles, with the owner's real ids in the address and in every field of the body. Each answers "not found" or refuses, shows
    /// nothing of hers, and her rows stay byte for byte. The reads that a guest may call (the lists of budgets and contracts) are held by the first test of this class.
    /// </summary>
    [Fact]
    public async Task Every_own_service_of_Planung_refuses_the_owners_ids_to_an_editor_a_reader_a_stranger_and_an_invited_person_and_her_rows_stay_as_they_were()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        var anna = w.Owner;
        var ids = await ProbeIdsAsync(w);
        var herIds = await IdsOfAsync(anna.Id);
        var canaries = new[] { w.CanaryAccount, w.CanaryPrivate };
        var (account, category, merchant, collection, contract, budget, change, booking) = (ids["accounts"], ids["categories"], ids["merchants"], ids["collections"], ids["contracts"], ids["budgets"], ids["price-changes"], ids["bookings"]);
        object Budget(string kind, object scope) => kind switch
        {
            "categories" => new { name = "Probe", amount = 1m, currency = "EUR", period = "monthly", categories = new[] { new { id = (Guid)scope, includeChildren = true } } },
            "accounts" => new { name = "Probe", amount = 1m, currency = "EUR", period = "monthly", accounts = new[] { (Guid)scope } },
            "merchants" => new { name = "Probe", amount = 1m, currency = "EUR", period = "monthly", merchants = new[] { (Guid)scope } },
            _ => new { name = "Probe", amount = 1m, currency = "EUR", period = "monthly", collections = new[] { (Guid)scope } },
        };
        var plan = new { name = "Probe", amount = 1m, currency = "EUR", cycle = "monthly", anchorOn = "2026-11-01" };
        (string Method, string Url, object? Body)[] own =
        [
            ("GET", $"/api/budgets/{budget}", null), ("GET", $"/api/budgets/{budget}?at=2026-11-15", null), ("GET", $"/api/budgets/{budget}/bookings", null), ("PUT", $"/api/budgets/{budget}", Budget("accounts", account)), ("DELETE", $"/api/budgets/{budget}", null),
            ("POST", "/api/budgets", Budget("categories", category)), ("POST", "/api/budgets", Budget("accounts", account)), ("POST", "/api/budgets", Budget("merchants", merchant)), ("POST", "/api/budgets", Budget("collections", collection)),
            ("POST", "/api/budgets/suggest", new { currency = "EUR", period = "monthly", accounts = new[] { account } }), ("POST", "/api/budgets/suggest", new { currency = "EUR", period = "monthly", categories = new[] { new { id = category, includeChildren = true } } }),
            ("GET", $"/api/contracts/{contract}", null), ("PUT", $"/api/contracts/{contract}", plan), ("DELETE", $"/api/contracts/{contract}", null), ("POST", "/api/contracts", new { plan.name, plan.amount, plan.currency, plan.cycle, plan.anchorOn, accountId = account }),
            ("POST", "/api/contracts", new { plan.name, plan.amount, plan.currency, plan.cycle, plan.anchorOn, categoryId = category }), ("PUT", $"/api/contracts/{contract}", new { plan.name, plan.amount, plan.currency, plan.cycle, plan.anchorOn, accountId = account }),
            ("POST", "/api/contracts/merge", new { survivorId = contract, absorbedIds = new[] { Guid.NewGuid() }, preview = false }), ("POST", "/api/contracts/merge", new { survivorId = Guid.NewGuid(), absorbedIds = new[] { contract }, preview = true }),
            ("POST", $"/api/contracts/price-changes/{change}/confirm", null), ("POST", $"/api/contracts/price-changes/{change}/ignore", null), ("PUT", $"/api/bookings/{booking}/contract", new { contractId = contract }),
            ("GET", $"/api/bookings/ahead?accountId={account}", null), ("GET", $"/api/bookings/ahead?contractId={contract}", null), ("GET", $"/api/bookings/ahead?categoryIds={category}", null),
            ("GET", $"/api/forecast?accounts={account}", null), ("GET", $"/api/forecast?skip={contract}", null), ("GET", $"/api/forecast/day?accounts={account}", null), ("GET", $"/api/forecast/day?skip={contract}", null),
        ];
        var before = await SnapshotAsync(anna.Id);
        var bad = new List<string>();
        foreach (var (person, role) in new[] { (w.Editor, "editor"), (w.Viewer, "viewer"), (w.Stranger, "stranger"), (w.Invited, "invited") })
            foreach (var (method, url, body) in own)
            {
                var (status, answer) = await person.SendAsync(new HttpMethod(method), url, body);
                var text = answer.ValueKind == JsonValueKind.Undefined ? "" : answer.GetRawText();
                if ((int)status is >= 200 and < 400) bad.Add($"{role} {method} {url} answered {(int)status}");
                if ((int)status >= 500) bad.Add($"{role} {method} {url} answered {(int)status}");
                foreach (var secret in herIds.Select(i => i.ToString()).Concat(canaries).Where(text.Contains)) bad.Add($"{role} {method} {url} shows {secret}");
            }
        Assert.True(bad.Count == 0, string.Join("\n", bad.Distinct()));
        Assert.Equal(before, await SnapshotAsync(anna.Id));
    }

    /// <summary>Routes that answer 2xx to a body full of the owner's ids and change nothing of hers: the id is only counted (a bulk call tells how many of the ids were not his).</summary>
    private static readonly string[] AnswersWithCounts = ["POST /api/tax/candidates/bulk", "POST /api/bookings/bulk"];

    /// <summary>
    /// The writes that take no row of hers in the body (they make or work on the caller's own rows, or take a year; the preview of a rule is a dry run over the caller's own bookings): they answer 2xx to anybody for the person's own data and are not part of the second pass.
    /// </summary>
    private static readonly string[] OwnWritesWithoutIds =
    [
        "POST /api/groups", "POST /api/collections", "POST /api/export", "POST /api/rules/preview", "POST /api/rules/reapply", "POST /api/transfers/detect", "POST /api/tax/years/{year:int}/analyse", "DELETE /api/tax/data",
    ];

    [Fact]
    public async Task The_owners_ids_in_every_id_field_of_a_body_are_refused_to_an_editor_a_reader_a_stranger_and_an_invited_person_and_her_rows_stay_byte_for_byte()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        var anna = w.Owner;
        var ids = await ProbeIdsAsync(w);
        var herIds = await IdsOfAsync(anna.Id);
        var canaries = new[] { w.CanaryAccount, w.CanaryPrivate };
        var withBody = OwnAddresses().Select(a => Probe.Of(a, ids)).Where(r => r.Method != "GET" && !OwnWritesWithoutIds.Contains(r.Address)).Select(r => (Route: r, Body: BodyWithHerIds(r, ids))).ToArray();
        // the bodies are one object with the owner's real id of the kind in every field that can name one (BodyWithHerIds); a service takes the fields it knows and ignores the others
        Assert.True(withBody.Length >= 102, "the second pass found a body with ids in only " + withBody.Length + " routes");
        var before = await SnapshotAsync(anna.Id);
        var bad = new List<string>();
        var notFound = 0;
        var other = new List<string>();
        foreach (var (person, role) in new[] { (w.Editor, "editor"), (w.Viewer, "viewer"), (w.Stranger, "stranger"), (w.Invited, "invited") })
        {
            foreach (var (r, body) in withBody)
            {
                var (status, answer) = await person.SendAsync(new HttpMethod(r.Method), r.Url, r.Path.EndsWith("/picture") ? Images.RealPng(64) : body);
                var text = answer.ValueKind == JsonValueKind.Undefined ? "" : answer.GetRawText();
                if ((int)status >= 500) bad.Add($"{role} {r.Address} answered {(int)status}");
                if (status == HttpStatusCode.NotFound) notFound++; else if (role == "stranger") other.Add($"{r.Address} {(int)status} {text}");
                if ((int)status is >= 200 and < 400 && !AnswersWithCounts.Contains(r.Address)) bad.Add($"{role} {r.Address} answered {(int)status} to her ids in the body");
                foreach (var secret in herIds.Select(i => i.ToString()).Concat(canaries).Where(text.Contains)) bad.Add($"{role} {r.Address} shows {secret}");
            }
        }
        Assert.True(bad.Count == 0, string.Join("\n", bad.Distinct()));
        Assert.True(notFound >= 4 * withBody.Length / 3, "only " + notFound + " of " + 4 * withBody.Length + " answers looked an id up (the others failed on something else first):\n" + string.Join("\n", other));
        Assert.Equal(before, await SnapshotAsync(anna.Id));
    }

    /// <summary>
    /// The addresses that a guest may use on a shared account on purpose (what <c>[GuestMay]</c> marks, held exactly by the first test of this class) and the picker routes of sharing: they answer a guest and are not probed as own.
    /// Everything else of <see cref="ServiceRoutes"/> and of the routes still mapped is own.
    /// </summary>
    private static readonly string[] SharedOnPurpose =
    [
        "GET /api/groups", "GET /api/accounts", "GET /api/bookings", "GET /api/bookings/{id:guid}", "POST /api/bookings", "PUT /api/bookings/{id:guid}/lines", "PUT /api/bookings/{id:guid}/note", "PUT /api/bookings/{id:guid}/category",
        "GET /api/budgets", "GET /api/contracts", "GET /api/shares/categories", "GET /api/shares/merchants",
        // the picture of a bank is the installation's: no row of anybody, the same for every signed-in person
        "GET /api/banks/pictures/{key}",
    ];

    /// <summary>
    /// Every own address of the app, in the form of <see cref="ServiceRoutes"/>: the addresses that moved to services (the ones the pages and the tool door call) and the routes that are still mapped, without the ones marked <c>SharedRoute</c>
    /// (the picture of a merchant), the ones a guest may use (<see cref="SharedOnPurpose"/>) and sharing itself (<c>/shares</c>: held in five roles by the last test of this class).
    /// </summary>
    private IEnumerable<string> OwnAddresses()
    {
        string[] services = [.. ServiceRoutes.Addresses, .. ServiceRoutes.PlanAddresses, .. ServiceRoutes.WealthAddresses, .. ServiceRoutes.ShareAddresses, .. ServiceRoutes.AnalysisAddresses, .. ServiceRoutes.TaxAddresses, .. ServiceRoutes.StartAddresses, .. ServiceRoutes.DepotAddresses];
        string[] mapped = [.. Routes().Where(r => r.Endpoint.Metadata.GetMetadata<SharedRoute>() is null).Select(r => r.Key)];
        var all = services.Concat(mapped).Distinct().ToArray();
        // an entry of the list that no address has any more would be a hole nobody sees
        foreach (var name in SharedOnPurpose) Assert.Contains(all, a => a.Split('?')[0] == name);
        return all.Where(a => !a.Contains("/shares", StringComparison.Ordinal)).Where(a => !SharedOnPurpose.Contains(a.Split('?')[0]));
    }

    /// <summary>One address with the owner's ids put in: <c>Real</c> says that every id in the path is hers (a kind without a fixture here gets an id nobody has), <c>HasId</c> that the path names a row by id.</summary>
    private sealed record Probe(string Address, string Method, string Path, string Url, bool HasId, bool Real)
    {
        public static Probe Of(string address, Dictionary<string, Guid> ids)
        {
            var space = address.IndexOf(' ');
            var (method, rest) = (address[..space], address[(space + 1)..]);
            var q = rest.IndexOf('?');
            var path = q < 0 ? rest : rest[..q];
            var names = q < 0 ? [] : rest[(q + 1)..].Split('&');
            var real = true;
            Guid Pick(string name)
            {
                var kind = path.Split('/', StringSplitOptions.RemoveEmptyEntries).Skip(1).FirstOrDefault() ?? "";
                if (path.Contains("/price-changes/")) kind = "price-changes";
                else if (path.StartsWith("/api/depots/") && name == "accountId") kind = "depots";
                else if (name is "valuationId" || path.EndsWith("/rows") || path.Contains("/transfers/rules/") || path.StartsWith("/api/bank/") || kind is "securities" or "trades") { real = false; return Guid.NewGuid(); }
                if (ids.TryGetValue(kind, out var id)) return id;
                real = false;
                return Guid.NewGuid();
            }
            var hasId = path.Contains(":guid}", StringComparison.Ordinal);
            var url = Regex.Replace(Regex.Replace(path, @"\{(\w+):guid\}", m => Pick(m.Groups[1].Value).ToString()), @"\{year:int\}", "2026");
            // the query names that name a row: the kind is in the name
            var query = names.Select(n => (n, kind: n switch
                {
                    "accountId" or "accountIds" or "accounts" => "accounts", "categoryId" or "categoryIds" => "categories", "merchantId" => "merchants", "collectionId" => "collections",
                    "contractId" or "skip" => "contracts", _ => null,
                }))
                .Where(x => x.kind is not null).Select(x => x.n + "=" + ids[x.kind!]);
            var qs = string.Join("&", query.Concat(names.Where(n => n == "spelling").Select(n => "spelling=probe")));
            return new(address, method, path, qs.Length == 0 ? url : url + "?" + qs, hasId, real);
        }
    }

    /// <summary>
    /// The body of an address as one object with the owner's real id of the kind in every field that can name a row: a service reads the fields it knows and ignores the others. What a validator wants besides the ids is put in
    /// too, so the request gets as far as the lookup of the id.
    /// </summary>
    private static Dictionary<string, object?> BodyWithHerIds(Probe r, Dictionary<string, Guid> ids)
    {
        var path = r.Path;
        var target = path.Contains("/merchants/") ? ids["merchants2"] : path.Contains("/contracts") ? ids["contracts2"] : path.Contains("/collections/") ? ids["collections"] : ids["categories2"];
        var own = path.Split('/', StringSplitOptions.RemoveEmptyEntries).Skip(1).FirstOrDefault() ?? "";
        var row = ids.TryGetValue(own, out var mine) ? mine : ids["bookings"];
        var (account, booking) = (ids["accounts"], ids["bookings"]);
        var body = new Dictionary<string, object?>
        {
            ["id"] = path.EndsWith("/refund-of") ? ids["bookings2"] : row, ["accountId"] = account, ["groupId"] = ids["groups"], ["countsAsId"] = ids["accounts2"], ["targetAccountId"] = account, ["categoryId"] = ids["categories"], ["parentId"] = ids["categories2"],
            ["merchantId"] = ids["merchants"], ["collectionId"] = ids["collections"], ["contractId"] = ids["contracts"], ["budgetId"] = ids["budgets"], ["loanId"] = ids["loans"], ["assetId"] = ids["assets"],
            ["targetId"] = target, ["firstId"] = booking, ["secondId"] = booking, ["originalId"] = booking, ["survivorId"] = ids["contracts"], ["bookingId"] = booking, ["upload"] = ids["imports"],
            ["ids"] = new[] { own is "collections" or "bookings" ? booking : row }, ["bookingIds"] = new[] { booking }, ["absorbedIds"] = new[] { ids["contracts2"] }, ["accountIds"] = new[] { account }, ["categoryIds"] = new[] { ids["categories"] },
            ["accounts"] = path.StartsWith("/api/bank/") ? new object[] { new { bankAccountId = Guid.NewGuid(), choice = "existing", accountId = account } } : path.StartsWith("/api/imports") || path.StartsWith("/api/export") ? new object[] { new { sourceKey = "probe", accountId = account } } : new object[] { account },
            ["merchants"] = new[] { ids["merchants"] }, ["collections"] = new[] { ids["collections"] },
            ["categories"] = new[] { new { id = ids["categories"], includeChildren = true } },
            // what the validators want
            ["name"] = "Probe", ["kind"] = own == "loans" ? "installment" : own == "assets" ? "real_estate" : "current", ["currency"] = "EUR", ["amount"] = 1m, ["anchorOn"] = "2026-11-01", ["asOf"] = "2026-11-01",
            ["matchField"] = path.StartsWith("/api/rules") ? "merchant" : "counterparty", ["pattern"] = "Probe", ["digest"] = new string('a', 64), ["items"] = new[] { new { bookingId = booking, quantity = 1m } }, ["action"] = "ignore", ["cycle"] = "monthly", ["period"] = "monthly", ["interestRate"] = 12m, ["payment"] = 100m, ["firstPaymentOn"] = "2026-02-01",
            ["direction"] = path.EndsWith("/move") ? "up" : path.StartsWith("/api/contracts") ? "expense" : "out", ["mode"] = "viewer", ["person"] = "probe", ["domain"] = "probe.example", ["text"] = "Probe", ["spelling"] = "probe", ["accept"] = true, ["preview"] = false, ["mark"] = true,
        };
        return body;
    }

    [Fact]
    public async Task The_routes_of_sharing_itself_in_four_roles_the_owner_does_it_the_guest_sees_his_own_side_and_nobody_else_finds_anything()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        var (anna, ben, carla, invited, dan) = (w.Owner, w.Editor, w.Viewer, w.Invited, w.Stranger);
        // who has the account: the owner sees all three, nobody else sees anything
        Assert.Equal(3, (await anna.OkAsync(anna.Get($"/api/accounts/{w.Shared}/shares"))).GetProperty("items").GetArrayLength());
        foreach (var p in new[] { ben, carla, invited, dan }) Assert.Equal(HttpStatusCode.NotFound, (await p.Get($"/api/accounts/{w.Shared}/shares")).Status);
        // changing, taking back and inviting: the owner's alone
        foreach (var p in new[] { ben, carla, invited, dan })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await p.Post($"/api/accounts/{w.Shared}/shares", new { person = await app.NameOfAsync(dan), mode = "viewer" })).Status);
            Assert.Equal(HttpStatusCode.NotFound, (await p.Put($"/api/accounts/{w.Shared}/shares/{carla.Id}", new { mode = "editor" })).Status);
            Assert.Equal(HttpStatusCode.NotFound, (await p.Delete($"/api/accounts/{w.Shared}/shares/{carla.Id}")).Status);
        }
        // the lists are each person's own side: the owner has given three away, a guest has one received, nobody sees another's
        var given = (await anna.OkAsync(anna.Get("/api/shares"))).GetProperty("given").GetArrayLength();
        Assert.Equal(3, given);
        foreach (var p in new[] { ben, carla })
        {
            var mine = await p.OkAsync(p.Get("/api/shares"));
            Assert.Empty(mine.GetProperty("given").EnumerateArray());
            Assert.Single(mine.GetProperty("received").EnumerateArray());
            Assert.DoesNotContain(w.Private.ToString(), mine.GetRawText());
            Assert.DoesNotContain(await app.NameOfAsync(p == ben ? carla : ben), mine.GetRawText());          // a guest does not learn who else has the account
        }
        foreach (var p in new[] { dan, anna })
        {
            var mine = await p.OkAsync(p.Get("/api/shares"));
            Assert.Empty(mine.GetProperty("received").EnumerateArray());
        }
        Assert.Single((await invited.OkAsync(invited.Get("/api/shares/incoming"))).GetProperty("items").EnumerateArray());
        foreach (var p in new[] { anna, ben, carla, dan }) Assert.Empty((await p.OkAsync(p.Get("/api/shares/incoming"))).GetProperty("items").EnumerateArray());
        // an answer is the invited person's alone; leaving is the guest's alone
        foreach (var p in new[] { anna, ben, carla, dan })
        {
            if (p != ben && p != carla) Assert.Equal(HttpStatusCode.NotFound, (await p.Post($"/api/shares/{w.Shared}/accept", new { mode = "editor" })).Status);
            if (p == anna || p == dan) Assert.Equal(HttpStatusCode.NotFound, (await p.Delete($"/api/shares/{w.Shared}/mine")).Status);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await ben.Post($"/api/shares/{w.Shared}/accept", new { mode = "editor" })).Status);              // already active
        Assert.Equal(4, await app.Db.ScalarAsync<long>("select count(*) from account_shares where account_id = $1", None, w.Shared) + 1);
        // the invited person may say no; then there is nothing left to accept
        await invited.DoneAsync(invited.Delete($"/api/shares/{w.Shared}/mine"));
        Assert.Equal(HttpStatusCode.NotFound, (await invited.Post($"/api/shares/{w.Shared}/accept", new { mode = "editor" })).Status);
        // the owner of another account cannot answer for this one
        Assert.Equal(HttpStatusCode.NotFound, (await dan.Get($"/api/shares/categories?accountId={w.Private}")).Status);
    }

    [Fact]
    public async Task The_owner_does_not_see_what_a_guest_owns_and_a_guest_sees_no_other_guest()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        var (anna, ben, carla) = (w.Owner, w.Editor, w.Viewer);
        var benAccount = await ben.AccountAsync("Bens eigenes " + w.CanaryAccount);
        var benBooking = await ben.BookingAsync(benAccount, "2026-11-05", -1.11m, "Bens Laden " + w.CanaryAccount);
        var carlaBooking = await carla.BookingAsync(await carla.AccountAsync("Carlas"), "2026-11-05", -2.22m, "Carlas Laden");
        // nothing of his is in her lists, sums or her view of the shared account; nothing of hers or the other guest's in his
        foreach (var url in new[] { "/api/accounts", "/api/bookings", "/api/analysis?period=month", "/api/start", "/api/wealth", $"/api/bookings?accountId={w.Shared}" })
        {
            var text = (await anna.OkAsync(anna.Get(url))).GetRawText();
            Assert.DoesNotContain(benAccount.ToString(), text);
            Assert.DoesNotContain(benBooking.ToString(), text);
            Assert.DoesNotContain(carlaBooking.ToString(), text);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await anna.Get($"/api/bookings/{benBooking}")).Status);
        Assert.DoesNotContain(carlaBooking.ToString(), (await ben.OkAsync(ben.Get($"/api/bookings?accountId={w.Shared}"))).GetRawText());
        Assert.Equal(HttpStatusCode.NotFound, (await ben.Get($"/api/bookings/{carlaBooking}")).Status);
        // the guest's rules and merchants are his own: his "reapply" never touches a booking of the shared account
        var benTree = (await ben.OkAsync(ben.Get("/api/categories"))).GetProperty("items").EnumerateArray().ToDictionary(c => c.GetProperty("key").GetString()!, c => c.GetProperty("id").GetGuid());
        var before = await app.Db.ScalarAsync<string>("select category_id::text || coalesce(category_source, '') || merchant_id::text from bookings where id = $1", None, w.Booking);
        await ben.OkAsync(ben.Post("/api/rules", new { matchField = "counterparty", pattern = "Kiosk", categoryId = benTree["housing"] }));
        await ben.OkAsync(ben.Post("/api/rules/reapply", new { dryRun = false }));
        Assert.Equal(before, await app.Db.ScalarAsync<string>("select category_id::text || coalesce(category_source, '') || merchant_id::text from bookings where id = $1", None, w.Booking));
        // two people can both categorise their own: a transfer across persons is never made, by hand or by detection
        var out1 = await anna.BookingAsync(w.Private, "2026-11-06", -55m, "Umbuchung nach Ben");
        var in1 = await ben.BookingAsync(benAccount, "2026-11-06", 55m, "Umbuchung von Anna");
        Assert.Equal(HttpStatusCode.NotFound, (await anna.Post("/api/transfers/link", new { firstId = out1, secondId = in1 })).Status);
        await anna.OkAsync(anna.Post("/api/transfers/detect", new { }));
        await ben.OkAsync(ben.Post("/api/transfers/detect", new { }));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bookings where id in ($1, $2) and transfer_id is not null", None, out1, in1));
    }

    // ---- the probe's own helpers

    private async Task<Dictionary<string, Guid>> ProbeIdsAsync(ShareWorld w)
    {
        var anna = w.Owner;
        var group = (await anna.OkAsync(anna.Get("/api/groups"))).GetProperty("items")[0].GetProperty("id").GetGuid();
        var rule = (await anna.OkAsync(anna.Post("/api/rules", new { matchField = "counterparty", pattern = "Kiosk", categoryId = w.Leisure }))).GetProperty("id").GetGuid();
        var collection = (await anna.OkAsync(anna.Post("/api/collections", new { name = "Reise " + w.CanaryAccount }))).GetProperty("id").GetGuid();
        var budget = (await anna.OkAsync(anna.Post("/api/budgets", new { name = "Budget " + w.CanaryAccount, amount = 50m, currency = "EUR", period = "monthly", accounts = new[] { w.Shared } }))).GetProperty("id").GetGuid();
        var loan = (await anna.OkAsync(anna.Post("/api/loans", new { name = "Kredit " + w.CanaryAccount, kind = "installment", currency = "EUR", amount = 1000m, asOf = "2026-01-15", interestRate = 12m, payment = 100m, cycle = "monthly", firstPaymentOn = "2026-02-01" }))).GetProperty("id").GetGuid();
        var asset = (await anna.OkAsync(anna.Post("/api/assets", new { name = "Wohnung " + w.CanaryAccount, kind = "real_estate", currency = "EUR", sharePercent = 50m, facts = new { areaM2 = 92.5m, builtYear = 1998, usage = "own" } }))).GetProperty("id").GetGuid();
        var run = (await app.Services.GetRequiredService<Finance.Imports.ImportStore>().PlanAsync(anna.Id, new Finance.Imports.ImportUpload(Guid.CreateVersion7(), "csv", "konto.csv", new byte[32], null), Rows.Source(Rows.Row("2026-10-21", -8m)), w.Shared)).Value.Id;
        // a second row of hers of the kinds that a request must not name twice (a merge into itself, a category under itself, a refund of itself are refused before any lookup)
        var merchant2 = (await anna.OkAsync(anna.Post("/api/merchants", new { name = "Zweiter " + w.CanaryAccount }))).GetProperty("merchant").GetProperty("id").GetGuid();
        var contract2 = (await anna.OkAsync(anna.Post("/api/contracts", new { name = "Zweiter " + w.CanaryAccount, amount = 1m, currency = "EUR", cycle = "monthly", anchorOn = "2026-09-09" }))).GetProperty("id").GetGuid();
        var change = Guid.NewGuid();
        await app.Db.ExecAsync("insert into contract_price_changes (id, user_id, contract_id, old_amount, new_amount, percent, detected_on, created_at) values ($1, $2, $3, 9.99, 12, 20.12, current_date, now())", None, change, anna.Id, w.Contract);
        return new()
        {
            ["groups"] = group, ["accounts"] = w.Shared, ["bookings"] = w.Booking, ["merchants"] = w.Merchant, ["categories"] = w.Food, ["rules"] = rule, ["collections"] = collection, ["contracts"] = w.Contract, ["budgets"] = budget,
            ["bookings2"] = w.Split, ["accounts2"] = w.Private, ["categories2"] = w.Leisure, ["merchants2"] = merchant2, ["contracts2"] = contract2, ["loans"] = loan, ["assets"] = asset, ["imports"] = run, ["price-changes"] = change, ["depots"] = (await anna.OkAsync(anna.Post("/api/accounts", new { name = "Depot " + w.CanaryAccount, kind = "depot", currency = "EUR" }))).GetProperty("id").GetGuid(),
        };
    }

    private static async Task<(HttpStatusCode Status, string Html, string? Location)> PageAsync(Person p, HttpMethod method, string url, params (string, string)[] fields)
    {
        var request = Person.Request(method, url, null, p.Cookie);
        if (method == HttpMethod.Post) request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None), r.Headers.Location?.OriginalString);
    }

    /// <summary>
    /// Teilen as services and pages (M7, decision 9), called by the five people of the cast (the owner, an editor, a viewer, an invited person who never said yes, a stranger) with the owner's real ids in the address and in every field of the body.
    /// The owner's side (who has an account, invite, raise, lower, take back, the dialog and its confirm pages) answers "not found" to everybody else and shows nothing of hers; the guest's own side (accept, leave) never reaches an account that
    /// gave the person no share; the lists show a person only what was given to them. Her rows, her shares and the audit of her account stay as they were.
    /// </summary>
    [Fact]
    public async Task Every_sharing_service_and_page_refuses_the_owners_ids_to_an_editor_a_reader_an_invited_person_and_a_stranger_and_changes_nothing_of_hers()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        var (anna, shared, priv) = (w.Owner, w.Shared, w.Private);
        var herIds = await IdsOfAsync(anna.Id);
        var herTree = (await app.Db.QueryAsync("select id from categories where user_id = $1 and archived_at is null", r => r.GetGuid(0), None, anna.Id)).ToHashSet();
        // ARCHITECTURE 17 ("The picker of a guest"), worked out here from the tables and not from the app's views: the categories the bookings and lines of the shared account use, with their ancestors, and the merchants its bookings
        // that are not a guest's name; a person who has the account may see these on the two picker routes, nothing else of hers
        var picked = (await app.Db.QueryAsync("""
            with recursive used as (
              select b.category_id as id from bookings b where b.user_id = $1 and b.account_id = $2 and b.category_id is not null
              union select l.category_id from booking_lines l join bookings b on b.id = l.booking_id and b.user_id = l.user_id where b.user_id = $1 and b.account_id = $2 and l.category_id is not null
              union select c.parent_id from used u join categories c on c.id = u.id and c.user_id = $1 where c.parent_id is not null)
            select id from used
            """, r => r.GetGuid(0), None, anna.Id, shared)).ToHashSet();
        var named = (await app.Db.QueryAsync("select distinct merchant_id from bookings where user_id = $1 and account_id = $2 and merchant_id is not null and made_by is null", r => r.GetGuid(0), None, anna.Id, shared)).ToHashSet();
        Assert.NotEmpty(picked);                                          // the world gives the shared account a category, so the exception is never empty by accident
        // what a refused call must show none of (all her ids and both canaries), and what a person who has the shared account may still never see (everything of the private one)
        var seen = new[] { w.CanaryAccount, w.CanaryPrivate };
        var privateOnly = new[] { "Privat " + w.CanaryAccount, w.CanaryPrivate, priv.ToString(), w.PrivateBooking.ToString() };
        var shares = async () => string.Join("\n", await app.Db.QueryAsync("select account_id::text || person_id::text || mode || state from account_shares s join accounts a on a.id = s.account_id where a.user_id = $1 order by 1", r => r.GetString(0), None, anna.Id));
        var before = (await SnapshotAsync(anna.Id), await shares(), await app.Db.ScalarAsync<long>("select count(*) from app_audit where user_id = $1", None, anna.Id));
        var annaName = await app.NameOfAsync(anna);
        // the owner's side: her real ids in the address and in every field of the body
        (string Method, string Url, object? Body)[] ownerOnly =
        [
            ("GET", $"/api/accounts/{shared}/shares", null), ("GET", $"/api/accounts/{priv}/shares", null),
            ("POST", $"/api/accounts/{shared}/shares", new { person = annaName, mode = "editor" }), ("POST", $"/api/accounts/{priv}/shares", new { person = await app.NameOfAsync(w.Stranger), mode = "viewer" }),
            ("PUT", $"/api/accounts/{shared}/shares/{w.Editor.Id}", new { mode = "editor" }), ("PUT", $"/api/accounts/{shared}/shares/{w.Viewer.Id}", new { mode = "editor" }), ("PUT", $"/api/accounts/{shared}/shares/{w.Editor.Id}", new { mode = "viewer" }),
            ("PUT", $"/api/accounts/{priv}/shares/{anna.Id}", new { mode = "viewer" }),
            ("DELETE", $"/api/accounts/{shared}/shares/{w.Editor.Id}", null), ("DELETE", $"/api/accounts/{shared}/shares/{w.Viewer.Id}", null), ("DELETE", $"/api/accounts/{shared}/shares/{w.Invited.Id}", null), ("DELETE", $"/api/accounts/{priv}/shares/{anna.Id}", null),
            // the picker of a shared account: the owner's categories and merchants of an account that is not shared with the person
            ("GET", $"/api/shares/categories?accountId={priv}", null), ("GET", $"/api/shares/merchants?accountId={priv}", null),
            // the guest's own side on an account of hers that gave nobody a share (the owner has no share on her own account either)
            ("POST", $"/api/shares/{priv}/accept", new { mode = "viewer" }), ("POST", $"/api/shares/{priv}/accept", new { mode = "editor" }), ("DELETE", $"/api/shares/{priv}/mine", null),
        ];
        var bad = new List<string>();
        foreach (var (person, role) in new[] { (w.Editor, "editor"), (w.Viewer, "viewer"), (w.Stranger, "stranger"), (w.Invited, "invited") })
        {
            foreach (var (method, url, body) in ownerOnly)
            {
                var (status, answer) = await person.SendAsync(new HttpMethod(method), url, body);
                var text = answer.ValueKind == JsonValueKind.Undefined ? "" : answer.GetRawText();
                if (status != HttpStatusCode.NotFound) bad.Add($"{role} {method} {url} answered {(int)status}, not 404");
                foreach (var secret in herIds.Select(i => i.ToString()).Concat(seen).Where(text.Contains)) bad.Add($"{role} {method} {url} shows {secret}");
            }
            // the lists of the person: only what was given to them (the editor and the viewer have the shared account, the invited one an invitation, the stranger nothing)
            foreach (var url in new[] { "/api/shares", "/api/shares/incoming", $"/api/shares/categories?accountId={shared}", $"/api/shares/merchants?accountId={shared}", "/api/shares/categories" })
            {
                var (status, answer) = await person.Get(url);
                var text = answer.ValueKind == JsonValueKind.Undefined ? "" : answer.GetRawText();
                var allowed = role is "editor" or "viewer" || !url.Contains(shared.ToString());
                if (allowed && status != HttpStatusCode.OK) bad.Add($"{role} GET {url} answered {(int)status}");
                if (!allowed && status != HttpStatusCode.NotFound) bad.Add($"{role} GET {url} answered {(int)status} for an account that is not shared with them");
                // ARCHITECTURE 17 ("The picker of a guest"): an editor gets the owner's whole category tree, archived ones left out, because he cannot choose a category he cannot see; on this one route, for this one role, only her not archived category ids may show, every other id of hers is still a leak (owner's decision 2026-12-13)
                var guest = role is "editor" or "viewer";
                var tree = role == "editor" && url.StartsWith("/api/shares/categories", StringComparison.Ordinal);
                var cats = guest && url.StartsWith("/api/shares/categories", StringComparison.Ordinal);
                var shops = guest && url.StartsWith("/api/shares/merchants", StringComparison.Ordinal);
                foreach (var secret in privateOnly.Concat(herIds.Where(i => i != shared && i != w.Booking && i != w.Split && i != w.Contracted && !(tree && herTree.Contains(i)) && !(cats && picked.Contains(i)) && !(shops && named.Contains(i))).Select(i => i.ToString())).Where(text.Contains)) bad.Add($"{role} GET {url} shows {secret}");
                if (role == "stranger" && text.Contains(w.CanaryAccount)) bad.Add($"stranger GET {url} shows the shared account");
            }
            // the pages: the dialog and the confirm pages of the owner are hers alone; the page of the settings shows the person's own side
            foreach (var url in new[] { $"/accounts/{shared}/share", $"/accounts/{priv}/share", $"/settings/sharing/{shared}/{w.Editor.Id}/remove", $"/settings/sharing/{shared}/{w.Viewer.Id}/remove", $"/settings/sharing/{priv}/leave" })
            {
                var (status, html, _) = await PageAsync(person, HttpMethod.Get, url);
                if (status != HttpStatusCode.NotFound) bad.Add($"{role} GET {url} answered {(int)status}, not 404");
                foreach (var secret in herIds.Select(i => i.ToString()).Concat(seen).Where(html.Contains)) bad.Add($"{role} GET {url} shows {secret}");
            }
            foreach (var (url, fields) in new (string, (string, string)[])[]
            {
                ($"/accounts/{shared}/share", [("do", "invite"), ("person", annaName), ("mode", "editor")]), ($"/accounts/{shared}/share", [("do", "raise"), ("person", w.Viewer.Id.ToString())]),
                ($"/accounts/{shared}/share", [("do", "lower"), ("person", w.Editor.Id.ToString())]),
                ($"/settings/sharing/{shared}/{w.Editor.Id}/remove", []), ($"/settings/sharing/{shared}/{w.Viewer.Id}/remove", []),
                ("/settings/sharing", [("do", "raise"), ("account", shared.ToString()), ("person", w.Viewer.Id.ToString())]), ("/settings/sharing", [("do", "lower"), ("account", shared.ToString()), ("person", w.Editor.Id.ToString())]),
                ("/settings/sharing", [("do", "accept"), ("account", priv.ToString()), ("mode", "viewer")]), ("/settings/sharing", [("do", "decline"), ("account", priv.ToString())]),
                ($"/settings/sharing/{priv}/leave", []),
            })
            {
                var (status, html, location) = await PageAsync(person, HttpMethod.Post, url, fields);
                if (status is >= HttpStatusCode.OK and < HttpStatusCode.BadRequest && !(status == HttpStatusCode.SeeOther && location?.Contains("err.") == true)) bad.Add($"{role} POST {url} {string.Join(",", fields.Select(f => f.Item1 + "=" + f.Item2))} answered {(int)status} {location}");
                if ((int)status >= 500) bad.Add($"{role} POST {url} answered {(int)status}");
                foreach (var secret in herIds.Select(i => i.ToString()).Concat(seen).Where(html.Contains)) bad.Add($"{role} POST {url} shows {secret}");
            }
            // the settings page: the person's own side, never hers
            var (settings, page, _) = await PageAsync(person, HttpMethod.Get, "/settings/sharing");
            if (settings != HttpStatusCode.OK) bad.Add($"{role} GET /settings/sharing answered {(int)settings}");
            foreach (var secret in privateOnly.Concat(herIds.Where(i => i != shared).Select(i => i.ToString())).Where(page.Contains)) bad.Add($"{role} GET /settings/sharing shows {secret}");
            if (role == "stranger" && page.Contains(w.CanaryAccount)) bad.Add("stranger sees the shared account on /settings/sharing");
            if (role == "invited" && !page.Contains("Gemeinsam " + w.CanaryAccount)) bad.Add("the invited person does not see the invitation");
        }
        // the owner's own side answers (so the probe above is no probe of ids that exist nowhere)
        Assert.Equal(HttpStatusCode.OK, (await anna.Get($"/api/accounts/{shared}/shares")).Status);
        Assert.Equal(HttpStatusCode.OK, (await PageAsync(anna, HttpMethod.Get, $"/accounts/{shared}/share")).Status);
        Assert.Equal(HttpStatusCode.OK, (await PageAsync(anna, HttpMethod.Get, $"/settings/sharing/{shared}/{w.Editor.Id}/remove")).Status);
        Assert.Equal(HttpStatusCode.OK, (await PageAsync(anna, HttpMethod.Get, "/settings/sharing")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await PageAsync(anna, HttpMethod.Get, $"/settings/sharing/{shared}/leave")).Status);      // she gave it, she did not receive it
        Assert.Equal(HttpStatusCode.OK, (await PageAsync(w.Editor, HttpMethod.Get, $"/settings/sharing/{shared}/leave")).Status);
        Assert.True(bad.Count == 0, string.Join("\n", bad.Distinct()));
        var after = (await SnapshotAsync(anna.Id), await shares(), await app.Db.ScalarAsync<long>("select count(*) from app_audit where user_id = $1", None, anna.Id));
        Assert.True(before == after, string.Join("\n", after.Item1.Split('\n').Except(before.Item1.Split('\n'))) + " | shares same: " + (before.Item2 == after.Item2) + " | audit " + before.Item3 + "->" + after.Item3);
    }

    /// <summary>Every id of every row the person owns, in every table that has an owner.</summary>
    private async Task<List<Guid>> IdsOfAsync(Guid owner)
    {
        var all = new List<Guid>();
        foreach (var table in await OwnedTablesAsync())
            if (await app.Db.ScalarAsync<bool>("select exists (select 1 from information_schema.columns where table_schema = current_schema() and table_name = $1 and column_name = 'id' and data_type = 'uuid')", None, table))
                all.AddRange(await app.Db.QueryAsync($"select id from {table} where user_id = $1", r => r.GetGuid(0), None, owner));
        return all;
    }

    private Task<List<string>> OwnedTablesAsync() => app.Db.QueryAsync(
        "select c.table_name from information_schema.columns c join information_schema.tables t on t.table_schema = c.table_schema and t.table_name = c.table_name where c.table_schema = current_schema() and c.column_name = 'user_id' and t.table_type = 'BASE TABLE' and c.table_name not in ('sessions') order by 1",
        r => r.GetString(0), None);

    /// <summary>A fingerprint of everything one person owns: per table the count and a hash of every row.</summary>
    private async Task<string> SnapshotAsync(Guid owner)
    {
        var parts = new List<string>();
        foreach (var table in await OwnedTablesAsync())
            parts.Add(table + " " + await app.Db.ScalarAsync<string>($"select count(*) || ' ' || coalesce(md5(string_agg(x::text, ',' order by x::text)), '') from {table} x where user_id = $1", None, owner));
        return string.Join("\n", parts);
    }
}
