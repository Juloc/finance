using Base.Core;
using Base.Ocr;
using Base.Service;
using Finance.Accounts;
using Finance.Audit;
using Finance.Depot;
using Finance.Imports;
using Finance.Logic;

namespace Finance.Services;

public sealed record DepotFileIn(Guid AccountId, byte[]? File, string? FileName);
public sealed record DepotImportRef(Guid AccountId, Guid Id);
public sealed record DepotImportView(Guid Id, Guid AccountId, string FileName, string Format, ImportPlan Plan, string Currency);
public sealed record DepotImported(int Written, int Known);

// A depot file (CSV or workbook) in two steps, as the bank's file is (ARCHITECTURE 5): the file is read once and kept only as what it said (in memory, fifteen minutes), the page shows the trades with "neu" and "schon da", and the person's yes writes
// the new ones in one transaction under the account's lock. The plan is computed again at the write against the ledger as it is then, so a trade made in between is never doubled.

internal static class DepotLog
{
    /// <summary>Our reason codes with their counts; never the text of a row.</summary>
    public static string Reasons(IEnumerable<RefusedTrade> refused) =>
        refused.GroupBy(r => r.Reason).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key}={g.Count()}") is var l && l.Any() ? string.Join(", ", l) : "none";
}

/// <summary>Reads a depot file and keeps what it said for the preview. Returns the id of the waiting read.</summary>
[NoTool("a depot file is imported on the depot's import page, after looking at it")]
public sealed class PrepareDepotImport(AccountStore accounts, DepotImportPending pending, IOcr ocr, ILogger<PrepareDepotImport> log) : StoreWrite<DepotFileIn, Guid>
{
    protected override Error? Validate(DepotFileIn input) =>
        input.File is not { Length: > 0 } ? Error.Invalid("import.no_file", "Choose a file.") : input.File.Length > ImportFlow.MaxFile ? Error.Invalid("import.file_too_large", "The file is too large.") : null;

    protected override async ValueTask<Result<Guid>> Write(Call<DepotFileIn> c)
    {
        if (await accounts.FindAsync(c.UserId, c.In.AccountId, c.Ct) is not { Kind: "depot" } depot) return Error.NotFound();
        var read = DepotFileReader.Detect(c.In.File!) == DepotFileReader.Pdf ? await ReadPdf(c.In.File!, depot.Currency, c.Ct) : DepotFileReader.Read(c.In.File!, depot.Currency);
        if (!read.Ok) { log.LogWarning("Depot import: a file was refused: {Code}", read.Error!.Code); return read.Error!; }
        log.LogInformation("Depot import: read a {Format} file: {Rows} trades read, {Skipped} rows skipped ({Reasons})", read.Value.Format, read.Value.Trades.Count, read.Value.Refused.Count, DepotLog.Reasons(read.Value.Refused));
        var id = Ids.New();
        pending.Keep(c.UserId, id, c.In.AccountId, FileName(c.In.FileName), read.Value);
        return id;
    }

    // The statement is handed to IOcr by path (it reads a file, not bytes): a private temp file, gone in every case. A digital PDF is read from its text layer in a moment; a scanned one is recognised, which takes seconds (one read at a time in the process).
    private async ValueTask<Result<FileTrades>> ReadPdf(byte[] bytes, string currency, CancellationToken ct)
    {
        var path = Path.Combine(Path.GetTempPath(), "finance-" + Guid.NewGuid().ToString("N") + ".pdf");
        try
        {
            await File.WriteAllBytesAsync(path, bytes, ct);
            var read = await ocr.ReadAsync(path, "application/pdf", ct);
            return read.Ok ? BrokerPdf.Read(read.Value.Lines, currency) : read.Error!;
        }
        finally { try { File.Delete(path); } catch (IOException) { } }
    }

    private static string FileName(string? name) => ImportFile.Clean(Path.GetFileName(name ?? ""), 120) is { Length: > 0 } n ? n : "depot";
}

/// <summary>The waiting read of a depot file against the ledger as it is now: each trade new or already there, the rows refused, and a position the write would take below zero.</summary>
// stopgap (move to base 1.0): see ReadDepots
[NoTool("the preview of a depot file is the import page's")]
public sealed class ReadDepotImport(AccountStore accounts, DepotStore depot, SecurityStore securities, DepotImportPending pending, TimeProvider time, ILogger<ReadDepotImport> log) : StoreRead<DepotImportRef, DepotImportView>
{
    protected override async ValueTask<Result<DepotImportView>> Run(Call<DepotImportRef> c)
    {
        if (await accounts.FindAsync(c.UserId, c.In.AccountId, c.Ct) is not { Kind: "depot" } account || pending.Find(c.UserId, c.In.Id) is not { } waiting || waiting.AccountId != c.In.AccountId) return Error.NotFound();
        var plan = DepotImport.Plan(waiting.File, await depot.AllAsync(c.UserId, c.In.AccountId, c.Ct), await securities.ListAsync(c.UserId, c.Ct), await depot.SnapshotsAsync(c.UserId, c.In.AccountId, c.Ct), DateOnly.FromDateTime(time.GetLocalNow().DateTime));
        log.LogInformation("Depot import: preview: {New} new, {Known} already there, {Refused} not taken ({Reasons}), oversell {Oversell}", plan.New, plan.Known, plan.Refused.Count, DepotLog.Reasons(plan.Refused), plan.OversellName is not null);
        return new DepotImportView(c.In.Id, c.In.AccountId, waiting.FileName, waiting.File.Format, plan, account.Currency);
    }
}

/// <summary>Writes the new trades of the waiting file (source <c>file</c>): all or none, never a position below zero, never a trade the ledger has already.</summary>
[NoTool("a depot file is imported on the depot's import page, after looking at it")]
public sealed class ApplyDepotImport(DepotStore depot, SecurityStore securities, DepotImportPending pending, AppAuditStore audit, TimeProvider time, ILogger<ApplyDepotImport> log) : Service<DepotImportRef, DepotImported>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write);

    protected override async ValueTask<Result<DepotImported>> Run(Call<DepotImportRef> c)
    {
        var w = new TxDb(c.Tx);
        if ((await c.Tx.QueryAsync("select kind from accounts where user_id = $1 and id = $2", r => r.GetString(0), c.Ct, c.UserId, c.In.AccountId)).FirstOrDefault() != "depot") return Error.NotFound();
        if (pending.Find(c.UserId, c.In.Id) is not { } waiting || waiting.AccountId != c.In.AccountId) return Error.NotFound();
        await w.ExecAsync(AccountLock.Sql, c.Ct, c.In.AccountId);
        await PersonLock.TakeAsync(w, c.UserId, c.Ct);
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var snapshots = await depot.SnapshotsAsync(c.UserId, c.In.AccountId, c.Ct);
        var plan = DepotImport.Plan(waiting.File, await depot.AllAsync(w, c.UserId, c.In.AccountId, c.Ct), await securities.ListAsync(w, c.UserId, c.Ct), snapshots, today);
        if (plan.OversellName is not null) log.LogWarning("Depot import: apply refused, a position would go below zero ({New} new, {Known} already there)", plan.New, plan.Known);
        if (plan.OversellName is not null) return Error.Conflict("depot.oversell", "That trade would take a position below zero.");
        var written = 0;
        foreach (var t in DepotImport.InOrder(plan.Rows.Where(r => r.IsNew).Select(r => r.Trade)))
        {
            var parts = TradeInput.Read(DepotImport.Request(t), today, out var failure);
            if (parts is null) return failure!;
            var fields = parts.Fields;
            if (parts.NeedsSecurity)
            {
                var made = await securities.FindOrCreateAsync(w, c.UserId, parts.Isin, parts.Wkn, parts.Name, c.Ct);
                if (!made.Ok) return made.Error!;
                fields = fields with { SecurityId = made.Value.Id };
            }
            var added = await depot.AddAsync(w, c.UserId, c.In.AccountId, fields, "file", null, c.Ct);
            if (!added.Ok) return added.Error!;
            written++;
        }
        await audit.AddAsync(w, c.UserId, "depot.imported", c.In.AccountId, new Dictionary<string, string> { ["count"] = written.ToString() }, c.Ct);
        pending.Forget(c.UserId, c.In.Id);
        log.LogInformation("Depot import: applied: {Written} written, {Known} already there, {Refused} not taken ({Reasons})", written, plan.Known, plan.Refused.Count, DepotLog.Reasons(plan.Refused));
        return new DepotImported(written, plan.Known);
    }
}
