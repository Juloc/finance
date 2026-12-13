using Base.Service;

namespace Finance.Imports;

/// <summary>
/// "Today" of an import is the day of the person, not the server's (IMP-11): a balance dated today is no balance in the future, and a dry run made before midnight is not "changed" after it only because the container
/// runs in another zone. The zone is the person's (<see cref="Zones.For"/>: their choice, else their device, else the installation's).
/// </summary>
public static class PersonDay
{
    public static DateOnly Of(TimeProvider time, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), zone).DateTime);

    public static DateOnly Of(Zones zones, TimeProvider time, Caller? caller) => Of(time, zones.For(caller));
}
