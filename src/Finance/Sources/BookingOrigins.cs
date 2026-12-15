using System.Reflection;
using Finance.Logic;

namespace Finance.Sources;

/// <summary>Which source touched a booking: <c>bank</c>, <c>file</c>, <c>manual</c> or <c>replay</c>, with the run and the kept original when there are some.</summary>
public sealed record OriginStamp(string Kind, Guid? ImportRunId = null, Guid? SyncRunId = null, Guid? SourceId = null)
{
    public static readonly OriginStamp Manual = new("manual");
}

/// <summary>
/// The one writer of <c>booking_origins</c>: a row per source that touched a booking (created, enriched, confirmed by a later source, edited with the names of the fields and never their values). Written inside the
/// transaction of the change itself, so a rollback or a failure leaves no row for what did not happen; the rows of a booking that is deleted go with it.
/// </summary>
public static class BookingOrigins
{
    public const string Created = "created", Enriched = "enriched", Confirmed = "confirmed", Edited = "edited";

    /// <summary>The Finanzen version that writes a row: the informational version of the assembly without its build suffix.</summary>
    public static readonly string Version =
        (typeof(BookingOrigins).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "").Split('+')[0];

    /// <summary>
    /// Writes one row for each of <paramref name="ids"/>. A <c>confirmed</c> row is written once a day at most for a booking and kind (a bank that reads the same row every six hours would write four a day for nothing).
    /// </summary>
    public static async Task AddAsync(IWriteDb db, Guid userId, IReadOnlyCollection<Guid> ids, OriginStamp stamp, string effect, DateTimeOffset at, CancellationToken ct, string[]? fields = null)
    {
        if (ids.Count == 0) return;
        await db.ExecAsync(
            """
            insert into booking_origins (id, booking_id, user_id, at, kind, effect, import_run_id, sync_run_id, source_id, version, fields)
            select gen_random_uuid(), b.id, $1, $2, $3, $4, $5, $6, $7, $8, $9::text[]
            from bookings b where b.user_id = $1 and b.id = any($10)
              and ($4 <> 'confirmed' or not exists (select 1 from booking_origins o where o.user_id = $1 and o.booking_id = b.id and o.kind = $3 and o.effect = 'confirmed' and o.at > $2 - interval '1 day'))
            """, ct, userId, at, stamp.Kind, effect, stamp.ImportRunId, stamp.SyncRunId, stamp.SourceId, Version, fields, ids.ToArray());
    }
}
