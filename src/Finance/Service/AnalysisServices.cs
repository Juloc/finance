using Finance.Jobs;
using Finance.Export;
using Finance.Audit;
using System.Globalization;
using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Accounts;
using Finance.Analysis;
using Finance.Categories;
using Finance.Collections;
using Npgsql;

namespace Finance.Services;

// Analyse › Auswertung (M6c): the analysis of 0.x as a service. The figures chain through stores that open their own connections (cells, categories, rates), so the reads are Op.Execute wrappers (stopgap of the move: they
// become Op.Read when the cells and the rate book read over the request's connection, with M7). A person's accounts and collection are the person's own or "not found" (DATA-03); shared accounts are never part of it (17.2).

/// <summary>What the analysis asks: the period (a kind and the day that holds it, or a custom range), the accounts and the collection it is narrowed to, whether the period before is read, and the currency of the figures.</summary>
public sealed record AnalysisAsk(string? Period = null, DateOnly? At = null, DateOnly? From = null, DateOnly? To = null, Guid[]? Accounts = null, Guid? Collection = null, bool? Compare = null, string? Currency = null);

/// <summary>The check of the question that the endpoint of 0.x made, kept as it was: a wrong field is named, a day outside the plan window would be centuries of buckets.</summary>
internal static class AnalysisInput
{
    public const string NoPayDay = "analysis.no_pay_day";

    public static Error? Check(AnalysisAsk q, DateOnly today)
    {
        var v = new Validator();
        var kind = v.OneOf("period", q.Period ?? "month", Periods.Kinds);
        if (q.Currency is not null && (q.Currency.Length != 3 || !q.Currency.All(char.IsAsciiLetterUpper))) v.Fail("currency", Validator.NotValid);
        if (q.Accounts is { Length: > 50 }) v.Fail("accounts", Validator.OutOfRange);
        if (q.Accounts is not null && q.Accounts.Contains(Guid.Empty)) v.Fail("accounts", Validator.NotValid);
        foreach (var (field, day) in new[] { ("at", q.At), ("from", q.From), ("to", q.To) }) PlanDates.Check(v, field, day, today);
        if (kind == "custom" && (q.From is null || q.To is null)) v.Fail(q.From is null ? "from" : "to", Validator.Required);
        else if (q.From is { } f && q.To is { } t && t < f) v.Fail("to", Validator.OutOfRange);
        return v.Error;
    }

    /// <summary>The accounts and the collection of the question must be the person's own: anything else is "not found", whichever of them it is.</summary>
    public static async Task<Error?> OwnedAsync(AnalysisAsk q, Guid userId, AccountStore accounts, CollectionExists collections, CancellationToken ct)
    {
        if (q.Accounts is { Length: > 0 } ids)
        {
            var wanted = ids.Distinct().ToArray();
            if ((await accounts.AllAsync(userId, ct)).Count(a => wanted.Contains(a.Id)) != wanted.Length) return Error.NotFound();
        }
        if (q.Collection is { } c && !await collections.ExistsAsync(userId, c, ct)) return Error.NotFound();
        return null;
    }

    public static AnalysisQuery Query(AnalysisAsk q) =>
        new(q.Period ?? "month", q.At, q.From, q.To, q.Accounts is { Length: > 0 } ? [.. q.Accounts.Distinct()] : null, q.Collection, q.Compare != false, q.Currency);
}

/// <summary>
/// The analysis of a period in one answer: income, spending, what was set aside and the savings rate with their change against the period before, the months (or days) of the period, the spending by category as a tree and by merchant, and
/// how many pending bookings were left out. A total that lacks a rate says so and has no change. A pay cycle without an income contract is an error on the field <c>period</c>.
/// </summary>
// stopgap (move to base 1.0): the cells, the categories and the rate book are read on their own connections; M7 makes this an Op.Read
[Tool(Main = true)]
public sealed class ReadAnalysis(AnalysisService analysis, AccountStore accounts, CollectionExists collections, TimeProvider time) : StoreRead<AnalysisAsk, AnalysisAnswer>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override Error? Validate(AnalysisAsk input) => AnalysisInput.Check(input, AnalysisService.Today(time));

    protected override async ValueTask<Result<AnalysisAnswer>> Run(Call<AnalysisAsk> c)
    {
        if (await AnalysisInput.OwnedAsync(c.In, c.UserId, accounts, collections, c.Ct) is { } stranger) return stranger;
        if (await analysis.AnalyzeAsync(c.UserId, AnalysisInput.Query(c.In), c.Ct) is { } answer) return answer;
        var v = new Validator();
        v.Fail("period", AnalysisInput.NoPayDay);
        return v.Error!;
    }
}

/// <summary>One merchant, or a category with the ones under it.</summary>
public sealed record ThingAsk(Guid? Merchant = null, Guid[]? Categories = null);

/// <summary>The last twelve months of a merchant or a category, for its page.</summary>
// stopgap (move to base 1.0): see ReadAnalysis
[NoTool("feeds the pages of a merchant and a category; the tool reads the analysis or the bookings")]
public sealed class ReadThingMonths(AnalysisService analysis) : StoreRead<ThingAsk, ThingMonths>
{
    protected override async ValueTask<Result<ThingMonths>> Run(Call<ThingAsk> c) => await analysis.ThingAsync(c.UserId, c.In.Merchant, c.In.Categories ?? (c.In.Merchant is null ? [] : null), c.Ct);
}

/// <summary>What a collection was spent on, for its page.</summary>
// stopgap (move to base 1.0): see ReadAnalysis
[NoTool("feeds the page of a collection; the tool reads the analysis of a collection")]
public sealed class ReadCollectionParts(AnalysisService analysis) : StoreRead<ById, CollectionParts>
{
    protected override async ValueTask<Result<CollectionParts>> Run(Call<ById> c) => await analysis.CollectionPartsAsync(c.UserId, c.In.Id, c.Ct);
}

/// <summary>A name the page of the analysis writes: of an account, a merchant or the collection it is narrowed to.</summary>
public sealed record AnalysisName(Guid Id, string Name);

/// <summary>An account the figures can be narrowed to, with its bank and what it is.</summary>
public sealed record AnalysisAccount(Guid Id, string Name, string Bank, string Kind);

/// <summary>What the page of Auswertung shows: the answer (null when the period cannot be made, say a pay cycle without an income contract), and the names of what the answer points at.</summary>
public sealed record AnalysisView(AnalysisLookData? Look, string? Problem, IReadOnlyList<Category> Categories, IReadOnlyList<AnalysisName> Merchants, IReadOnlyList<AnalysisName> Accounts, string? CollectionName);

/// <summary>The page Auswertung as one read: the figures and the names it needs (categories, merchants, the person's accounts for the filter, the collection) in one call.</summary>
// stopgap (move to base 1.0): see ReadAnalysis
[NoTool("feeds the page; the tool reads the analysis, the categories, the merchants and the accounts one by one")]
public sealed class ReadAnalysisView(AnalysisService analysis, AccountStore accounts, CollectionExists collections, CategoryStore categories, NpgsqlDataSource db, TimeProvider time) : StoreRead<AnalysisAsk, AnalysisView>
{
    protected override Error? Validate(AnalysisAsk input) => AnalysisInput.Check(input, AnalysisService.Today(time));

    protected override async ValueTask<Result<AnalysisView>> Run(Call<AnalysisAsk> c)
    {
        if (await AnalysisInput.OwnedAsync(c.In, c.UserId, accounts, collections, c.Ct) is { } stranger) return stranger;
        var all = await categories.ListAsync(c.UserId, c.Ct);
        var look = await analysis.LookAsync(c.UserId, AnalysisInput.Query(c.In), all, c.Ct);
        var mine = (await accounts.AllAsync(c.UserId, c.Ct)).Where(a => a.IsActive).Select(a => new AnalysisName(a.Id, a.Name)).ToList();
        var merchantIds = look is null ? [] : look.Categories.SelectMany(x => x.Merchants).Select(m => m.Id).Concat(look.Merchants.Select(m => m.Id)).Concat(look.Changes.Select(m => m.Reason?.Merchant)).Concat(look.Income.Select(i => i.Merchant)).Where(id => id is not null).Select(id => id!.Value).Distinct().ToArray();
        var merchants = merchantIds.Length == 0 ? [] : await db.QueryAsync("select id, name from merchants where user_id = $1 and id = any($2)", r => new AnalysisName(r.GetGuid(0), r.GetString(1)), c.Ct, c.UserId, merchantIds);
        var collection = c.In.Collection is { } id ? await db.ScalarAsync<string?>("select name from collections where user_id = $1 and id = $2", c.Ct, c.UserId, id) : null;
        return new AnalysisView(look, look is null ? AnalysisInput.NoPayDay : null, all, merchants, mine, collection);
    }
}

/// <summary>The person's active accounts, for the list the figures are narrowed to: one read, not the whole analysis.</summary>
[NoTool("feeds the page; the tool for the accounts lists them")]
public sealed class ReadAnalysisAccounts(AccountStore accounts) : StoreRead<None, AnalysisAccount[]>
{
    protected override async ValueTask<Result<AnalysisAccount[]>> Run(Call<None> c)
    {
        AnalysisAccount[] mine = [.. (await accounts.AllAsync(c.UserId, c.Ct)).Where(a => a.IsActive).Select(a => new AnalysisAccount(a.Id, a.Name, a.Institution, a.Kind))];
        return mine;
    }
}

public sealed record AnalysisExported(Guid Id, string Name, int Rows);

/// <summary>
/// The file of the period Auswertung shows (CSV): the booked rows its figures count, of the person alone. Ten an hour, audited without amounts; kept and sent like the tax export (<c>/settings/data/export/{id}/file</c>).
/// </summary>
[NoTool("a file for the person to fetch; the figures are read by the analysis")]
public sealed class ExportAnalysis(AnalysisService analysis, AccountStore accounts, CollectionExists collections, ExportLimiter limiter, JobRegistry jobs, AppAuditStore audit, NpgsqlDataSource db, TimeProvider time) : Service<AnalysisAsk, AnalysisExported>
{
    private const int PerHour = 10;

    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<AnalysisExported>> Run(Call<AnalysisAsk> c)
    {
        var who = c.UserId;
        if (AnalysisInput.Check(c.In, AnalysisService.Today(time)) is { } invalid) return invalid;
        if (await AnalysisInput.OwnedAsync(c.In, who, accounts, collections, c.Ct) is { } stranger) return stranger;
        if (limiter.Try(who, PerHour, "analysis") is > 0 and var wait) return new Error(ErrorKind.TooMany, "analysis.export_rate_limited", "Too many exports. Try again later.", RetryAfter: wait);
        if (await analysis.ExportAsync(who, AnalysisInput.Query(c.In), c.Ct) is not var (bytes, range, rows))
        {
            var v = new Validator();
            v.Fail("period", AnalysisInput.NoPayDay);
            return v.Error!;
        }
        await db.InTransactionAsync((conn, tx) => audit.AddAsync(conn, tx, who, "analysis.exported", null, new Dictionary<string, string> { ["rows"] = rows.ToString(CultureInfo.InvariantCulture) }, c.Ct), c.Ct);
        var name = $"analyse-{range.From:yyyy-MM-dd}-{range.Through:yyyy-MM-dd}.csv";
        var id = Ids.New();
        var path = Path.Combine(Path.GetTempPath(), "finanzen-export-analysis-" + id.ToString("N") + ".csv");
        await File.WriteAllBytesAsync(path, bytes, c.Ct);
        jobs.Begin(who, id).Complete("file", new ExportDownload(path, name, bytes.Length) { ContentType = ExportDownload.Csv });
        if (jobs.Find(who, id) is null) { File.Delete(path); return Error.TooMany(60); }       // the registry holds twenty things of a person at most
        return new AnalysisExported(id, name, rows);
    }
}
