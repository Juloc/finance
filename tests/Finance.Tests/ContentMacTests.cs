using System.Security.Cryptography;
using System.Text;

namespace Finance.Tests;

/// <summary>What tells a depot report from the same one again is an HMAC with a key outside the database, not a plain hash (review of phase B, finding 12).</summary>
public class ContentMacTests
{
    private static readonly string KeyA = Convert.ToBase64String(new byte[32]), KeyB = Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray());

    [Fact]
    public void The_same_content_gives_the_same_value_a_different_content_or_key_another_and_it_is_no_plain_hash()
    {
        var mac = new ContentMac(KeyA);

        Assert.Equal(mac.Of("report"), mac.Of("report"));
        Assert.NotEqual(mac.Of("report"), mac.Of("report2"));
        Assert.NotEqual(mac.Of("report"), new ContentMac(KeyB).Of("report"));
        Assert.NotEqual(SHA256.HashData(Encoding.UTF8.GetBytes("report")), mac.Of("report"));      // a dump cannot confirm a guess with a hash anyone can compute
    }
}
