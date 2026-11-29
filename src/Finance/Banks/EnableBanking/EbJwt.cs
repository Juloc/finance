using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Finance.Banks.EnableBanking;

/// <summary>
/// The token Enable Banking wants on every request (ARCHITECTURE 6.2): a JWT signed with the private key of the person's own application. Own code of
/// a few lines on the primitives of .NET (CODE-02, CODE-03): the allowed token library would also do, but it brings a key ring and a validator that
/// this client never uses. The claims and the lifetime are [unconfirmed] against the provider's sandbox (B3); FullWorth has used these for a year.
/// </summary>
public static class EbJwt
{
    public const int MinKeyBits = 2048, MaxKeyBits = 4096, MaxPemLength = 16_000;

    /// <summary>A fresh token for one request: <c>kid</c> is the application's id, valid for an hour.</summary>
    public static string Sign(RSA key, string appId, DateTimeOffset now)
    {
        var iat = now.ToUnixTimeSeconds();
        var header = JsonSerializer.SerializeToUtf8Bytes(new { typ = "JWT", alg = "RS256", kid = appId });
        var payload = JsonSerializer.SerializeToUtf8Bytes(new { iss = "enablebanking.com", aud = "api.enablebanking.com", iat, exp = iat + 3600 });
        var unsigned = Base64Url.EncodeToString(header) + "." + Base64Url.EncodeToString(payload);
        return unsigned + "." + Base64Url.EncodeToString(key.SignData(Encoding.ASCII.GetBytes(unsigned), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    /// <summary>
    /// A private key from its PEM (PKCS#8 or PKCS#1), from 2 048 to 4 096 bits (a pasted key of tens of thousands of bits would keep the server busy at every signature, review of phase B), and one that really signs: a PEM that holds a public key or an encrypted
    /// key imports without or fails differently, and either would only show at the first request. Null when it is none of that.
    /// </summary>
    public static RSA? ParsePrivateKey(string pem)
    {
        if (pem.Length is 0 or > MaxPemLength) return null;
        var key = RSA.Create();
        try
        {
            key.ImportFromPem(pem);
            if (key.KeySize is < MinKeyBits or > MaxKeyBits) { key.Dispose(); return null; }
            key.SignData([0], HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            return key;
        }
        catch (Exception e) when (e is CryptographicException or ArgumentException) { key.Dispose(); return null; }
    }
}
