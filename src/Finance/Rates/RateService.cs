using Finance.Banks;

namespace Finance.Rates;

/// <summary>
/// The job <c>rates</c> (ARCHITECTURE 15.2): first the windows that reach back as far as the data needs, at most <see cref="RateWindows.PerTick"/> a tick and a pause between two requests,
/// then the daily part. It is due at every tick while the table does not reach back or is older than 12 hours, so a fill of many years takes a few ticks and a restart loses nothing.
/// A window that failed changed nothing, and the next tick asks for the same one. A failure is a code and ends the run (the runner backs off).
/// </summary>
public sealed class RateService(RateStore store, RateFetcher fetcher, RatesConfig config, RatePace pace, TimeProvider time, ILogger<RateService> log)
{
    public static readonly TimeSpan Every = TimeSpan.FromHours(12);

    private DateOnly Today => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    public async Task RunAsync(CancellationToken ct)
    {
        if (!await config.EnabledAsync(ct)) return;
        var (today, need) = (Today, RateWindows.NeedFrom(Today, await store.NeedFromAsync(ct)));
        var requests = 0;
        var (oldest, newest, fetched) = await store.BoundsAsync(ct);
        var covered = oldest is not null && RateWindows.Backfill(oldest, need, today) is null;
        if (covered && fetched is { } at && time.GetUtcNow() - at < Every && newest >= today.AddDays(-RateWindows.DailyOverlapDays)) return;
        while (requests < RateWindows.PerTick && RateWindows.Backfill(oldest, need, today) is { } window)
        {
            if (requests++ > 0 && pace.Gap > TimeSpan.Zero) await Task.Delay(pace.Gap, time, ct);
            await FetchAsync(window.From, window.To, ct);
            var before = oldest;
            (oldest, newest, _) = await store.BoundsAsync(ct);
            // a window that brought nothing older would be asked for again and again: stop, the next tick tries once more
            if (oldest == before) break;
        }
        if (newest is { } latest)
        {
            if (requests > 0 && pace.Gap > TimeSpan.Zero) await Task.Delay(pace.Gap, time, ct);
            var daily = RateWindows.Daily(latest, today);
            await FetchAsync(daily.From, daily.To, ct);
        }
    }

    private async Task FetchAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var (rows, dropped) = await fetcher.FetchAsync(from, to, ct);
        await store.StoreAsync(rows, time.GetUtcNow(), ct);
        // counts only (ARCHITECTURE 15.2)
        log.LogInformation("Rates stored: {Rows} rows, {Dropped} entries dropped", rows.Count, dropped);
    }
}
