using System.Security.Cryptography;
using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;

namespace Finance.Merchants;

/// <summary>The merchant pictures of a person (ARCHITECTURE 13.7): one slot per merchant, an upload or a fetched logo, at most 64 MB together per person. The bytes are kept as they came (nothing is decoded, CODE-02). Every statement names the owner (DATA-03).</summary>
public static class PicturesLogic
{
    /// <summary>Keeps the picture in the merchant's slot, replacing what was there. <paramref name="host"/> is the host a fetched logo came from (a public fact), never more.</summary>
    public static async Task<Result<StoredPicture>> SetAsync(SqlTx tx, TimeProvider time, Guid userId, Guid merchantId, byte[] bytes, PictureFacts facts, string source, string? host, CancellationToken ct)
    {
        // the person's lock: the quota is read and written as one step, and a merchant merge cannot move a picture into the slot being written
        await tx.ExecAsync(PersonLock.Sql, ct, userId);
        if ((await tx.QueryAsync("select 1 from merchants where user_id = $1 and id = $2 for update", r => r.GetInt32(0), ct, userId, merchantId)).Count == 0) return Error.NotFound();
        var others = (await tx.QueryAsync("select coalesce(sum(octet_length(bytes)), 0) from merchant_pictures where user_id = $1 and merchant_id <> $2", r => r.GetInt64(0), ct, userId, merchantId))[0];
        if (others + bytes.Length > PictureStore.Quota) return Error.Conflict("picture.quota", "The pictures take up all the room there is.");
        var hash = SHA256.HashData(bytes);
        await tx.ExecAsync(
            """
            insert into merchant_pictures (merchant_id, user_id, content_type, bytes, sha256, width, height, source, source_host, created_at) values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10)
            on conflict (merchant_id) do update set content_type = excluded.content_type, bytes = excluded.bytes, sha256 = excluded.sha256, width = excluded.width, height = excluded.height,
              source = excluded.source, source_host = excluded.source_host, created_at = excluded.created_at
            """, ct, merchantId, userId, facts.ContentType, bytes, hash, facts.Width, facts.Height, source, host, time.GetUtcNow());
        var detail = new Dictionary<string, string>();
        if (host is not null) detail["host"] = host;
        await AuditLog.AddAsync(tx, time, userId, source == "fetched" ? "merchant.picture_fetched" : "merchant.picture_set", merchantId, detail, ct);
        return new StoredPicture(facts.ContentType, bytes, hash);
    }

    public static async Task<Result> RemoveAsync(SqlTx tx, TimeProvider time, Guid userId, Guid merchantId, CancellationToken ct)
    {
        if (await tx.ExecAsync("delete from merchant_pictures where user_id = $1 and merchant_id = $2", ct, userId, merchantId) == 0) return Error.NotFound();
        await AuditLog.AddAsync(tx, time, userId, "merchant.picture_removed", merchantId, null, ct);
        return Result.Success;
    }
}
