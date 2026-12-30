using Base.Service;
using Base.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Finance;

/// <summary>
/// The one clock of days: "today", "this month" and the day a time stamp is shown as are those of the person, not of the server (IMP-11). Every figure of a person takes its day from here
/// (a test refuses the server's local time anywhere else). The zone is, in this order: the one a job set for the person it works for (<see cref="As"/>), else the one of the request's caller
/// (their choice, else their device's), else the installation's (<see cref="Zones.For"/>). A time stamp and a delay are no day and stay with <see cref="TimeProvider"/>.
/// </summary>
public sealed class PersonDay(TimeProvider time, Zones zones, PersonZone? stored = null, IHttpContextAccessor? http = null)
{
    private readonly AsyncLocal<TimeZoneInfo?> _set = new();

    private Caller? Caller => http?.HttpContext?.RequestServices.GetService<RequestScope>()?.Caller;

    public TimeZoneInfo Zone => _set.Value ?? zones.For(Caller);

    public DateOnly Today => Of(time, Zone);

    /// <summary>Today of this caller, for a service that has them at hand.</summary>
    public DateOnly TodayOf(Caller? caller) => Of(time, zones.For(caller));

    public DateOnly DayOf(DateTimeOffset at) => DayOf(at, Zone);

    public static DateOnly DayOf(DateTimeOffset at, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);

    public static DateOnly Of(TimeProvider time, TimeZoneInfo zone) => DayOf(time.GetUtcNow(), zone);

    /// <summary>
    /// The zone of work for one person: what already holds (a job's zone or a request's caller, no trip), else what that person has stored. A job takes it once per person:
    /// <c>using var zone = days.As(await days.ZoneOfAsync(userId, ct));</c>
    /// </summary>
    public async Task<TimeZoneInfo> ZoneOfAsync(Guid userId, CancellationToken ct) =>
        _set.Value is null && Caller is null && stored is not null ? await stored(userId, ct) : Zone;

    /// <summary>Makes <paramref name="zone"/> the zone of this flow (and of what it starts) until the answer is disposed.</summary>
    public IDisposable As(TimeZoneInfo zone)
    {
        var before = _set.Value;
        _set.Value = zone;
        return new Back(this, before);
    }

    private sealed class Back(PersonDay days, TimeZoneInfo? before) : IDisposable
    {
        public void Dispose() => days._set.Value = before;
    }
}
