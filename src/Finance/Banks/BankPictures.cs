using Base.Core;
using Base.Data;
using Base.Web.Settings;
using Finance.Merchants;
using Finance.Pages;
using Npgsql;

namespace Finance.Banks;

/// <summary>
/// The pictures of the banks (ARCHITECTURE 13.7): the website's own app icon, fetched while the app runs and kept in <c>bank_pictures</c>, one row per bank for the whole installation. Only the addresses of
/// <see cref="BankLook"/>'s table are ever asked, through <see cref="PictureFetcher"/> with its guards; the setting <see cref="MerchantSettings.LogoFetch"/> switches the asking off.
/// Which banks have a picture is held in memory (key and version, loaded at the start and after the job), so no page asks the database for it.
/// </summary>
public sealed class BankPictures(NpgsqlDataSource db, PictureFetcher fetcher, SettingsStore settings, TimeProvider time, ILogger<BankPictures> log)
{
    public const int PerRun = 8;
    public static readonly TimeSpan RetryAfter = TimeSpan.FromDays(30);

    /// <summary>The fetcher counts fetches and slots per caller; the job is one caller of its own, nobody's person.</summary>
    private static readonly Guid Caller = new("b1a4c5d0-0000-4000-8000-000000000001");

    private volatile IReadOnlyDictionary<string, string> _versions = new Dictionary<string, string>();

    /// <summary>The address of the picture of the bank a name means, or null when the app has none.</summary>
    public string? AddressOf(string institution) =>
        BankLook.PictureKey(institution) is { } key && _versions.TryGetValue(key, out var version) ? $"/api/banks/pictures/{key}?v={version}" : null;

    public async Task LoadAsync(CancellationToken ct) =>
        _versions = (await db.QueryAsync("select key, sha256 from bank_pictures where sha256 is not null", r => (Key: r.GetString(0), Sha: r.GetFieldValue<byte[]>(1)), ct))
            .ToDictionary(p => p.Key, p => Convert.ToHexStringLower(p.Sha.AsSpan(0, 4)), StringComparer.Ordinal);

    public async Task<StoredPicture?> GetAsync(string key, CancellationToken ct) =>
        await db.FirstAsync("select content_type, bytes, sha256 from bank_pictures where key = $1 and bytes is not null", r => new StoredPicture(r.GetString(0), r.GetFieldValue<byte[]>(1), r.GetFieldValue<byte[]>(2)), ct, key);

    /// <summary>The job: at most <see cref="PerRun"/> banks that people have, have no picture and were not tried in <see cref="RetryAfter"/>. A fetch that fails is kept as a try and fails nothing else.</summary>
    public async Task FetchDueAsync(CancellationToken ct)
    {
        if ((await settings.GetInstanceAsync(ct)).TryGetValue(MerchantSettings.LogoFetch, out var on) && on == "false") return;
        // the one read across people: only the names of banks, which pick a key of the table; nothing of anybody is kept or sent
        var names = await db.QueryAsync("select institution from accounts where is_active and institution <> '' union select institution from bank_connections where state <> 'removed'", r => r.GetString(0), ct);
        var done = await db.QueryAsync("select key from bank_pictures where bytes is not null or tried_at > $1", r => r.GetString(0), ct, time.GetUtcNow() - RetryAfter);
        var due = names.Select(BankLook.PictureKey).OfType<string>().Distinct(StringComparer.Ordinal).Except(done, StringComparer.Ordinal).Order(StringComparer.Ordinal).Take(PerRun).ToList();
        foreach (var key in due) await FetchAsync(key, ct);
        await LoadAsync(ct);
    }

    private async Task FetchAsync(string key, CancellationToken ct)
    {
        (byte[] Bytes, PictureFacts Facts, string Host)? found = null;
        try
        {
            var result = await fetcher.FetchFixedAsync(Caller, BankLook.Icon(key), ct);
            // the fetcher is busy with a person's own fetch: not a try of this bank, the next run asks
            if (!result.Ok && result.Error!.Kind == ErrorKind.TooMany) return;
            if (result.Ok) found = result.Value;
            else log.LogInformation("The picture of a bank was not fetched: {Code}", result.Error!.Code);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log.LogWarning("The fetch of the picture of a bank threw {Type}", e.GetType().Name);
        }
        var now = time.GetUtcNow();
        if (found is { } p)
            await db.ExecAsync("""
                insert into bank_pictures (key, content_type, bytes, sha256, width, height, source_host, tried_at, fetched_at) values ($1, $2, $3, $4, $5, $6, $7, $8, $8)
                on conflict (key) do update set content_type = excluded.content_type, bytes = excluded.bytes, sha256 = excluded.sha256, width = excluded.width, height = excluded.height,
                    source_host = excluded.source_host, tried_at = excluded.tried_at, fetched_at = excluded.fetched_at
                """, ct, key, p.Facts.ContentType, p.Bytes, System.Security.Cryptography.SHA256.HashData(p.Bytes), p.Facts.Width, p.Facts.Height, p.Host, now);
        else
            await db.ExecAsync("insert into bank_pictures (key, tried_at) values ($1, $2) on conflict (key) do update set tried_at = excluded.tried_at", ct, key, now);
    }
}
