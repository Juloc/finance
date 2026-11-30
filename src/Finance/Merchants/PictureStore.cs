using System.Security.Cryptography;
using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Npgsql;

namespace Finance.Merchants;

/// <summary>A stored picture: what the browser needs to show it, apart from the merchant so a list never reads the bytes.</summary>
public sealed record StoredPicture(string ContentType, byte[] Bytes, byte[] Sha256)
{
    /// <summary>The first eight hex digits of the hash: the ETag's short form and the version in the picture's address.</summary>
    public string Version => Convert.ToHexStringLower(Sha256.AsSpan(0, 4));
}

/// <summary>
/// The merchant pictures of a person (ARCHITECTURE 13.7): one slot per merchant, an upload or a fetched logo, at most 64 MB together per person. The bytes are
/// kept as they came (nothing is decoded, CODE-02) and served by the app itself. Every statement names the owner (DATA-03); another person's merchant is "not found".
/// </summary>
public sealed class PictureStore(NpgsqlDataSource db, AppAuditStore audit, TimeProvider time)
{
    public const long Quota = 64L * 1024 * 1024;

    public async Task<StoredPicture?> GetAsync(Guid userId, Guid merchantId, CancellationToken ct = default) =>
        await db.FirstAsync("select content_type, bytes, sha256 from merchant_pictures where user_id = $1 and merchant_id = $2", r => new StoredPicture(r.GetString(0), r.GetFieldValue<byte[]>(1), r.GetFieldValue<byte[]>(2)), ct, userId, merchantId);

    /// <summary>Keeps the picture in the merchant's slot, replacing what was there. <paramref name="host"/> is the host a fetched logo came from (a public fact), never more.</summary>
    public Task<Result<StoredPicture>> SetAsync(Guid userId, Guid merchantId, byte[] bytes, PictureFacts facts, string source, string? host, CancellationToken ct = default) =>
        db.InTransactionAsync<Result<StoredPicture>>(async (conn, tx) =>
        {
            // the person's lock: the quota is read and written as one step, and a merchant merge cannot move a picture into the slot being written
            await PersonLock.TakeAsync(conn, tx, userId, ct);
            await using (var find = conn.Cmd(tx, "select 1 from merchants where user_id = $1 and id = $2 for update", userId, merchantId))
                if (await find.ExecuteScalarAsync(ct) is null) return Error.NotFound();
            var others = Convert.ToInt64(await conn.Cmd(tx, "select coalesce(sum(octet_length(bytes)), 0) from merchant_pictures where user_id = $1 and merchant_id <> $2", userId, merchantId).ExecuteScalarAsync(ct));
            if (others + bytes.Length > Quota) return Error.Conflict("picture.quota", "The pictures take up all the room there is.");
            var hash = SHA256.HashData(bytes);
            await conn.ExecAsync(tx,
                """
                insert into merchant_pictures (merchant_id, user_id, content_type, bytes, sha256, width, height, source, source_host, created_at) values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10)
                on conflict (merchant_id) do update set content_type = excluded.content_type, bytes = excluded.bytes, sha256 = excluded.sha256, width = excluded.width, height = excluded.height,
                  source = excluded.source, source_host = excluded.source_host, created_at = excluded.created_at
                """, ct, merchantId, userId, facts.ContentType, bytes, hash, facts.Width, facts.Height, source, host, time.GetUtcNow());
            var detail = new Dictionary<string, string>();
            if (host is not null) detail["host"] = host;
            await audit.AddAsync(conn, tx, userId, source == "fetched" ? "merchant.picture_fetched" : "merchant.picture_set", merchantId, detail, ct);
            return new StoredPicture(facts.ContentType, bytes, hash);
        }, ct);

    public Task<Result> RemoveAsync(Guid userId, Guid merchantId, CancellationToken ct = default) =>
        db.InTransactionAsync<Result>(async (conn, tx) =>
        {
            if (await conn.ExecAsync(tx, "delete from merchant_pictures where user_id = $1 and merchant_id = $2", ct, userId, merchantId) == 0) return Error.NotFound();
            await audit.AddAsync(conn, tx, userId, "merchant.picture_removed", merchantId, null, ct);
            return Result.Success;
        }, ct);
}
