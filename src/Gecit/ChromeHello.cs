using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Gecit;

/// <summary>
/// Teşhis için Chromium'unkine benzer ClientHello üretir. Handshake tamamlanmaz; ServerHello gelmesi
/// paketin DPI'dan geçip sunucuya sağlam ulaştığını gösterir.
/// </summary>
public static class ChromeHello
{
    public static ClientHello Build(string host)
    {
        byte[] name = Encoding.ASCII.GetBytes(host);
        byte[] body =
        [
            0x03, 0x03, .. RandomNumberGenerator.GetBytes(32),
            32, .. RandomNumberGenerator.GetBytes(32),
            .. Sized(0x1a, 0x1a, 0x13, 0x01, 0x13, 0x02, 0x13, 0x03, 0xc0, 0x2b, 0xc0, 0x2f, 0xc0, 0x2c, 0xc0, 0x30),
            1, 0,
            .. Sized(
            [
                .. Ext(0x2a2a, []),
                .. Ext(0x0017, []),                                                         // extended_master_secret
                .. Ext(0x002d, [1, 1]),                                                     // psk_key_exchange_modes
                .. Ext(0x0033, Sized([0, 0x1d, .. Sized(RandomNumberGenerator.GetBytes(32))])), // key_share x25519
                .. Ext(0x0010, Sized([2, .. "h2"u8, 8, .. "http/1.1"u8])),                  // ALPN
                .. Ext(0x0000, Sized([0, .. Sized(name)])),                                 // SNI
                .. Ext(0x000a, Sized(0, 0x1d, 0, 0x17, 0, 0x18)),                           // supported_groups
                .. Ext(0x000b, [1, 0]),
                .. Ext(0x000d, Sized(4, 3, 8, 4, 4, 1, 5, 3, 8, 5, 5, 1, 8, 6, 6, 1)),       // signature_algorithms
                .. Ext(0x002b, [4, 3, 4, 3, 3]),                                            // supported_versions
                .. Ext(0xff01, [0]),
            ]),
        ];
        return ClientHello.Parse([1, 0, (byte)(body.Length >> 8), (byte)body.Length, .. body], 0x0301);
    }

    private static byte[] Sized(params byte[] data) => [(byte)(data.Length >> 8), (byte)data.Length, .. data];

    private static byte[] Ext(ushort type, byte[] data)
    {
        var head = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(head, type);
        return [.. head, .. Sized(data)];
    }
}
