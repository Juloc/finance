using Base.Core;
using Base.Web;
using Base.Web.Auth;
using Finance.Balances;
using Finance.Shares;
using Finance.Transfers;

namespace Finance.Accounts;

public sealed record GroupRequest(string? Name);
public sealed record AccountRequest(string? Name, string? Kind, string? Institution, string? Currency, Guid? GroupId, bool? InNetWorth, Guid? CountsAsId, string? Iban);
public sealed record BalanceRequest(decimal? Amount, string? Currency, DateOnly? AsOf, string? Note);

public sealed record BalanceDto(Guid Id, string Amount, string Currency, string Type, string Meaning, DateOnly AsOf, DateTimeOffset CapturedAt);

/// <summary>An account in the list: its fields, the headline balance with what it means, and the current balance in every currency it holds.</summary>
public sealed record AccountDto(
    Guid Id, Guid? GroupId, string Kind, string Name, string Institution, string Currency, string? IbanLast4, string Source,
    bool IsActive, bool InNetWorth, Guid? CountsAsId, BalanceDto? Balance, IReadOnlyList<BalanceDto> Balances);

/// <summary>
/// The groups, the accounts and their balances. Every handler takes the person from the session (the guard checked it, SEC-03), checks the input
/// with a <see cref="Validator"/> (FORM-02) and answers with the value or an <see cref="Error"/>. An id of somebody else is "not found", never "forbidden".
/// </summary>
internal static class AccountEndpoints
{
    private const int MaxGroupName = 60, MaxName = 100, MaxInstitution = 100, MaxNote = 2000;

    public static void MapAccounts(this IEndpointRouteBuilder app)
    {
        // the lists of a person are short, so a page holds as many rows as the server allows unless the page asks for fewer (LIST-01)
        app.MapGet("/api/groups", async (int? limit, string? cursor, HttpContext ctx, AccountGroupStore groups) =>
            await groups.ListAsync(ctx.Person().UserId, PageRequest.From(limit ?? PageRequest.MaxLimit, cursor), ctx.RequestAborted));

        app.MapPost("/api/groups", async (GroupRequest body, HttpContext ctx, AccountGroupStore groups) =>
        {
            var v = new Validator();
            var name = v.Text("name", body.Name, MaxGroupName);
            if (v.Error is { } error) return error.ToHttp();
            return Results.Ok(await groups.CreateAsync(ctx.Person().UserId, name, ctx.RequestAborted));
        });

        app.MapPut("/api/groups/{id:guid}", async (Guid id, GroupRequest body, HttpContext ctx, AccountGroupStore groups) =>
        {
            var v = new Validator();
            var name = v.Text("name", body.Name, MaxGroupName);
            if (v.Error is { } error) return error.ToHttp();
            return await groups.RenameAsync(ctx.Person().UserId, id, name, ctx.RequestAborted) is { } group ? Results.Ok(group) : Error.NotFound().ToHttp();
        });

        app.MapDelete("/api/groups/{id:guid}", async (Guid id, HttpContext ctx, AccountGroupStore groups) =>
            (await groups.DeleteAsync(ctx.Person().UserId, id, ctx.RequestAborted)).ToHttp());

        // the person's own accounts, page by page; the first page also carries "geteilt mit mir": accounts of other people that were shared and accepted, which are listed apart and
        // never added to anything of the person's own (ARCHITECTURE 17.2)
        app.MapGet("/api/accounts", async (int? limit, string? cursor, HttpContext ctx, AccountStore accounts, BalanceStore balances, SharedReadStore shared) =>
        {
            var userId = ctx.Person().UserId;
            var page = await accounts.ListAsync(userId, PageRequest.From(limit ?? PageRequest.MaxLimit, cursor), ctx.RequestAborted);
            var latest = (await balances.LatestDayAsync(userId, [.. page.Items.Select(a => a.Id)], ctx.RequestAborted)).ToLookup(b => b.AccountId);
            var items = page.Items.Select(a => ToDto(a, CurrentBalance.Choose(latest[a.Id], a.Currency))).ToList();
            return Results.Ok(new { items, next = page.Next, shared = cursor is null ? await shared.AccountsAsync(userId, ctx.RequestAborted) : new List<SharedAccountDto>() });
        }).SharedAction(SharedAction.Read);

        // the sums of the groups in the report currency, with what they leave out (ARCHITECTURE 15.2); the per-currency figures of the accounts stay beside them
        app.MapGet("/api/accounts/totals", async (string? currency, HttpContext ctx, AccountTotals totals) =>
        {
            var v = new Validator();
            if (currency is not null && (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper))) v.Fail("currency", Validator.NotValid);
            return v.Error is { } error ? error.ToHttp() : Results.Ok(await totals.ForAsync(ctx.Person().UserId, currency, ctx.RequestAborted));
        });

        app.MapPost("/api/accounts", async (AccountRequest body, HttpContext ctx, AccountStore accounts, AccountGroupStore groups) =>
        {
            var userId = ctx.Person().UserId;
            var v = new Validator();
            var currency = MoneyJson.Currency(v, body.Currency);
            if (Fields(v, body, body.GroupId ?? (await groups.DefaultAsync(userId, ctx.RequestAborted)).Id) is not { } fields) return v.Error!.ToHttp();
            return (await accounts.CreateManualAsync(userId, fields, currency, ctx.RequestAborted)).ToHttp(a => Results.Ok(a));
        });

        app.MapPut("/api/accounts/{id:guid}", async (Guid id, AccountRequest body, HttpContext ctx, AccountStore accounts, AccountGroupStore groups, TransferService transfers) =>
        {
            var userId = ctx.Person().UserId;
            var v = new Validator();
            if (body.CountsAsId == id) v.Fail("countsAsId", Validator.NotValid);
            if (Fields(v, body, body.GroupId ?? (await groups.DefaultAsync(userId, ctx.RequestAborted)).Id) is not { } fields) return v.Error!.ToHttp();
            var updated = await accounts.UpdateAsync(userId, id, fields, ctx.RequestAborted);
            // an account that got its reference can now be found as the other leg of a transfer: look for the pairs it makes possible
            if (updated.Ok && body.Iban is { Length: > 0 }) await transfers.DetectAfterAsync(userId, [id]);
            return updated.ToHttp(a => Results.Ok(a));
        });

        app.MapPost("/api/accounts/{id:guid}/hide", async (Guid id, HttpContext ctx, AccountStore accounts) =>
            await accounts.SetActiveAsync(ctx.Person().UserId, id, false, ctx.RequestAborted) is { } account ? Results.Ok(account) : Error.NotFound().ToHttp());

        app.MapPost("/api/accounts/{id:guid}/show", async (Guid id, HttpContext ctx, AccountStore accounts) =>
            await accounts.SetActiveAsync(ctx.Person().UserId, id, true, ctx.RequestAborted) is { } account ? Results.Ok(account) : Error.NotFound().ToHttp());

        app.MapDelete("/api/accounts/{id:guid}", async (Guid id, HttpContext ctx, AccountStore accounts) =>
            (await accounts.DeleteManualAsync(ctx.Person().UserId, id, ctx.RequestAborted)).ToHttp());

        // a figure the person enters, on any of their accounts: an import that cannot know a balance must never leave the account without one (P0-4)
        app.MapPost("/api/accounts/{id:guid}/balances", async (Guid id, BalanceRequest body, HttpContext ctx, BalanceStore balances, TimeProvider time) =>
        {
            var v = new Validator();
            var money = MoneyJson.Read(v, body.Amount, body.Currency);
            if (body.AsOf is not { } asOf) v.Fail("asOf", Validator.Required);
            else if (asOf > DateOnly.FromDateTime(time.GetLocalNow().DateTime)) v.Fail("asOf", "balance.future");
            var note = v.OptionalText("note", body.Note, MaxNote, multiline: true);
            if (v.Error is { } error) return error.ToHttp();
            return (await balances.AddEnteredAsync(ctx.Person().UserId, id, money!, body.AsOf!.Value, note, ctx.RequestAborted)).ToHttp(b => Results.Ok(ToDto(b)));
        });
    }

    /// <summary>The owner fields of a request, or null when anything recorded in <paramref name="v"/> is wrong. Without a group named, the account is in the default group.</summary>
    private static AccountFields? Fields(Validator v, AccountRequest body, Guid groupId)
    {
        var name = v.Text("name", body.Name, MaxName);
        var kind = v.OneOf("kind", body.Kind, AccountStore.Kinds);
        var institution = v.OptionalText("institution", body.Institution, MaxInstitution);
        // a reference is an IBAN or an account number: letters and digits, spaces ignored; it is turned into a token at once and never stored
        var iban = body.Iban is null ? null : IbanToken.Normalise(body.Iban);
        if (iban is { Length: > 0 } && (iban.Length is < 8 or > 34 || !iban.All(char.IsAsciiLetterOrDigit))) v.Fail("iban", Validator.NotValid);
        return v.Ok ? new AccountFields(name, kind, institution, groupId, body.InNetWorth ?? true, body.CountsAsId, iban) : null;
    }

    private static AccountDto ToDto(Account a, CurrentBalances current) => new(
        a.Id, a.GroupId, a.Kind, a.Name, a.Institution, a.Currency, a.IbanLast4, a.Source, a.IsActive, a.InNetWorth, a.CountsAsId,
        current.Headline is { } headline ? ToDto(headline) : null, [.. current.PerCurrency.Select(ToDto)]);

    private static BalanceDto ToDto(Balance b) => new(b.Id, MoneyJson.Text(b.Amount), b.Currency, b.Type, CurrentBalance.Meaning(b.Type), b.AsOf, b.CapturedAt);
}
