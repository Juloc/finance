using System.Security.Cryptography;
using System.Text;

namespace Finance;

/// <summary>
/// What stands in the database to tell that a sealed content is the same one again (a depot report the bank sent twice): HMAC-SHA256 of the content with a
/// key that HKDF derives from the server key (<c>info = "finance/content"</c>), the same way as <see cref="IbanToken"/>. A plain hash would let a dump of
/// the database confirm a guess at what the report says (the possible reports of one depot are few); the key is not in the database (review of phase B).
/// </summary>
public sealed class ContentMac(string serverKey)
{
    private readonly byte[] _key = HKDF.DeriveKey(HashAlgorithmName.SHA256, Convert.FromBase64String(serverKey.Trim()), 32, info: "finance/content"u8.ToArray());

    public byte[] Of(string content) => HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(content));
}
