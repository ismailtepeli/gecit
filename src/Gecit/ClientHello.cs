using System.Buffers.Binary;
using System.Text;

namespace Gecit;

/// <summary>TLS ClientHello mesajı. Offset'lerin hepsi <see cref="Handshake"/> dizisine göredir.</summary>
public sealed class ClientHello
{
    public required byte[] Handshake { get; init; }
    /// <summary>TLS kayıt başlığındaki sürüm (genelde 0x0301).</summary>
    public required ushort RecordVersion { get; init; }
    public string? Sni { get; private set; }
    public int SniStart { get; private set; }
    public int SniLength { get; private set; }
    /// <summary>Extension'ların sırası: (tip, başlığın başladığı offset).</summary>
    public List<(ushort Type, int Offset)> Extensions { get; } = [];

    public static ClientHello Parse(byte[] handshake, ushort recordVersion)
    {
        var hello = new ClientHello { Handshake = handshake, RecordVersion = recordVersion };
        // Bozuk ya da beklenmedik mesajda SNI'sız devam ederiz; bölme yine uygulanabilir.
        try { hello.ParseExtensions(); }
        catch (ArgumentOutOfRangeException) { }
        catch (IndexOutOfRangeException) { }
        return hello;
    }

    /// <summary>Tek seferde yazılmış ham baytlar tam bir ClientHello kaydı ise ayrıştırır.</summary>
    public static ClientHello? FromSingleRecord(ReadOnlySpan<byte> raw)
    {
        if (raw.Length < 10 || raw[0] != 0x16 || raw[5] != 0x01) return null;
        if (BinaryPrimitives.ReadUInt16BigEndian(raw[3..]) != raw.Length - 5) return null;
        return Parse(raw[5..].ToArray(), BinaryPrimitives.ReadUInt16BigEndian(raw[1..]));
    }

    private void ParseExtensions()
    {
        ReadOnlySpan<byte> h = Handshake;
        int p = 4 + 2 + 32;                                         // başlık + sürüm + random
        p += 1 + h[p];                                              // session id
        p += 2 + BinaryPrimitives.ReadUInt16BigEndian(h[p..]);      // cipher suites
        p += 1 + h[p];                                              // compression
        int end = p + 2 + BinaryPrimitives.ReadUInt16BigEndian(h[p..]);
        p += 2;
        while (p + 4 <= end)
        {
            ushort type = BinaryPrimitives.ReadUInt16BigEndian(h[p..]);
            int len = BinaryPrimitives.ReadUInt16BigEndian(h[(p + 2)..]);
            Extensions.Add((type, p));
            if (type == 0 && len > 5)
            {
                int nameLen = BinaryPrimitives.ReadUInt16BigEndian(h[(p + 7)..]);
                Sni = Encoding.ASCII.GetString(h.Slice(p + 9, nameLen));
                SniStart = p + 9;
                SniLength = nameLen;
            }
            p += 4 + len;
        }
    }
}
