using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace Gecit;

/// <summary>DNS mesajı oluşturma ve okuma (yalnızca A kayıtları).</summary>
public static class DnsWire
{
    public static byte[] BuildQuery(string host, ushort id = 0)
    {
        using var ms = new MemoryStream();
        ms.Write([(byte)(id >> 8), (byte)id, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0]); // RD=1, tek soru
        foreach (var label in host.TrimEnd('.').Split('.'))
        {
            byte[] b = Encoding.ASCII.GetBytes(label);
            if (b.Length is 0 or > 63) throw new IOException($"Geçersiz alan adı: {host}");
            ms.WriteByte((byte)b.Length);
            ms.Write(b);
        }
        ms.Write([0, 0, 1, 0, 1]); // kök, A, IN
        return ms.ToArray();
    }

    public static (IPAddress[] Ips, int Ttl) ParseResponse(byte[] m)
    {
        try
        {
            int questions = U16(m, 4), answers = U16(m, 6), p = 12, ttl = 3600;
            for (int i = 0; i < questions; i++) p = SkipName(m, p) + 4;
            var ips = new List<IPAddress>();
            for (int i = 0; i < answers; i++)
            {
                p = SkipName(m, p);
                int type = U16(m, p), len = U16(m, p + 8);
                if (type == 1 && len == 4)
                {
                    ips.Add(new IPAddress(m.AsSpan(p + 10, 4)));
                    ttl = Math.Min(ttl, BinaryPrimitives.ReadInt32BigEndian(m.AsSpan(p + 4)));
                }
                p += 10 + len;
            }
            return ([.. ips], ttl);
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException)
        {
            throw new InvalidDataException("Bozuk DNS yanıtı", e);
        }
    }

    private static int U16(byte[] m, int p) => BinaryPrimitives.ReadUInt16BigEndian(m.AsSpan(p));

    private static int SkipName(byte[] m, int p)
    {
        while (true)
        {
            int len = m[p];
            if (len == 0) return p + 1;
            if ((len & 0xC0) == 0xC0) return p + 2;
            p += 1 + len;
        }
    }
}
