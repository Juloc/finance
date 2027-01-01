using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Base.Core;
using Base.Data;
using Base.Web.Settings;
using Finance.Accounts;
using Finance.Audit;
using Finance.Bookings;
using Finance.Budgets;
using Finance.Categories;
using Finance.Collections;
using Finance.Contracts;
using Finance.Depot;
using Finance.Goals;
using Finance.Jobs;
using Finance.Loans;
using Finance.Merchants;
using Finance.Transfers;
using Finance.Tax;
using Npgsql;

namespace Finance.Export;

/// <summary>One row the plan shows as an example: what happens to it, the code when it is refused or needs the person, and a label to recognise it by (its name, its counterparty or its key; never more).</summary>
public sealed record RestoreExample(string Outcome, string? Code, string Label);

/// <summary>What happens to the rows of one kind (ARCHITECTURE 18.4): <c>new</c>, <c>same</c>, <c>differs</c> (the person's row has other values: kept, shown, never applied), <c>refused</c> and <c>needs_action</c>, each with its codes.</summary>
public sealed record RestoreKind(string Kind, int New, int Same, int Differs, IReadOnlyDictionary<string, int> Refused, IReadOnlyDictionary<string, int> NeedsAction, IReadOnlyList<RestoreExample> Examples);

/// <summary>A booking the restore would add, for the day cards of the dry run.</summary>
public sealed record ComingBooking(Guid Id, DateOnly? Day, string Counterparty, string Purpose, string Amount, string Currency);

/// <summary>The plan, or the result of an apply (the same shape: after an apply the counts are what was written). <see cref="Digest"/> is what the apply must name.</summary>
public sealed record RestorePlan(string Digest, int Version, string CreatedAt, IReadOnlyList<RestoreKind> Kinds, IReadOnlyList<ComingBooking> Coming);

/// <summary>The outcome of one run: the plan, and whether it was applied (an apply whose digest is not the plan's writes nothing and answers the new plan).</summary>
public sealed record RestoreRun(RestorePlan Plan, bool Applied);

/// <summary>
/// Reads an export in again (ARCHITECTURE 18.4). <b>A restore adds what is missing and never changes what exists</b>: that makes it idempotent and safe on a database that has been used since. The one code path is
/// the same for the dry run and the apply: everything is done in one transaction under the person's lock and the locks of their accounts (in the order of their ids, 3.1), the counts are made on the way, and a dry run
/// rolls back, so what the person sees is exactly what an apply does and a pointer to a row of this very restore is found. An apply that is given another digest than the one it computes writes nothing.
/// Bookings come in through <see cref="BookingWriter"/> (the one insert), the rest through one statement per batch; ids are kept.
/// </summary>
public sealed class ExportRestore(NpgsqlDataSource db, BookingWriter writer, AppAuditStore audit, SettingRules rules, TimeProvider time, ExportLimits limits)
{
    private BookingWriter Writer => writer;
    private SettingRules Rules => rules;
    private TimeProvider Time => time;
    private ExportLimits Limits => limits;

    private const int Batch = 1000, BookingBatch = 2000, ComingShown = 100, KnownCap = 100_000, ExamplesPerOutcome = 10;

    /// <summary>
    /// What a person may have of a kind, the stores' own caps: a restore that would go past one is refused whole (<c>export.cap_exceeded</c>, naming the kind), never cut. The statement says the largest count a
    /// single owner of that kind has (per account, per merchant, per booking, or all of the person's).
    /// </summary>
    private static readonly (string Kind, int Max, string Count)[] Caps =
    [
        ("categories", CategoryStore.MaxCategories, "select count(*) from categories where user_id = $1"),
        ("merchants", MerchantStore.MaxMerchants, "select count(*) from merchants where user_id = $1"),
        ("merchant_spellings", MerchantStore.MaxSpellings, "select coalesce(max(c), 0) from (select count(*) c from merchant_spellings where user_id = $1 group by merchant_id) x"),
        ("category_rules", RuleStore.MaxOwnRules, "select count(*) from category_rules where user_id = $1 and origin = 'own'"),
        ("collections", CollectionLimits.MaxCollections, "select count(*) from collections where user_id = $1"),
        ("contracts", ContractStore.MaxContracts, "select count(*) from contracts where user_id = $1"),
        ("budgets", BudgetStore.MaxBudgets, "select count(*) from budgets where user_id = $1"),
        ("loans", LoanStore.MaxLoans, "select count(*) from loans where user_id = $1"),
        ("securities", SecurityStore.MaxSecurities, "select count(*) from securities where user_id = $1"),
        ("depot_trades", DepotStore.MaxTrades, "select coalesce(max(c), 0) from (select count(*) c from depot_trades where user_id = $1 group by account_id) x"),
        ("booking_lines", SplitStore.MaxLines, "select coalesce(max(c), 0) from (select count(*) c from booking_lines where user_id = $1 group by booking_id) x"),
        ("booking_collections", CollectionLimits.MaxMembers, "select coalesce(max(c), 0) from (select count(*) c from booking_collections where user_id = $1 group by collection_id) x"),
        ("transfer_dismissals", TransferLimits.MaxDismissals, "select count(*) from transfer_dismissals where user_id = $1"),
        ("tax_candidates", TaxStore.MaxCandidates, "select count(*) from tax_candidates where user_id = $1"),
        ("tax_mappings", TaxStore.MaxMappings, "select count(*) from tax_mappings where user_id = $1"),
        ("planned_payments", Finance.Planned.PlannedInput.MaxPlanned, "select count(*) from planned_payments where user_id = $1"),
        ("transfer_plans", Finance.Transfers.TransferPlanInput.MaxPlans, "select count(*) from transfer_plans where user_id = $1 and deleted_at is null"),
        ("transfer_plan_parts", Finance.Transfers.TransferPlanInput.MaxParts, "select coalesce(max(c), 0) from (select count(*) c from transfer_plan_parts where user_id = $1 group by plan_id) x"),
        ("savings_goals", SavingsGoals.MaxPerPerson, "select count(*) from savings_goals where user_id = $1"),
    ];

    public async Task<Result<RestoreRun>> RunAsync(Guid userId, ExportFile file, string? digest, CancellationToken ct, JobProgress? progress = null)
    {
        // one token for the whole run: a restore that takes longer than it may is cut and rolled back, whatever it is waiting for
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(limits.MaxRestore);
        var token = timeout.Token;
        Run? run = null;
        try
        {
            await using var conn = await db.OpenConnectionAsync(token);
            await using var tx = await conn.BeginTransactionAsync(token);
            // no single statement runs longer than the limit either (PostgreSQL cancels it, SQLSTATE 57014)
            await conn.ExecAsync(tx, $"set local statement_timeout = '{(int)limits.MaxStatement.TotalSeconds}s'", token);
            // the person's lock first, then the accounts' in the order of their ids: two restores at once are one after the other, and a sync of an account waits
            await PersonLock.TakeAsync(conn, tx, userId, token);
            await AccountLock.TakeAllAsync(conn, tx, userId, token);
            run = new Run(userId, conn, tx, file, this) { Progress = progress, TotalRows = ExportKinds.All.Sum(k => file.Rows(k.File)) };
            foreach (var kind in ExportKinds.All)
                if (await run.KindAsync(kind, token) is { } error) return error;
            await run.FirstStepsAsync(token);
            await Finance.Cards.CardStore.RebuildAllAsync(new Finance.Logic.ConnDb(conn, tx), userId, token);
            var plan = run.Plan();
            if (digest is not null && digest == plan.Digest)
            {
                await audit.AddAsync(conn, tx, userId, "export.restored", null, run.AuditDetail(), token);
                await tx.CommitAsync(token);
                return new RestoreRun(plan, true);
            }
            await tx.RollbackAsync(CancellationToken.None);
            return new RestoreRun(plan, false);
        }
        catch (PostgresException e) when (e.SqlState == "57014" || e.SqlState is "22P05" or "22021")
        {
            return e.SqlState == "57014" ? Error.Conflict("export.too_slow", "The restore took too long and was cut. Nothing was written.")
                : new Error(ErrorKind.Invalid, "export.row_invalid", "A row of the file is not valid.", new Dictionary<string, string> { ["kind"] = run?.Current ?? "" });
        }
        catch (PostgresException e) when (e.SqlState is { } s && (s.StartsWith("22", StringComparison.Ordinal) || s.StartsWith("23", StringComparison.Ordinal)))
        {
            return new Error(ErrorKind.Invalid, "export.row_invalid", "A row of the file is not valid.", new Dictionary<string, string> { ["kind"] = run?.Current ?? "" });
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            return Error.Conflict("export.too_slow", "The restore took too long and was cut. Nothing was written.");
        }
    }

    private sealed class Counts
    {
        public int New, Same, Differs;
        public readonly SortedDictionary<string, int> Refused = new(StringComparer.Ordinal), Needs = new(StringComparer.Ordinal);
        public readonly List<RestoreExample> Examples = [];
        private readonly Dictionary<string, int> _shown = [];

        /// <summary>A row counted as new that turns out to need the person (a transfer leg whose partner is not there): one outcome per row, so it leaves "new".</summary>
        public void NewNeeds(string code, string label)
        {
            New--;
            Add("needs_action", code, label);
        }

        public void Add(string outcome, string? code, string label)
        {
            switch (outcome)
            {
                case "new": New++; break;
                case "same": Same++; break;
                case "differs": Differs++; break;
                case "refused": Refused[code!] = Refused.GetValueOrDefault(code!) + 1; break;
                case "needs_action": Needs[code!] = Needs.GetValueOrDefault(code!) + 1; break;
            }
            if (outcome == "same") return;
            var shown = _shown.GetValueOrDefault(outcome);
            if (shown >= ExamplesPerOutcome) return;
            _shown[outcome] = shown + 1;
            Examples.Add(new(outcome, code, label.Length > 80 ? label[..80] : label));
        }
    }

    private sealed class Run(Guid userId, NpgsqlConnection conn, NpgsqlTransaction tx, ExportFile file, ExportRestore owner)
    {
        private readonly Dictionary<string, Counts> _counts = [];
        private readonly Dictionary<string, Dictionary<Guid, Guid>> _remap = [];
        private readonly Dictionary<string, bool[]> _notNull = [];
        private readonly Dictionary<Guid, string> _newCurrency = [];
        private readonly Dictionary<string, HashSet<Guid>> _known = [];
        private readonly Dictionary<Guid, decimal> _newBookings = [];
        private readonly Dictionary<Guid, decimal> _lineSums = [];
        private readonly HashSet<Guid> _newGoals = [];
        private readonly HashSet<Guid> _newPlans = [];
        /// <summary>The bookings this restore wrote that name a transfer: their id, the transfer and a label (IMP-1: a leg whose partner is not there loses the link at the end of the kind).</summary>
        private readonly Dictionary<Guid, (Guid Transfer, string Label)> _legs = [];
        /// <summary>Rows that are written and need the person (a rule on an IBAN comes back switched off): counted as <c>needs_action</c> once they went in, not as new (IMP-12).</summary>
        private readonly HashSet<string?[]> _needs = new(ReferenceEqualityComparer.Instance);
        private readonly List<ComingBooking> _coming = [];
        private long _rows;
        /// <summary>Where the page reads how far the restore is: rows read of the rows the manifest names.</summary>
        public JobProgress? Progress { get; init; }
        public long TotalRows { get; init; }
        public string Current { get; private set; } = "";

        private Counts Of(Kind k) => _counts.TryGetValue(k.Name, out var c) ? c : _counts[k.Name] = new();

        /// <summary>A pointer that waits for the end of its kind: the row, which column, and the row it names. Nothing of the row itself is kept.</summary>
        private readonly record struct Pointer(Guid Id, string Column, Guid To);

        public async Task<Error?> KindAsync(Kind kind, CancellationToken ct)
        {
            Current = kind.Name;
            if (!file.Has(kind.File)) return null;
            Progress?.Step("restoring", _rows, TotalRows);
            await LoadNotNullAsync(kind, ct);
            if (kind.Natural is not null) await PrescanAsync(kind, ct);
            var deferred = new List<Pointer>();
            var size = kind == ExportKinds.Bookings ? BookingBatch : Batch;
            var batch = new List<byte[]>(size);
            foreach (var line in file.Lines(kind.File))
            {
                if (++_rows % 500 == 0) Progress?.Step("restoring", _rows, TotalRows);
                if (_rows > owner.Limits.MaxRows) return Error.Invalid("export.too_many_rows", "The file has more rows than a restore takes.");
                batch.Add(ExportMigrations.Line(line, kind.Name, file.Manifest.Version));
                if (batch.Count == size) { await BatchAsync(kind, batch, deferred, ct); batch.Clear(); }
            }
            if (batch.Count > 0) await BatchAsync(kind, batch, deferred, ct);
            await DeferredAsync(kind, deferred, ct);
            if (kind == ExportKinds.Bookings) await UnlinkLoneLegsAsync(Of(kind), ct);
            if (kind.Name == "booking_lines" && SplitMismatch() is { } mismatch) return mismatch;
            return await CapAsync(kind, ct);
        }

        /// <summary>A new goal of a file without steps (version 1 or 2) starts its course as the migration did: what it says, since it says so.</summary>
        public async Task FirstStepsAsync(CancellationToken ct) =>
            await conn.Cmd(tx, """
                insert into savings_goal_steps (id, user_id, goal_id, at, saved)
                select gen_random_uuid(), g.user_id, g.id, g.updated_at, g.saved from savings_goals g
                where g.user_id = $1 and g.id = any($2) and not exists (select 1 from savings_goal_steps s where s.user_id = $1 and s.goal_id = g.id)
                """, userId, _newGoals.ToArray()).ExecuteNonQueryAsync(ct);

        /// <summary>Which columns of the kind's table the schema takes no null in: a line with a null there is refused as <c>line_invalid</c> (IMP-3), never thrown at later.</summary>
        private async Task LoadNotNullAsync(Kind kind, CancellationToken ct)
        {
            var required = new HashSet<string>(StringComparer.Ordinal);
            await using (var cmd = conn.Cmd(tx, "select column_name from information_schema.columns where table_schema = current_schema() and table_name = $1 and is_nullable = 'NO'", kind.Table))
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) required.Add(r.GetString(0));
            _notNull[kind.Name] = [.. kind.Cols.Select(c => required.Contains(c.Name))];
        }

        /// <summary>The lines of a new booking add up to its amount (inv. data 2.4): a file that says otherwise is not a file of this app, and is refused whole.</summary>
        private Error? SplitMismatch() =>
            _lineSums.Any(l => _newBookings.TryGetValue(l.Key, out var amount) && amount != l.Value)
                ? new Error(ErrorKind.Invalid, "export.split_mismatch", "The lines of a booking do not add up to its amount.", new Dictionary<string, string> { ["kind"] = "booking_lines" }) : null;

        private async Task<Error?> CapAsync(Kind kind, CancellationToken ct)
        {
            foreach (var (name, max, count) in Caps.Where(c => c.Kind == kind.Name))
                if (Convert.ToInt64(await conn.Cmd(tx, count, userId).ExecuteScalarAsync(ct)) > max)
                    return new Error(ErrorKind.Invalid, "export.cap_exceeded", "The restore would give you more than there may be of this.", new Dictionary<string, string> { ["kind"] = name });
            return null;
        }

        private static string Quote(string n) => '"' + n + '"';

        /// <summary>
        /// Before a kind with a second identity is read for real: its rows are looked up by that identity (a category's key), and a row the person already has under another id is remembered, so every pointer
        /// to it in the file, however late it comes, points at the one that is here.
        /// </summary>
        private async Task PrescanAsync(Kind kind, CancellationToken ct)
        {
            var map = _remap[kind.Table] = [];
            foreach (var chunk in file.Lines(kind.File).Chunk(Batch))
            {
                var wanted = new Dictionary<string, Guid>(StringComparer.Ordinal);
                foreach (var line in chunk)
                    if (ExportRows.Parse(kind, ExportMigrations.Line(line, kind.Name, file.Manifest.Version), _notNull.GetValueOrDefault(kind.Name)) is { } row && row[0] is { } id && Guid.TryParse(id, out var g) && kind.Natural!.Of(ToObject(kind, row)) is { } nk) wanted[nk] = g;
                if (wanted.Count == 0) continue;
                await using var cmd = conn.Cmd(tx, $"select \"id\", {kind.Natural!.Sql} from {Quote(kind.Table)} where \"user_id\" = $1 and {kind.Natural.Sql} = any($2)", userId, wanted.Keys.ToArray());
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                    if (wanted.TryGetValue(r.GetString(1), out var fileId) && fileId != r.GetGuid(0)) map[fileId] = r.GetGuid(0);
            }
        }

        private static System.Text.Json.Nodes.JsonObject ToObject(Kind kind, string?[] row)
        {
            var o = new System.Text.Json.Nodes.JsonObject();
            for (var i = 0; i < row.Length; i++)
                o[kind.Cols[i].Name] = row[i] is null ? null : kind.Cols[i].Type == ColType.Bool ? System.Text.Json.Nodes.JsonValue.Create(row[i] == "true") : System.Text.Json.Nodes.JsonValue.Create(row[i]);
            return o;
        }

        /// <summary>
        /// The id a row gets here when the one it has in the file is another person's: made from the person and the file's id, so the same file read in again meets its own copies (and says "same") instead of making
        /// more, and nobody can tell from the answer whose id it was.
        /// </summary>
        private Guid Fresh(Guid fileId)
        {
            Span<byte> hash = stackalloc byte[32];
            SHA256.HashData([.. userId.ToByteArray(), .. fileId.ToByteArray()], hash);
            hash[6] = (byte)(hash[6] & 0x0F | 0x80);        // a version 8 id: made from a name, not random
            hash[8] = (byte)(hash[8] & 0x3F | 0x80);
            return new Guid(hash[..16]);
        }

        private Guid Mapped(string table, Guid id) => _remap.TryGetValue(table, out var m) && m.TryGetValue(id, out var to) ? to : id;

        /// <summary>
        /// Why a row of a valid shape is still not an amount or a currency of this app: every amount of money passes <see cref="Money.Of"/> with its row's currency (28 digits, a currency that has no minor unit, too many
        /// decimals are refused, never rounded), and every currency column holds an ISO 4217 code.
        /// </summary>
        private static string? Invalid(Kind kind, string?[] row)
        {
            for (var i = 0; i < row.Length; i++)
                if (row[i] is { } v && kind.Cols[i].Type == ColType.Text && kind.Cols[i].Name.EndsWith("currency", StringComparison.Ordinal) && !Money.Of(0, v).Ok) return "currency_invalid";
            for (var i = 0; i < row.Length; i++)
                if (row[i] is { } v && kind.Cols[i].Money && (ExportRows.Number(v) is not { } amount || row[kind.Index("currency")] is not { } currency || !Money.Of(amount, currency).Ok)) return "money_invalid";
            return null;
        }

        private async Task BatchAsync(Kind kind, List<byte[]> lines, List<Pointer> deferred, CancellationToken ct)
        {
            var counts = Of(kind);
            var rows = new List<string?[]>(lines.Count);
            var outcome = new List<(string Outcome, string? Code)>(lines.Count);
            foreach (var line in lines)
            {
                if (ExportRows.Parse(kind, line, _notNull.GetValueOrDefault(kind.Name)) is not { } row) { counts.Add("refused", "line_invalid", ""); continue; }
                if (Invalid(kind, row) is { } why) { counts.Add("refused", why, Label(kind, row)); continue; }
                if (kind.Name == "settings" ? Setting(kind, row, counts) : Adjust(kind, row)) { rows.Add(row); outcome.Add(default); }
            }
            if (rows.Count == 0) return;
            var idCol = kind.HasId ? 0 : -1;
            var skip = (kind.Ignore ?? []).Select(kind.Index).ToHashSet();
            // a picture is the file of the merchant it had in the file, whatever the merchant is called here
            var original = kind == ExportKinds.Pictures ? rows.ToDictionary(r => r, r => r[0]!) : null;

            // pointers to rows the person already had under another id (a category's key) or that got a new id here point there now
            for (var i = 0; i < kind.Cols.Length; i++)
                foreach (var row in rows)
                    if (kind.Cols[i].Parent is { } parent && row[i] is { } v && _remap.ContainsKey(parent) && Mapped(parent, Guid.Parse(v)) is var to && to.ToString() != v) row[i] = to.ToString("D");
            if (idCol >= 0 && _remap.ContainsKey(kind.Table))
                foreach (var row in rows) row[0] = Mapped(kind.Table, Guid.Parse(row[0]!)).ToString("D");

            Dictionary<Guid, string?[]> existing = [];
            if (idCol >= 0)
            {
                var ids = rows.Select(r => Guid.Parse(r[0]!)).ToArray();
                // an id that is another person's is not given away to a crafted file, and not told either: the row simply gets an id of its own here, and what points at it is mapped (no oracle for ids)
                var other = new HashSet<Guid>();
                await using (var taken = conn.Cmd(tx, $"select \"id\" from {Quote(kind.Table)} where \"id\" = any($1) and \"user_id\" <> $2", ids, userId))
                await using (var r = await taken.ExecuteReaderAsync(ct))
                    while (await r.ReadAsync(ct)) other.Add(r.GetGuid(0));
                for (var i = 0; i < rows.Count; i++)
                {
                    if (!other.Contains(ids[i])) continue;
                    var fresh = Fresh(ids[i]);
                    (_remap.TryGetValue(kind.Table, out var map) ? map : _remap[kind.Table] = [])[ids[i]] = fresh;
                    rows[i][0] = fresh.ToString("D");
                    ids[i] = fresh;
                }
                await using var found = conn.Cmd(tx, ExportRows.Select(kind, "and \"id\" = any($2)"), userId, ids);
                await using var rd = await found.ExecuteReaderAsync(ct);
                while (await rd.ReadAsync(ct)) existing[Guid.Parse(rd.GetString(0))] = ExportRows.Read(kind, rd);
            }

            // every pointer must lead to a row of the person (a parent that is refused leaves its children without one)
            foreach (var (c, at) in kind.Cols.Select((c, at) => (c, at)).Where(x => x.c.Parent is not null && !x.c.Deferred))
            {
                var there = await ExistingAsync(c.Parent!, rows.Where(r => r[at] is not null).Select(r => Guid.Parse(r[at]!)), ct);
                for (var i = 0; i < rows.Count; i++)
                    if (outcome[i].Outcome is null && rows[i][at] is { } v && !there.Contains(Guid.Parse(v))) outcome[i] = ("refused", "missing_parent");
            }
            if (kind == ExportKinds.Bookings) await BookingKeysAsync(kind, rows, outcome, existing, ct);
            if (kind.Name == "tax_candidates") await TaxCasesAsync(kind, rows, outcome, ct);

            var inserting = new List<string?[]>();
            var batchIds = new HashSet<Guid>();
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (outcome[i].Outcome is { } o) { counts.Add(o, outcome[i].Code, Label(kind, row)); continue; }
                if (idCol >= 0 && existing.TryGetValue(Guid.Parse(row[0]!), out var there))
                {
                    counts.Add(ExportRows.Same(kind, row, there, skip) ? "same" : "differs", null, Label(kind, row));
                    continue;
                }
                // the lines and memberships of a booking that is not new here are the person's own (18.4): they stay as they are
                if (kind.RidesWith is { } ride && Guid.Parse(row[kind.Index(ride)]!) is var head && !(ride == "goal_id" ? _newGoals.Contains(head) : ride == "plan_id" ? _newPlans.Contains(head) : _newBookings.ContainsKey(head))) { counts.Add("same", null, Label(kind, row)); continue; }
                // the lines of a split are amounts of their booking's currency: no half cents that only cancel out (IMP-4)
                if (kind.Name == "booking_lines" && !Money.Of(ExportRows.Number(row[kind.Index("amount")])!.Value, _newCurrency[Guid.Parse(row[kind.Index("booking_id")]!)]).Ok)
                { counts.Add("refused", "money_invalid", Label(kind, row)); continue; }
                // the same id twice in one batch: the first is the row, the second is another line for it (IMP-12: it was counted as new and never written)
                if (idCol >= 0 && !batchIds.Add(Guid.Parse(row[0]!))) { counts.Add("differs", null, Label(kind, row)); continue; }
                inserting.Add(row);
            }
            if (inserting.Count == 0) return;

            HashSet<Guid>? insertedIds = null;
            int inserted;
            if (kind == ExportKinds.Bookings) inserted = await InsertBookingsAsync(inserting, ct);
            else if (kind == ExportKinds.Pictures) inserted = await InsertPicturesAsync(inserting, original!, counts, ct);
            else (inserted, insertedIds) = await InsertAsync(kind, inserting, ct);

            // a row the database already had under a unique rule of its own (a spelling, a learned rule) is the person's and stays; a key-only row that is there is the same.
            // Which rows went in is what the statement answers (returning), never a guess from their place in the batch.
            var wentIn = new List<string?[]>();
            for (var i = 0; i < inserting.Count; i++)
            {
                var went = insertedIds is null ? i < inserted : insertedIds.Contains(Guid.Parse(inserting[i][0]!));
                if (went) { wentIn.Add(inserting[i]); counts.Add(_needs.Contains(inserting[i]) ? "needs_action" : "new", _needs.Contains(inserting[i]) ? "iban_needed" : null, Label(kind, inserting[i])); }
                else counts.Add(kind.HasId ? "differs" : "same", null, Label(kind, inserting[i]));
            }
            if (kind == ExportKinds.Bookings)
                foreach (var row in wentIn)
                {
                    _newBookings[Guid.Parse(row[0]!)] = ExportRows.Number(row[kind.Index("amount")])!.Value;
                    _newCurrency[Guid.Parse(row[0]!)] = row[kind.Index("currency")]!;
                    if (row[kind.Index("transfer_id")] is { } transfer) _legs[Guid.Parse(row[0]!)] = (Guid.Parse(transfer), Label(kind, row));
                }
            if (kind.Name == "savings_goals")
                foreach (var row in wentIn) _newGoals.Add(Guid.Parse(row[0]!));
            if (kind.Name == "transfer_plans")
                foreach (var row in wentIn) _newPlans.Add(Guid.Parse(row[0]!));
            if (kind.Name == "booking_lines")
                foreach (var row in wentIn) _lineSums[Guid.Parse(row[kind.Index("booking_id")]!)] = _lineSums.GetValueOrDefault(Guid.Parse(row[kind.Index("booking_id")]!)) + ExportRows.Number(row[kind.Index("amount")])!.Value;
            foreach (var (c, at) in kind.Cols.Select((c, at) => (c, at)).Where(x => x.c.Deferred))
                foreach (var row in wentIn.Where(r => r[at] is not null)) deferred.Add(new(Guid.Parse(row[0]!), c.Name, Guid.Parse(row[at]!)));
        }

        private static string Label(Kind kind, string?[] row)
        {
            foreach (var name in new[] { "name", "counterparty", "key", "name_norm", "spelling_norm", "pattern", "action" })
                if (kind.Index(name) is var i and >= 0 && row[i] is { Length: > 0 } v) return v;
            return row[0] ?? "";
        }

        /// <summary>Which of these ids are rows of the person (the database knows the rows of this very restore already); what was found is remembered, up to a cap, so a parent that many rows name is asked once.</summary>
        private async Task<HashSet<Guid>> ExistingAsync(string parent, IEnumerable<Guid> ids, CancellationToken ct)
        {
            if (!_known.TryGetValue(parent, out var known)) _known[parent] = known = [];
            var wanted = ids.Distinct().ToArray();
            var found = wanted.Where(known.Contains).ToHashSet();
            var ask = wanted.Where(i => !found.Contains(i)).ToArray();
            if (ask.Length == 0) return found;
            await using var cmd = conn.Cmd(tx, $"select \"id\" from {Quote(parent)} where \"user_id\" = $1 and \"id\" = any($2)", userId, ask);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                found.Add(r.GetGuid(0));
                if (known.Count < KnownCap) known.Add(r.GetGuid(0));
            }
            return found;
        }

        /// <summary>
        /// Changes on the way in, which the comparison counts too: an account a bank filled comes back as a file's (no connection, 18.4), a rule on an IBAN comes back switched off with its last four characters
        /// as text, because its token was not exported. Returns false for a row that is dropped.
        /// </summary>
        private bool Adjust(Kind kind, string?[] row)
        {
            if (kind.Name == "accounts" && row[kind.Index("source")] is "enable_banking" or "fints") row[kind.Index("source")] = "file";
            if (kind.Name == "category_rules" && row[kind.Index("match_field")] == "iban")
            {
                row[kind.Index("match_field")] = "any";
                row[kind.Index("pattern")] = row[kind.Index("iban_last4")] ?? "";
                row[kind.Index("is_enabled")] = "false";
                _needs.Add(row);
            }
            return true;
        }

        /// <summary>A setting comes back only for a key the app knows, through its own rule (an unknown or secret key is dropped and counted).</summary>
        private bool Setting(Kind kind, string?[] row, Counts counts)
        {
            if (owner.Rules.Find(SettingScope.Person, row[0]!) is not { } rule) { counts.Add("refused", "setting_unknown", row[0]!); return false; }
            using var doc = JsonDocument.Parse(row[1] ?? "null");
            if (rule.Normalize(doc.RootElement) is not { } normal) { counts.Add("refused", "setting_invalid", row[0]!); return false; }
            row[1] = normal;
            return true;
        }

        private async Task BookingKeysAsync(Kind kind, List<string?[]> rows, List<(string Outcome, string? Code)> outcome, Dictionary<Guid, string?[]> existing, CancellationToken ct)
        {
            var at = (Account: kind.Index("account_id"), Key: kind.Index("key"));
            var inBatch = new HashSet<(string, string)>();
            var open = Enumerable.Range(0, rows.Count).Where(i => outcome[i].Outcome is null && !existing.ContainsKey(Guid.Parse(rows[i][0]!))).ToArray();
            if (open.Length == 0) return;
            var found = new HashSet<(string, string)>();
            await using (var cmd = conn.Cmd(tx, "select account_id::text, key from bookings where user_id = $1 and (account_id, key) in (select * from unnest($2::uuid[], $3::text[]))", userId,
                open.Select(i => Guid.Parse(rows[i][at.Account]!)).ToArray(), open.Select(i => rows[i][at.Key]!).ToArray()))
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) found.Add((r.GetString(0), r.GetString(1)));
            // the same booking under another id: the person's own stays, and this one is shown as different
            foreach (var i in open)
                if (found.Contains((rows[i][at.Account]!, rows[i][at.Key]!)) || !inBatch.Add((rows[i][at.Account]!, rows[i][at.Key]!))) outcome[i] = ("differs", null);
        }

        /// <summary>A tax case of a file names a code of the catalogue, and a line that is a line of its booking (the table's foreign keys cannot tell: a line has no owner pair to key on).</summary>
        private async Task TaxCasesAsync(Kind kind, List<string?[]> rows, List<(string Outcome, string? Code)> outcome, CancellationToken ct)
        {
            var (code, booking, line) = (kind.Index("tax_code"), kind.Index("booking_id"), kind.Index("line_id"));
            for (var i = 0; i < rows.Count; i++)
                if (outcome[i].Outcome is null && !GermanyTax.Knows(rows[i][code])) outcome[i] = ("refused", "tax_code_unknown");
            var open = Enumerable.Range(0, rows.Count).Where(i => outcome[i].Outcome is null && rows[i][line] is not null).ToArray();
            if (open.Length == 0) return;
            var ok = new HashSet<(Guid, Guid)>();
            await using (var cmd = conn.Cmd(tx, "select id, booking_id from booking_lines where user_id = $1 and id = any($2)", userId, open.Select(i => Guid.Parse(rows[i][line]!)).Distinct().ToArray()))
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) ok.Add((r.GetGuid(0), r.GetGuid(1)));
            foreach (var i in open)
                if (!ok.Contains((Guid.Parse(rows[i][line]!), Guid.Parse(rows[i][booking]!)))) outcome[i] = ("refused", "line_mismatch");
        }

        private async Task<int> InsertBookingsAsync(List<string?[]> rows, CancellationToken ct)
        {
            var k = ExportKinds.Bookings;
            string? V(string?[] r, string c) => r[k.Index(c)];
            Guid? G(string?[] r, string c) => V(r, c) is { } v ? Guid.Parse(v) : null;
            DateOnly? D(string?[] r, string c) => V(r, c) is { } v ? DateOnly.ParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
            DateTimeOffset? T(string?[] r, string c) => V(r, c) is { } v ? DateTimeOffset.Parse(v, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal) : null;
            var now = owner.Time.GetUtcNow();
            foreach (var account in rows.GroupBy(r => Guid.Parse(V(r, "account_id")!)))
            {
                var list = account.Select(r => new NewBooking(Guid.Parse(r[0]!), V(r, "key")!, V(r, "status")!, D(r, "booking_day"), D(r, "value_day"), ExportRows.Number(V(r, "amount"))!.Value,
                    V(r, "currency")!, V(r, "counterparty")!, V(r, "purpose")!, V(r, "mcc"), null, V(r, "counter_iban_last4"), null, Restored: new RestoredBooking(V(r, "note")!, V(r, "is_ignored") == "true", G(r, "transfer_id"),
                    G(r, "category_id"), V(r, "category_source"), G(r, "merchant_id"), V(r, "is_transfer") == "true", V(r, "transfer_source"), G(r, "contract_id"), V(r, "contract_source"),
                    T(r, "first_seen_at")!.Value, T(r, "updated_at")!.Value, T(r, "ended_at"), V(r, "merchant_source"), D(r, "shown_day"), V(r, "shown_purpose"), V(r, "category_by_guest") is { } guest ? guest == "true" : null, D(r, "category_decided_on")))).ToList();
                await owner.Writer.InsertAsync(conn, tx, userId, account.Key, now, list, null, ct);
            }
            foreach (var r in rows.OrderByDescending(r => V(r, "booking_day") ?? V(r, "value_day") ?? "").Take(ComingShown))
                _coming.Add(new(Guid.Parse(r[0]!), D(r, "booking_day") ?? D(r, "value_day"), V(r, "counterparty")!, V(r, "purpose")!, V(r, "amount")!, V(r, "currency")!));
            if (_coming.Count > ComingShown * 2) Trim();
            return rows.Count;
        }

        private void Trim()
        {
            var keep = _coming.OrderByDescending(c => c.Day).ThenBy(c => c.Id).Take(ComingShown).ToList();
            _coming.Clear();
            _coming.AddRange(keep);
        }

        /// <summary>
        /// One statement per batch: the rows go back into the table by the database's own reading of the JSON, the person's id as the owner, a row the database already has by a rule of its own left alone. A kind with an
        /// id answers the ids that went in (<c>returning</c>), so the rows are told apart by what happened and not by where they stood.
        /// </summary>
        private async Task<(int Count, HashSet<Guid>? Ids)> InsertAsync(Kind kind, List<string?[]> rows, CancellationToken ct)
        {
            var cols = kind.Cols.Where(c => !c.Deferred && c.Sql is null).ToArray();
            var list = string.Join(", ", cols.Select(c => Quote(c.Name)));
            var source = string.Join(", ", cols.Select(c => "r." + Quote(c.Name)));
            var sql = $"insert into {Quote(kind.Table)} (\"user_id\", {list}) select $1, {source} from jsonb_populate_recordset(null::{Quote(kind.Table)}, $2::text::jsonb) r on conflict do nothing";
            if (!kind.HasId) return (await conn.ExecAsync(tx, sql, ct, userId, ExportRows.Batch(kind, rows)), null);
            var ids = new HashSet<Guid>();
            await using var cmd = conn.Cmd(tx, sql + " returning \"id\"", userId, ExportRows.Batch(kind, rows));
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) ids.Add(r.GetGuid(0));
            return (ids.Count, ids);
        }

        /// <summary>
        /// A picture comes back through the same check as an upload (its own header, 256 KB, 1024 px) and the quota of 64 MB; one that fails is refused with its code and the rest still come in. The row of the
        /// file tells the merchant and where the picture came from; the bytes are the file in <c>pictures/</c> under the id the merchant had in the file (it may be another one here), whose hash must be the one the row names.
        /// </summary>
        private async Task<int> InsertPicturesAsync(List<string?[]> rows, Dictionary<string?[], string> original, Counts counts, CancellationToken ct)
        {
            var k = ExportKinds.Pictures;
            var used = Convert.ToInt64(await conn.Cmd(tx, "select coalesce(sum(octet_length(bytes)), 0) from merchant_pictures where user_id = $1", userId).ExecuteScalarAsync(ct));
            var inserted = 0;
            foreach (var row in rows.ToArray())
            {
                var merchant = Guid.Parse(row[0]!);
                var bytes = file.Picture(Guid.Parse(original[row]));
                string? refusal = bytes is null ? "picture.missing" : null;
                PictureFacts? facts = null;
                if (bytes is not null) (facts, refusal) = PictureCheck.Check(bytes, fetched: false);
                if (refusal is null && Convert.ToHexStringLower(SHA256.HashData(bytes!)) != row[k.Index("sha256")]) refusal = "picture.changed";
                if (refusal is null && used + bytes!.Length > PictureStore.Quota) refusal = "picture.quota";
                if (refusal is not null) { rows.Remove(row); counts.Add("refused", refusal, row[0]!); continue; }
                used += bytes!.Length;
                inserted += await conn.ExecAsync(tx,
                    "insert into merchant_pictures (merchant_id, user_id, content_type, bytes, sha256, width, height, source, source_host, created_at) values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10) on conflict do nothing",
                    ct, merchant, userId, facts!.ContentType, bytes, SHA256.HashData(bytes), facts.Width, facts.Height, row[k.Index("source")], row[k.Index("source_host")], DateTimeOffset.Parse(row[k.Index("created_at")]!, CultureInfo.InvariantCulture));
            }
            return inserted;
        }

        /// <summary>
        /// IMP-1: a restore never leaves a lone transfer leg. A transfer is two bookings of two accounts, in one currency, whose amounts cancel (ARCHITECTURE 13: two legs share a <c>transfer_id</c>; a transfer to an account that
        /// is not kept has none). When the end of the bookings is reached, every transfer a restored booking names is looked at as the database has it now: if it is not exactly that pair (the partner is not in the file, was
        /// refused, is the same booking under another id, or a crafted file names a transfer of somebody's own pair), the restored legs lose the link, and keep the mark as a transfer only where the person or a rule
        /// made it (the way an unlinked leg is, <c>ImportStore</c>). They are counted as <c>needs_action: transfer_unlinked</c>, not new. What the person already had is never touched.
        /// </summary>
        private async Task UnlinkLoneLegsAsync(Counts counts, CancellationToken ct)
        {
            if (_legs.Count == 0) return;
            var ids = new List<Guid>();
            foreach (var chunk in _legs.Keys.Chunk(2000))
            {
                var transfers = chunk.Select(id => _legs[id].Transfer).Distinct().ToArray();
                await using var cmd = conn.Cmd(tx,
                    """
                    update bookings b set transfer_id = null, is_transfer = coalesce(b.transfer_source, 'auto') <> 'auto',
                                          transfer_source = case when b.transfer_source = 'auto' then null else b.transfer_source end
                    where b.user_id = $1 and b.id = any($2) and b.transfer_id in
                      (select t.transfer_id from bookings t where t.user_id = $1 and t.transfer_id = any($3) group by t.transfer_id
                       having count(*) <> 2 or count(distinct t.account_id) <> 2 or count(distinct t.currency) <> 1 or sum(t.amount) <> 0)
                    returning b.id
                    """, userId, chunk, transfers);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) ids.Add(r.GetGuid(0));
            }
            foreach (var id in ids) counts.NewNeeds("transfer_unlinked", _legs[id].Label);
            _legs.Clear();
        }

        /// <summary>The pointers that wait for the end of a kind (a refund's original, a category's parent): each is set where the row it names is there, and left empty where it is not.</summary>
        private async Task DeferredAsync(Kind kind, List<Pointer> pointers, CancellationToken ct)
        {
            foreach (var group in pointers.GroupBy(p => p.Column))
            {
                var parent = kind.Cols[kind.Index(group.Key)].Parent!;
                var set = group.Select(p => (p.Id, To: Mapped(parent, p.To))).ToArray();
                for (var from = 0; from < set.Length; from += 2000)
                {
                    var part = set[from..Math.Min(set.Length, from + 2000)];
                    await conn.ExecAsync(tx,
                        $"update {Quote(kind.Table)} t set {Quote(group.Key)} = x.parent from unnest($2::uuid[], $3::uuid[]) as x(id, parent) where t.\"user_id\" = $1 and t.\"id\" = x.id " +
                        $"and exists (select 1 from {Quote(parent)} p where p.\"user_id\" = $1 and p.\"id\" = x.parent)", ct, userId, part.Select(p => p.Id).ToArray(), part.Select(p => p.To).ToArray());
                }
            }
        }

        public RestorePlan Plan()
        {
            if (_coming.Count > ComingShown) Trim();
            var kinds = ExportKinds.All.Where(k => _counts.ContainsKey(k.Name)).Select(k =>
            {
                var c = _counts[k.Name];
                return new RestoreKind(k.Name, c.New, c.Same, c.Differs, c.Refused, c.Needs, c.Examples);
            }).ToList();
            var text = new StringBuilder(file.Sha256);
            foreach (var k in kinds)
                text.Append('\n').Append(k.Kind).Append(':').Append(k.New).Append('/').Append(k.Same).Append('/').Append(k.Differs)
                    .Append(string.Concat(k.Refused.Select(r => $"/r:{r.Key}={r.Value}"))).Append(string.Concat(k.NeedsAction.Select(r => $"/n:{r.Key}={r.Value}")));
            var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
            return new RestorePlan(digest, file.Manifest.Version, file.Manifest.CreatedAt, kinds, [.. _coming.OrderByDescending(c => c.Day).ThenBy(c => c.Id)]);
        }

        /// <summary>The numbers of the audit entry, per kind as <c>new/same/differs/refused</c>: never a name and never an amount (ARCHITECTURE 8).</summary>
        public Dictionary<string, string> AuditDetail()
        {
            var detail = new Dictionary<string, string>();
            foreach (var (name, c) in _counts) detail[name] = $"{c.New}/{c.Same}/{c.Differs}/{c.Refused.Values.Sum()}";
            return detail;
        }
    }
}
