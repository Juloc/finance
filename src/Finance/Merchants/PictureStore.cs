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
public sealed class PictureStore(NpgsqlDataSource db)
{
    public const long Quota = 64L * 1024 * 1024;

    public async Task<StoredPicture?> GetAsync(Guid userId, Guid merchantId, CancellationToken ct = default) =>
        await db.FirstAsync("select content_type, bytes, sha256 from merchant_pictures where user_id = $1 and merchant_id = $2", r => new StoredPicture(r.GetString(0), r.GetFieldValue<byte[]>(1), r.GetFieldValue<byte[]>(2)), ct, userId, merchantId);
}
