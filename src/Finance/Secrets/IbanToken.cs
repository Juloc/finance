using System.Security.Cryptography;
using System.Text;

namespace Finance;

/// <summary>
/// The token that stands for an account reference (an IBAN) wherever it is stored (ARCHITECTURE 1.3): HMAC-SHA256 of the reference without spaces, in
/// capitals, with a key that HKDF derives from the server key (<c>info = "finance/iban"</c>). A dump of the database alone holds no IBAN and no value
/// from which one could be guessed, since the key is not in the database. The first 32 hex digits are kept.
/// </summary>
public sealed class IbanToken(string serverKey)
{
    private readonly byte[] _key = HKDF.DeriveKey(HashAlgorithmName.SHA256, Convert.FromBase64String(serverKey.Trim()), 32, info: "finance/iban"u8.ToArray());

    /// <summary>The reference as it is compared: no white space, capitals.</summary>
    public static string Normalise(string reference) => string.Concat(reference.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();

    public string Of(string reference) => Convert.ToHexStringLower(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(Normalise(reference))))[..32];
}
