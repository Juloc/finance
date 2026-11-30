using System.Net;
using System.Net.Sockets;

namespace Finance.Merchants;

/// <summary>
/// Which addresses the app may connect to when a person asks it to fetch a logo (ARCHITECTURE 13.7, DECISIONS "Merchant logos"): public ones only.
/// An IPv4-mapped or IPv4-compatible IPv6 address is judged by the IPv4 inside it, so <c>::ffff:127.0.0.1</c> is as refused as <c>127.0.0.1</c>. The same holds for a NAT64 address (<c>64:ff9b::7f00:1</c>).
/// </summary>
public static class PublicAddress
{
    public static bool Is(IPAddress address)
    {
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv4MappedToIPv6) return Is(address.MapToIPv4());
            var b = address.GetAddressBytes();
            // IPv4-compatible (::a.b.c.d, deprecated): the first twelve bytes are zero; "::" and "::1" are caught below
            if (b.Take(12).All(x => x == 0) && b[12..].Any(x => x != 0) && !(b[12..14].All(x => x == 0) && b[14] == 0 && b[15] == 1)) return Is(new IPAddress(b[12..]));
            // NAT64: 64:ff9b::/96 (RFC 6052) carries an IPv4 address in its last 32 bits and is judged by it; 64:ff9b:1::/48 (RFC 8215, local use) is refused outright
            if (b[..4].SequenceEqual<byte>([0x00, 0x64, 0xFF, 0x9B]))
            {
                if (b[4..12].All(x => x == 0)) return Is(new IPAddress(b[12..]));
                if (b[4] == 0x00 && b[5] == 0x01) return false;
            }
            if (address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.IPv6Loopback)) return false;
            if ((b[0] & 0xFE) == 0xFC) return false;                              // fc00::/7 unique local
            if (b[0] == 0xFE && (b[1] & 0xC0) == 0x80) return false;              // fe80::/10 link-local
            if (b[0] == 0xFE && (b[1] & 0xC0) == 0xC0) return false;              // fec0::/10 site-local (deprecated)
            if (b[0] == 0xFF) return false;                                        // ff00::/8 multicast
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8) return false;   // 2001:db8::/32 documentation
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && b[3] == 0x00) return false;   // 2001::/32 Teredo
            if (b[0] == 0x20 && b[1] == 0x02) return false;                        // 2002::/16 6to4 (embeds an IPv4 address)
            if (b[0] == 0x01 && b[1] == 0x00 && b[2..8].All(x => x == 0)) return false;       // 100::/64 discard
            return true;
        }
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var v = address.GetAddressBytes();
        return v switch
        {
            [0, ..] => false,                                                     // 0.0.0.0/8 "this network"
            [10, ..] => false,                                                    // 10/8
            [100, >= 64 and <= 127, ..] => false,                                 // 100.64/10 carrier-grade NAT
            [127, ..] => false,                                                   // loopback
            [169, 254, ..] => false,                                              // link-local, the cloud metadata address
            [172, >= 16 and <= 31, ..] => false,                                  // 172.16/12
            [192, 0, 0, ..] => false,                                             // 192.0.0/24 IETF protocol assignments
            [192, 0, 2, ..] => false,                                             // documentation
            [192, 88, 99, ..] => false,                                           // 6to4 relay (deprecated)
            [192, 168, ..] => false,                                              // 192.168/16
            [198, 18 or 19, ..] => false,                                         // 198.18/15 benchmarking
            [198, 51, 100, ..] => false,                                          // documentation
            [203, 0, 113, ..] => false,                                           // documentation
            [>= 224, ..] => false,                                                // multicast and reserved, 255.255.255.255
            _ => true,
        };
    }
}
