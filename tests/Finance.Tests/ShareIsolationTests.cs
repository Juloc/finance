using System.Net;
using System.Reflection;
using System.Text.Json;
using Base.Data;
using Finance.Shares;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// DATA-03 in both directions for sharing (ARCHITECTURE 17.8), on every route of the app, for four people: the owner, a person who may change a shared account, one who may only read it, a stranger (and a
/// fifth who is only invited). A route is one of three kinds and the kind is data: <b>shared</b> (marked <c>.SharedAction()</c>, the only ones that work for a guest, held to an exact list below and to
/// a handler that goes through the shared stores), <b>sharing itself</b> (marked <c>SharingRoute</c>, each with its own test) or <b>own</b> (all the others: the person's own rows only). A new route is own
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
            else Assert.True(parameters.Contains(typeof(SharedReadStore)) || parameters.Contains(typeof(SharedPlanning)) || type.Name is "ReadAccounts" or "ReadBookings" or "ReadBooking", type.Name + " reads a shared account without the shared views");
        }
        Assert.Contains("shared_accounts", File.ReadAllText(Path.Combine(Repository.Root, "src", "Finance", "Shares", "SharedReadStore.cs")));
        Assert.Contains("SharedReadStore.AccountsSql", File.ReadAllText(Path.Combine(Repository.Root, "src", "Finance", "Logic", "AccountsRead.cs")));
        // the two reads that make their own statements read the shared views, in both directions of the list
        Assert.Contains("SharedReadStore.BookingsSqlFor", File.ReadAllText(Path.Combine(Repository.Root, "src", "Finance", "Logic", "BookingsRead.cs")));
        Assert.Contains("from shared_bookings", File.ReadAllText(Path.Combine(Repository.Root, "src", "Finance", "Service", "BookingServices.cs")));
        // no write is marked that the narrowing does not know, and nothing marked is one of the owner's acts
        Assert.All(marked.Values, a => Assert.True(a == SharedAction.Read || Narrowing.Writes.Contains(a)));
        // the sharing routes are the ones of ShareEndpoints, and they are all in the list of IsolationTests, too
        var sharing = Routes().Where(r => r.Endpoint.Metadata.GetMetadata<SharingRoute>() is not null).Select(r => r.Key).Order().ToArray();
        Assert.Equal(11 - 1, sharing.Length);
        Assert.All(sharing, k => Assert.Matches(@"/api/(shares|accounts/\{id:guid\}/shares)", k));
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
        // the owner's side first: a GET route with a real id of the right kind answers (so the probe is not a probe of an id that exists nowhere), and then her rows are measured
        var own = Routes().Where(r => r.Endpoint.Metadata.GetMetadata<SharedRoute>() is null && r.Endpoint.Metadata.GetMetadata<SharingRoute>() is null).ToArray();
        var missing = new List<string>();
        foreach (var r in own.Where(r => r.Method == "GET" && HasId(r.Endpoint) && r.Key != "GET /api/bank/connections/{id:guid}/challenge"))
        {
            var (url, real) = Url(r, ids);
            if (!real) continue;
            var (status, _) = await anna.Get(url);
            if (status != HttpStatusCode.OK) missing.Add($"{r.Key} -> {(int)status}");
        }
        Assert.True(missing.Count == 0, "the probe's ids of the owner are not the right kind for: " + string.Join("; ", missing));
        var before = await SnapshotAsync(anna.Id);

        var bad = new List<string>();
        var probed = 0;
        foreach (var (person, role) in new[] { (w.Editor, "editor"), (w.Viewer, "viewer"), (w.Stranger, "stranger"), (w.Invited, "invited") })
            foreach (var r in own)
            {
                var (url, _) = Url(r, ids);
                var (status, body) = await Send(person, r.Method, url);
                probed++;
                var text = body.ValueKind == JsonValueKind.Undefined ? "" : body.GetRawText();
                if (HasId(r.Endpoint) && (int)status is >= 200 and < 400) bad.Add($"{role} {r.Key} answered {(int)status} for her id");
                if ((int)status >= 500) bad.Add($"{role} {r.Key} answered {(int)status}");
                foreach (var secret in herIds.Select(i => i.ToString()).Concat(canaries).Where(text.Contains)) bad.Add($"{role} {r.Key} shows {secret}");
            }
        Assert.True(bad.Count == 0, string.Join("\n", bad.Distinct()));
        Assert.True(own.Length >= 15, "the probe covered only " + own.Length + " routes");   // what moved to services is held by the probe of the services below (M6a moved the 20 of Vermögen, M6b the 16 of the depot)
        Assert.Equal(before, await SnapshotAsync(anna.Id));
    }

    /// <summary>
    /// The own services of Konten and Buchungen (the routes of 0.x that were not marked) in four roles, with the owner's real ids in the address and in every field of the body (what the two probes above do for the routes that are still
    /// mapped; M7 rebuilds all of it around services). Each answers "not found" or refuses, shows nothing of hers, and her rows stay byte for byte.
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
    private static readonly string[] AnswersWithCounts = ["POST /api/tax/candidates/bulk"];

    [Fact]
    public async Task The_owners_ids_in_every_id_field_of_a_body_are_refused_to_an_editor_a_reader_a_stranger_and_an_invited_person_and_her_rows_stay_byte_for_byte()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        var anna = w.Owner;
        var ids = await ProbeIdsAsync(w);
        var herIds = await IdsOfAsync(anna.Id);
        var canaries = new[] { w.CanaryAccount, w.CanaryPrivate };
        var own = Routes().Where(r => r.Method != "GET" && r.Endpoint.Metadata.GetMetadata<SharedRoute>() is null && r.Endpoint.Metadata.GetMetadata<SharingRoute>() is null).ToArray();
        var withBody = own.Select(r => (Route: r, Body: BodyWithHerIds(r.Handler, ids))).Where(r => r.Body is not null).ToArray();
        // M2 moved the five routes of the import with a body to services (docs/MOVE-1.0.md, decision 9: the probe is rebuilt around services in M7); Ben and Anna hold them in IsolationTests; M6a took the loan and asset bodies the same way
        Assert.True(withBody.Length >= 2, "the second pass found a body with ids in only " + withBody.Length + " routes");
        var before = await SnapshotAsync(anna.Id);
        var bad = new List<string>();
        var notFound = 0;
        var other = new List<string>();
        foreach (var (person, role) in new[] { (w.Editor, "editor"), (w.Viewer, "viewer"), (w.Stranger, "stranger"), (w.Invited, "invited") })
        {
            await app.ConfirmAsync(person);
            foreach (var (r, body) in withBody)
            {
                var (url, _) = Url(r, ids);
                var (status, answer) = await person.SendAsync(new HttpMethod(r.Method), url, body);
                var text = answer.ValueKind == JsonValueKind.Undefined ? "" : answer.GetRawText();
                if ((int)status >= 500) bad.Add($"{role} {r.Key} answered {(int)status}");
                if (status == HttpStatusCode.NotFound) notFound++; else if (role == "stranger") other.Add($"{r.Key} {(int)status} {text}");
                if ((int)status is >= 200 and < 400 && !AnswersWithCounts.Contains(r.Key)) bad.Add($"{role} {r.Key} answered {(int)status} to her ids in the body");
                foreach (var secret in herIds.Select(i => i.ToString()).Concat(canaries).Where(text.Contains)) bad.Add($"{role} {r.Key} shows {secret}");
            }
        }
        Assert.True(bad.Count == 0, string.Join("\n", bad.Distinct()));
        // the routes of Planung (every one answered "not found" for her ids) moved to services in M5, so a smaller share of the routes left looks an id up first: a third, not a half; the services are held by Every_own_service_of_Planung
        Assert.True(notFound >= 4 * withBody.Length / 3, "only " + notFound + " of " + 4 * withBody.Length + " answers looked an id up (the others failed on something else first):\n" + string.Join("\n", other));
        Assert.Equal(before, await SnapshotAsync(anna.Id));
    }

    /// <summary>The body of a route as an object with the owner's real ids in every property whose name ends in Id or Ids (the budget's Accounts too): the kind that the name says. Null for a route without such a body.</summary>
    private static Dictionary<string, object?>? BodyWithHerIds(MethodInfo handler, Dictionary<string, Guid> ids)
    {
        var type = handler.GetParameters().Select(p => p.ParameterType).FirstOrDefault(t => t.Assembly == typeof(Program).Assembly && t.Name.EndsWith("Request"));
        if (type is null) return null;
        Guid Of(string name)
        {
            var n = name.ToLowerInvariant();
            foreach (var (needle, kind) in new[] { ("categor", "categories"), ("merchant", "merchants"), ("collection", "collections"), ("contract", "contracts"), ("account", "accounts"), ("group", "groups"), ("rule", "rules"), ("budget", "budgets"), ("loan", "loans"), ("asset", "assets") })
                if (n.Contains(needle)) return ids[kind];
            return ids["bookings"];
        }
        // what a validator wants besides the ids, so the request gets as far as the lookup of the id
        var plain = new Dictionary<string, object> { ["Name"] = "Probe", ["Kind"] = "current", ["Currency"] = "EUR", ["Amount"] = 1m, ["AnchorOn"] = "2026-11-01", ["AsOf"] = "2026-11-01", ["MatchField"] = "counterparty", ["Pattern"] = "Probe", ["Action"] = "ignore", ["Cycle"] = "monthly", ["Period"] = "monthly" };
        var body = new Dictionary<string, object?>();
        var any = false;
        foreach (var p in type.GetProperties())
        {
            var key = char.ToLowerInvariant(p.Name[0]) + p.Name[1..];
            if (p.Name.EndsWith("Id") || p.Name.EndsWith("Ids") || p.Name == "Accounts")
            {
                any = true;
                body[key] = p.PropertyType == typeof(Guid[]) ? new[] { Of(p.Name) } : p.PropertyType == typeof(string) ? Of(p.Name).ToString() : p.Name == "Id" ? ids["rules"] : Of(p.Name);
            }
            else if (plain.TryGetValue(p.Name, out var value)) body[key] = value;
        }
        return any ? body : null;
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
        // changing, taking back and inviting: the owner's alone (the step-up is fresh for the ones who ask)
        foreach (var p in new[] { ben, carla, invited, dan })
        {
            await app.ConfirmAsync(p);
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
        var change = Guid.NewGuid();
        await app.Db.ExecAsync("insert into contract_price_changes (id, user_id, contract_id, old_amount, new_amount, percent, detected_on, created_at) values ($1, $2, $3, 9.99, 12, 20.12, current_date, now())", None, change, anna.Id, w.Contract);
        return new()
        {
            ["groups"] = group, ["accounts"] = w.Shared, ["bookings"] = w.Booking, ["merchants"] = w.Merchant, ["categories"] = w.Food, ["rules"] = rule, ["collections"] = collection, ["contracts"] = w.Contract, ["budgets"] = budget,
            ["loans"] = loan, ["assets"] = asset, ["imports"] = run, ["price-changes"] = change, ["depots"] = (await anna.OkAsync(anna.Post("/api/accounts", new { name = "Depot " + w.CanaryAccount, kind = "depot", currency = "EUR" }))).GetProperty("id").GetGuid(),
        };
    }

    /// <summary>Whether the route names a row by its id (a year of the tax sorter names none: it answers a person's own rows for it, whoever asks).</summary>
    private static bool HasId(RouteEndpoint e) => e.RoutePattern.Parameters.Any(p => p.ParameterPolicies.Any(policy => policy.Content == "guid"));

    /// <summary>The address of a route with the owner's ids of the right kind in its path and its query. <c>Real</c> says whether every id is the owner's own (a kind without a fixture here gets an id nobody has).</summary>
    private static (string Url, bool Real) Url((RouteEndpoint Endpoint, string Method, string Key, MethodInfo Handler) r, Dictionary<string, Guid> ids)
    {
        var real = true;
        Guid Pick(string path, string name)
        {
            var kind = path.Split('/', StringSplitOptions.RemoveEmptyEntries).Skip(1).FirstOrDefault() ?? "";
            if (path.Contains("/price-changes/")) kind = "price-changes";
            else if (path.StartsWith("/api/depots/") && name == "accountId") kind = "depots";
            else if (name is "valuationId" || path.EndsWith("/rows") || path.Contains("/transfers/rules/") || path.StartsWith("/api/bank/") || kind is "securities" or "trades") { real = false; return Guid.NewGuid(); }
            else if (kind == "accounts" && path.Contains("/shares")) kind = "accounts";
            if (ids.TryGetValue(kind, out var id)) return id;
            real = false;
            return Guid.NewGuid();
        }
        var path = r.Endpoint.RoutePattern.RawText!;
        var url = System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(path, @"\{(\w+):guid\}", m => Pick(path, m.Groups[1].Value).ToString()), @"\{year:int\}", "2026");
        var query = r.Handler.GetParameters()
            .Where(p => r.Endpoint.RoutePattern.GetParameter(p.Name!) is null && (p.ParameterType == typeof(Guid?) || p.ParameterType == typeof(Guid)) && p.Name!.EndsWith("Id"))
            .Select(p => p.Name + "=" + Pick(path, p.Name!).ToString());
        var qs = string.Join("&", query);
        return (qs.Length == 0 ? url : url + "?" + qs, real);
    }

    private static Task<(HttpStatusCode Status, JsonElement Body)> Send(Person p, string method, string url) =>
        method == "GET" ? p.Get(url) : p.SendAsync(new HttpMethod(method), url, method == "DELETE" ? null : new { });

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
