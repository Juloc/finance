using Base.Core;
using Base.Service;
using Finance.Export;
using Finance.Jobs;
using Finance.Logic;
using Finance.Tax;

namespace Finance.Services;

// Analyse › Steuern (M6c): the tax sorter's routes of 0.x as services (ARCHITECTURE 20.6). All of them are the person's own rows only, and all but the switches and the deletion answer "not found, tax.disabled" while the person has the
// assistant switched off: it then has no page, no job and no call, and its rows stay hidden. What a person writes is a real Op.Write over the call's transaction; the reads go through the store's own connections (StoreRead), as the daily
// runner and the job do; deleting the tax data is still an Op.Execute wrapper.

public sealed record TaxYearQuery(int? Year = null);
public sealed record TaxSettingsView(bool Enabled, bool AutoSuggest, IReadOnlyList<int> Years, IReadOnlyList<int> SupportedYears);
public sealed record TaxSettingsChange(bool? Enabled = null, bool? AutoSuggest = null);
public sealed record TaxCatalogItem(string Code, string? Parent, bool NeedsShare);
public sealed record TaxCatalog(int Year, string RuleVersion, IReadOnlyList<TaxCatalogItem> Items);
public sealed record TaxCandidatesQuery(int? Year = null, string? Code = null, string? Status = null, string? Cursor = null, int? Limit = null, bool Similar = true);   // Similar: the count of "Immer so zuordnen" per case; a page that does not show it (the bulk list) leaves it out
public sealed record TaxChange(Guid Id, string? Status = null, string? TaxCode = null, decimal? EligiblePercent = null, string? Note = null, bool? Learn = null);
public sealed record TaxChanged(TaxCandidateDto Candidate, bool Learned);
public sealed record TaxAdd(Guid? BookingId = null, Guid? LineId = null, string? TaxCode = null, decimal? EligiblePercent = null);
public sealed record TaxBulk(Guid[]? Ids = null, string? Action = null);
public sealed record TaxBulkDone(int Changed, int Unchanged);
public sealed record TaxMappings(IReadOnlyList<TaxMappingRow> Items);
public sealed record TaxExportAsk(int? Year = null, string? Format = null, bool? WithSuggestions = null);
public sealed record TaxExported(Guid Id, string Name, string Type, long Bytes, int Rows);
public sealed record TaxDeleted(long Candidates, long Mappings);
public sealed record TaxViewQuery(int? Year = null);
public sealed record TaxGroupQuery(int? Year = null, string Key = "");

/// <summary>What a person decided about a group: all its cases, or the ones in <paramref name="Ids"/>; "confirm", "reject" or "reopen", with it the code and the share, and whether it holds for the suggestions to come.</summary>
public sealed record TaxGroupDecision(int? Year = null, string Key = "", Guid[]? Ids = null, string? Action = null, string? TaxCode = null, decimal? EligiblePercent = null, bool Learn = false);

/// <summary>What was decided and what an undo needs: the moment, the status before, and the code and the share where they were changed. <paramref name="Undo"/> is false when something cannot be brought back (shares that differed, an older rule).</summary>
public sealed record TaxGroupDecided(int Changed, bool Learned, long At, string OldStatus, string? OldCode, decimal? OldPercent, bool Undo);
public sealed record TaxGroupUndo(long At, string Status = "suggested", string? TaxCode = null, decimal? EligiblePercent = null);

/// <summary>What the page of a tax year shows: the switches, the year, its overview, and its cases in groups. Null while the assistant is off.</summary>
public sealed record TaxView(TaxSettingsView Settings, int Year, TaxOverview? Overview, IReadOnlyList<TaxGroup> Groups);

/// <summary>The checks the endpoints of 0.x made, kept as they were.</summary>
internal static class TaxInput
{
    public const int PerHour = 10;
    public const string Disabled = "tax.disabled";

    public static Error Fields(string field, string code) => new(ErrorKind.Invalid, "invalid", "Some fields are not valid.", new Dictionary<string, string> { [field] = code });

    /// <summary>The 404 of a person who switched the assistant off, or null when it is on.</summary>
    public static async Task<Error?> GateAsync(TaxStore store, Guid userId, CancellationToken ct) =>
        (await store.SettingsAsync(userId, ct)).Enabled ? null : Error.NotFound(Disabled, "The tax assistant is switched off.");

    public static Error? Year(int? year) =>
        year is null ? Fields("year", Validator.Required) : GermanyTax.Supports(year.Value) ? null : Error.Invalid("tax.year_unsupported", "There are no rules for this tax year.");

    public static string? Code(Validator v, string? code, bool required)
    {
        if (code is null && !required) return null;
        if (!GermanyTax.Knows(code)) v.Fail("taxCode", code is null ? Validator.Required : Validator.NotValid);
        return code;
    }

    /// <summary>A share between 0 and 100 with at most two decimals.</summary>
    public static decimal? Percent(Validator v, decimal? percent, bool required)
    {
        if (percent is null) { if (required) v.Fail("eligiblePercent", Validator.Required); return null; }
        if (percent is < 0 or > 100 || decimal.Round(percent.Value, 2) != percent) v.Fail("eligiblePercent", Validator.OutOfRange);
        return percent;
    }

    public static TaxSettingsView Settings(TaxSettings s, DateOnly today) => new(s.Enabled, s.AutoSuggest, [.. GermanyTax.Years.Where(y => y <= today.Year).OrderDescending()], GermanyTax.Years);

    /// <summary>The year the page opens on: this year when it has rules, else the newest that has.</summary>
    public static int DefaultYear(DateOnly today) => GermanyTax.Years.Where(y => y <= today.Year).DefaultIfEmpty(GermanyTax.Years.Max()).Max();
}

/// <summary>The two switches (the assistant, and its suggestions once a day) and the years that have rules. Never behind the switch: it is how the person finds out.</summary>
[Tool]
public sealed class ReadTaxSettings(TaxStore store, TimeProvider time) : StoreRead<None, TaxSettingsView>
{
    protected override async ValueTask<Result<TaxSettingsView>> Run(Call<None> c) => TaxInput.Settings(await store.SettingsAsync(c.UserId, c.Ct), DateOnly.FromDateTime(time.GetLocalNow().DateTime));
}

/// <summary>Sets the assistant on or off and its daily suggestions on or off. One of the two at least has to be named.</summary>
[Tool]
public sealed class SetTaxSettings(TaxStore store, TimeProvider time) : Service<TaxSettingsChange, TaxSettingsView>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(TaxSettingsChange input) => input.Enabled is null && input.AutoSuggest is null ? TaxInput.Fields("enabled", Validator.Required) : null;

    protected override async ValueTask<Result<TaxSettingsView>> Run(Call<TaxSettingsChange> c) =>
        TaxInput.Settings(await store.SetSettingsAsync(new TxDb(c.Tx), c.UserId, c.In.Enabled, c.In.AutoSuggest, c.Ct), DateOnly.FromDateTime(time.GetLocalNow().DateTime));
}

/// <summary>The catalogue of tax codes of a year (code, group, whether it usually needs a share) and the version of its rules.</summary>
[Tool]
public sealed class ReadTaxCatalog : Service<TaxYearQuery, TaxCatalog>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override Error? Validate(TaxYearQuery input) => TaxInput.Year(input.Year);

    protected override ValueTask<Result<TaxCatalog>> Run(Call<TaxYearQuery> c) =>
        ValueTask.FromResult<Result<TaxCatalog>>(new TaxCatalog(c.In.Year!.Value, GermanyTax.RuleVersion(c.In.Year.Value), [.. GermanyTax.Catalogue.Select(e => new TaxCatalogItem(e.Code, e.Parent, e.NeedsShare))]));
}

/// <summary>The overview of a tax year: what is confirmed and what is only suggested (never added together), how many cases wait, the figures per code and the checklist of the year.</summary>
[Tool(Main = true)]
public sealed class ReadTaxYear(TaxStore store, TaxService service) : StoreRead<TaxYearQuery, TaxOverview>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override async ValueTask<Result<TaxOverview>> Run(Call<TaxYearQuery> c)
    {
        if (await TaxInput.GateAsync(store, c.UserId, c.Ct) is { } off) return off;
        return await service.OverviewAsync(c.UserId, c.In.Year ?? 0, c.Ct);
    }
}

/// <summary>The cases of a tax year, newest first, one page at a time: each with its booking, the code, the share, the eligible amount, the reason and its status. Filter by code (the group's too) and status.</summary>
[Tool]
public sealed class ReadTaxCandidates(TaxStore store, TaxService service) : StoreRead<TaxCandidatesQuery, Page<TaxCandidateDto>>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override Error? Validate(TaxCandidatesQuery input)
    {
        if (TaxInput.Year(input.Year) is { } bad) return bad;
        if (input.Code is not null && !GermanyTax.Knows(input.Code)) return TaxInput.Fields("code", Validator.NotValid);
        if (input.Status is not null && !TaxService.Statuses.Contains(input.Status)) return TaxInput.Fields("status", Validator.NotValid);
        return null;
    }

    protected override async ValueTask<Result<Page<TaxCandidateDto>>> Run(Call<TaxCandidatesQuery> c)
    {
        if (await TaxInput.GateAsync(store, c.UserId, c.Ct) is { } off) return off;
        var page = PageRequest.From(c.In.Limit, c.In.Cursor);
        return await service.ListAsync(c.UserId, new TaxFilter(c.In.Year!.Value, c.In.Code, c.In.Status is null ? null : [c.In.Status]), page.Cursor, page.Limit, c.Ct, c.In.Similar);
    }
}

/// <summary>One case by its id, for its page (which does not show the count of "Immer so zuordnen", so it is not counted).</summary>
[NoTool("feeds the page of one case; the tool lists the cases")]
public sealed class ReadTaxCandidate(TaxStore store, TaxService service) : StoreRead<ById, TaxCandidateDto>
{
    protected override async ValueTask<Result<TaxCandidateDto>> Run(Call<ById> c)
    {
        if (await TaxInput.GateAsync(store, c.UserId, c.Ct) is { } off) return off;
        return await store.GetAsync(c.UserId, c.In.Id, c.Ct) is { } found ? await service.DtoAsync(c.UserId, found, c.Ct, withSimilar: false) : Error.NotFound();
    }
}

/// <summary>Everything the page of a tax year shows in one call (decision 7): the switches and, while the assistant is on, the overview and the cases in groups.</summary>
// stopgap (move to base 1.0): see the head of this file
[NoTool("feeds the page; the tools read the overview and the cases one by one")]
public sealed class ReadTaxView(TaxStore store, TaxService service, TimeProvider time) : StoreRead<TaxViewQuery, TaxView>
{
    protected override Error? Validate(TaxViewQuery input) => input.Year is null ? null : TaxInput.Year(input.Year);

    protected override async ValueTask<Result<TaxView>> Run(Call<TaxViewQuery> c)
    {
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var settings = TaxInput.Settings(await store.SettingsAsync(c.UserId, c.Ct), today);
        var year = c.In.Year ?? TaxInput.DefaultYear(today);
        if (!settings.Enabled) return new TaxView(settings, year, null, []);
        var overview = await service.OverviewAsync(c.UserId, year, c.Ct);
        return overview.Ok ? new TaxView(settings, year, overview.Value, await service.GroupsAsync(c.UserId, year, c.Ct)) : overview.Error!;
    }
}

/// <summary>The cases of a year that are decided together (one merchant, one code, one status), with their bookings.</summary>
[NoTool("feeds the page; the tools read the cases one by one")]
public sealed class ReadTaxGroup(TaxStore store, TaxService service) : StoreRead<TaxGroupQuery, TaxGroupView>
{
    protected override Error? Validate(TaxGroupQuery input) => TaxInput.Year(input.Year);

    protected override async ValueTask<Result<TaxGroupView>> Run(Call<TaxGroupQuery> c)
    {
        if (await TaxInput.GateAsync(store, c.UserId, c.Ct) is { } off) return off;
        return await service.GroupAsync(c.UserId, c.In.Year!.Value, c.In.Key, c.Ct) is { } found ? found : Error.NotFound();
    }
}

/// <summary>Decides a group, or the chosen cases of it, at once.</summary>
[NoTool("the tool decides cases by their ids: BulkTaxCandidates")]
public sealed class DecideTaxGroup(TaxStore store, TaxService service, TimeProvider time) : Service<TaxGroupDecision, TaxGroupDecided>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(TaxGroupDecision input) => TaxInput.Year(input.Year);

    protected override async ValueTask<Result<TaxGroupDecided>> Run(Call<TaxGroupDecision> c)
    {
        if (await TaxInput.GateAsync(store, c.UserId, c.Ct) is { } off) return off;
        var v = new Validator();
        var action = v.OneOf("action", c.In.Action, ["confirm", "reject", "reopen"]);
        var code = TaxInput.Code(v, c.In.TaxCode, false);
        var percent = TaxInput.Percent(v, c.In.EligiblePercent, false);
        if (v.Error is { } error) return error;
        if (await service.GroupAsync(c.UserId, c.In.Year!.Value, c.In.Key, c.Ct) is not { } found) return Error.NotFound();
        var ids = found.Items.Select(i => i.Id).Where(id => c.In.Ids is null || c.In.Ids.Contains(id)).ToList();
        if (ids.Count == 0) return TaxInput.Fields("ids", Validator.Required);
        // whole milliseconds: the undo of the message names the moment in an address
        var at = time.GetUtcNow().ToUnixTimeMilliseconds();
        var done = await store.DecideAsync(new TxDb(c.Tx), c.UserId, ids, action switch { "confirm" => "confirmed", "reject" => "rejected", _ => "suggested" }, code, percent, c.In.Learn, DateTimeOffset.FromUnixTimeMilliseconds(at), c.Ct);
        if (!done.Ok) return done.Error!;
        var g = found.Group;
        return new TaxGroupDecided(done.Value.Changed, done.Value.Learned, at, g.Status, code is null || code == g.Code ? null : g.Code, percent is null || percent == g.Percent ? null : g.Percent,
            action != "reopen" && !done.Value.Replaced && (percent is null || g.Percent is not null));
    }
}

/// <summary>"Rückgängig" of the message after a decision: the cases decided at that moment are as before.</summary>
[NoTool("the undo of the message after a decision; the tool reopens cases by their ids")]
public sealed class UndoTaxGroup(TaxStore store) : Service<TaxGroupUndo, int>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<int>> Run(Call<TaxGroupUndo> c)
    {
        if (await TaxInput.GateAsync(store, c.UserId, c.Ct) is { } off) return off;
        var v = new Validator();
        var code = TaxInput.Code(v, c.In.TaxCode, false);
        var percent = TaxInput.Percent(v, c.In.EligiblePercent, false);
        if (c.In.At is < 0 or > 253_402_300_799_999) v.Fail("at", Validator.OutOfRange);
        var status = v.OneOf("status", c.In.Status, ["suggested", "confirmed", "rejected"]);
        if (v.Error is { } error) return error;
        return await store.UndoAsync(new TxDb(c.Tx), c.UserId, DateTimeOffset.FromUnixTimeMilliseconds(c.In.At), status!, code, percent, c.Ct);
    }
}

/// <summary>"Jahr prüfen": starts the rules over a year as a job beside the request (the person's scan lock is taken here, so a second run is answered at once and released when the job ends). Its id leads to the page that shows the progress.</summary>
// Op.Execute: it starts work that outlives the request and holds no connection of it
[Tool]
public sealed class StartTaxCheck(TaxStore store, TaxService service, JobRegistry jobs) : Service<TaxYearQuery, Guid>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override Error? Validate(TaxYearQuery input) => TaxInput.Year(input.Year);

    protected override async ValueTask<Result<Guid>> Run(Call<TaxYearQuery> c)
    {
        if (await TaxInput.GateAsync(store, c.UserId, c.Ct) is { } off) return off;
        var hold = await store.TryHoldAsync(c.UserId, c.Ct);
        if (hold is null) return Error.Conflict("tax.running", "A tax run of yours is running.");
        var (user, year, id) = (c.UserId, c.In.Year!.Value, Ids.New());
        var started = jobs.Start(user, id, async (progress, ct) =>
        {
            await using (hold)
            {
                var done = await service.AnalyseAsync(user, year, true, ct, progress);
                return done.Ok ? new JobEnd("done", done.Value) : JobEnd.Failed(done.Error!);
            }
        });
        if (started) return id;
        await hold.DisposeAsync();
        return Error.TooMany(5);
    }
}

/// <summary>What a person decided about a case: the status, and with it the code, the share and the note; "learn" makes the decision a rule for the suggestions to come (never for a case already decided).</summary>
[Tool]
public sealed class ChangeTaxCandidate(TaxStore store, TaxService service) : Service<TaxChange, TaxChanged>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false, ForeignText = true };

    protected override async ValueTask<Result<TaxChanged>> Run(Call<TaxChange> c)
    {
        if (await TaxInput.GateAsync(store, c.UserId, c.Ct) is { } off) return off;
        var v = new Validator();
        var status = c.In.Status is null ? null : v.OneOf("status", c.In.Status, TaxService.Statuses);
        var code = TaxInput.Code(v, c.In.TaxCode, false);
        var percent = TaxInput.Percent(v, c.In.EligiblePercent, false);
        var note = c.In.Note is null ? null : v.OptionalText("note", c.In.Note, 500);
        if (v.Error is { } error) return error;
        var w = new TxDb(c.Tx);
        var changed = await store.ChangeAsync(w, c.UserId, c.In.Id, new(status, code, percent, note, c.In.Learn == true), c.Ct);
        return changed.Ok ? new TaxChanged(await service.DtoAsync(c.UserId, changed.Value.Candidate, c.Ct, w: w), changed.Value.Learned) : changed.Error!;
    }
}

/// <summary>Adds a booking (or one line of a split booking) the rules missed as a confirmed case, by hand: a code and a share. It has to be a booked, counted expense of a year with rules.</summary>
[Tool]
public sealed class AddTaxCandidate(TaxStore store, TaxService service) : Service<TaxAdd, TaxCandidateDto>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false, ForeignText = true };

    protected override async ValueTask<Result<TaxCandidateDto>> Run(Call<TaxAdd> c)
    {
        if (await TaxInput.GateAsync(store, c.UserId, c.Ct) is { } off) return off;
        var v = new Validator();
        if (c.In.BookingId is null) v.Fail("bookingId", Validator.Required);
        var code = TaxInput.Code(v, c.In.TaxCode, true);
        var percent = TaxInput.Percent(v, c.In.EligiblePercent, true);
        if (v.Error is { } error) return error;
        var w = new TxDb(c.Tx);
        var made = await store.AddManualAsync(w, c.UserId, c.In.BookingId!.Value, c.In.LineId, code!, percent!.Value, c.Ct);
        return made.Ok ? await service.DtoAsync(c.UserId, made.Value, c.Ct, w: w) : made.Error!;
    }
}

/// <summary>Confirms or rejects several cases at once (at most 500): how many changed and how many were already so or are not the person's. No mapping is learned.</summary>
[Tool]
public sealed class BulkTaxCandidates(TaxStore store) : Service<TaxBulk, TaxBulkDone>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<TaxBulkDone>> Run(Call<TaxBulk> c)
    {
        if (await TaxInput.GateAsync(store, c.UserId, c.Ct) is { } off) return off;
        var v = new Validator();
        var action = v.OneOf("action", c.In.Action, ["confirm", "reject"]);
        if (c.In.Ids is not { Length: > 0 } || c.In.Ids.Length > TaxStore.MaxBulk) v.Fail("ids", Validator.OutOfRange);
        if (v.Error is { } error) return error;
        var (changed, unchanged) = await store.BulkAsync(new TxDb(c.Tx), c.UserId, [.. c.In.Ids!.Distinct()], action == "confirm" ? "confirmed" : "rejected", c.Ct);
        return new TaxBulkDone(changed, unchanged);
    }
}

/// <summary>What the sorter learned from the person's decisions (always as this code, never suggest again), each with the name it is about.</summary>
[Tool]
public sealed class ReadTaxMappings(TaxStore store) : StoreRead<None, TaxMappings>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override async ValueTask<Result<TaxMappings>> Run(Call<None> c)
    {
        if (await TaxInput.GateAsync(store, c.UserId, c.Ct) is { } off) return off;
        return new TaxMappings(await store.MappingRowsAsync(c.UserId, c.Ct));
    }
}

/// <summary>Makes the sorter forget one thing it learned.</summary>
[Tool]
public sealed class DeleteTaxMapping(TaxStore store) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        if (await TaxInput.GateAsync(store, c.UserId, c.Ct) is { } off) return off;
        return await store.DeleteMappingAsync(new TxDb(c.Tx), c.UserId, c.In.Id, c.Ct) ? new None() : Error.NotFound();
    }
}

/// <summary>
/// The file of a tax year (CSV or JSON, the confirmed cases and, when asked, the suggestions, marked as such). The proof that it is the person is asked (AUTH-15); ten an hour, audited without amounts. The file is written to the
/// disk once, kept ten minutes (or until it is sent) under the id this answers, and offered by the page that answers a file (<c>/settings/data/export/{id}/file</c>).
/// </summary>
[Tool]
public sealed class ExportTaxYear(TaxStore store, TaxService service, ExportLimiter limiter, JobRegistry jobs, TimeProvider time) : Service<TaxExportAsk, TaxExported>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<TaxExported>> Run(Call<TaxExportAsk> c)
    {
        var who = c.UserId;
        if (await TaxInput.GateAsync(store, who, c.Ct) is { } off) return off;
        var v = new Validator();
        var format = v.OneOf("format", c.In.Format, ["csv", "json"]);
        if (v.Error is { } error) return error;
        if (TaxInput.Year(c.In.Year) is { } bad) return bad;
        var year = c.In.Year!.Value;
        if (limiter.Try(who, TaxInput.PerHour, "tax") is > 0 and var wait) return new Error(ErrorKind.TooMany, "tax.export_rate_limited", "Too many exports. Try again later.", RetryAfter: wait);
        var (lines, confirmed, suggested) = await service.ExportLinesAsync(who, year, c.In.WithSuggestions == true, c.Ct);
        await store.AuditAsync(who, "tax.exported", new Dictionary<string, string> { ["year"] = year.ToString(), ["format"] = format, ["rows"] = lines.Count.ToString() }, c.Ct);
        var name = $"steuern-{year}-{time.GetUtcNow():yyyy-MM-dd}";
        var (bytes, type, extension) = format == "csv" ? (TaxExport.Csv(lines), ExportDownload.Csv, ".csv") : (TaxExport.Json(year, lines, confirmed, suggested), "application/json", ".json");
        var id = Ids.New();
        var path = Path.Combine(Path.GetTempPath(), "finanzen-export-tax-" + id.ToString("N"));
        await File.WriteAllBytesAsync(path, bytes, c.Ct);
        jobs.Begin(who, id).Complete("file", new ExportDownload(path, name + extension, bytes.Length) { ContentType = type });
        if (jobs.Find(who, id) is null) { File.Delete(path); return Error.TooMany(60); }       // the registry holds twenty things of a person at most
        return new TaxExported(id, name + extension, type, bytes.Length, lines.Count);
    }
}

/// <summary>"Steuerdaten löschen": the person's cases and what was learned, nothing else (the switches stay, so a person who switched the assistant off does not find it on again). Not behind the switch: it is how a person who switched the assistant off removes what it kept.</summary>
[NoTool("deleting the tax data is the person's own, after the second factor")]
public sealed class DeleteTaxData(TaxStore store) : StoreWrite<None, TaxDeleted>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write);

    protected override async ValueTask<Result<TaxDeleted>> Write(Call<None> c)
    {
        var (candidates, mappings) = await store.DeleteAllAsync(c.UserId, c.Ct);
        return new TaxDeleted(candidates, mappings);
    }
}
