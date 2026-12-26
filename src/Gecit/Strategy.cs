using System.Buffers.Binary;
using System.Text;

namespace Gecit;

/// <summary>Kablodan gidecek tek bir parça ve nasıl gönderileceği.</summary>
/// <param name="Ttl">0 değilse parça bu TTL ile çıkar: DPI görür ya da görmez, ama sunucuya varmaz; TCP gerçeğini sonra yeniden yollar.</param>
/// <param name="Oob">Parçanın sonuna bir "acil" bayt eklenir. Sunucu bu baytı akıştan atar, DPI ise veriye katar.</param>
/// <param name="Fake">Düşük TTL'li ilk gönderimde <paramref name="Data"/> yerine bu veri gider (aynı uzunlukta).</param>
public sealed record Part(byte[] Data, int Ttl = 0, bool Oob = false, byte[]? Fake = null);

/// <summary>ClientHello'yu DPI'ın yanlış okuyacağı, sunucunun ise doğru birleştireceği şekilde gönderme yöntemi.</summary>
/// <param name="Plan">null dönerse yöntem bu ClientHello'ya uygulanamaz.</param>
public sealed record Strategy(string Name, string Description, Func<ClientHello, Part[]?> Plan)
{
    public static readonly Strategy None = new("bolmesiz", "Olduğu gibi gönder (karşılaştırma)", h => [new(Record(h))]);

    /// <summary>Varsayılan deneme sırası (OOB yöntemleri 26.12.2026'da Superonline'da çalıştı); --test sonucu bunun önüne geçer.</summary>
    public static readonly IReadOnlyList<Strategy> All =
    [
        new("oob-bas", "1. bayttan sonra OOB baytı", h => WithOob(h, 1, 0)),
        new("oob-sni", "Alan adının ortasına OOB baytı", h => WithOob(h, Mid(h), 0)),
        new("ters-oob", "Alan adının ortasına OOB baytı, ters sıra", h => WithOob(h, Mid(h), 1)),
        new("baslik", "TCP'yi SNI'dan önceki bir extension başlığının 3. baytında kes", HeaderCut),
        new("ters-sni", "Alan adının ortasından böl, ikinci yarı önce ulaşsın", h => Reversed(h, Mid(h))),
        new("ters-bas", "İlk 2 bayttan böl, gerisi önce ulaşsın", h => Reversed(h, 2)),
        Decoy(3), Decoy(4), Decoy(5), Decoy(7),
        new("tcp-coklu", "3 TCP segmentine böl", h => Cut(Record(h), 2, Mid(h))),
        new("kayit-sni", "Alan adının ortasından 2 TLS kaydına böl", h => [new(Record(h, Mid(h) - 5))]),
    ];

    public static Strategy? Find(string name) => All.FirstOrDefault(s => s.Name == name);

    private static Strategy Decoy(int ttl) => new($"sahte-{ttl}", $"Önce {ttl} durak giden, zararsız adlı sahte ClientHello", h =>
    {
        if (!OperatingSystem.IsWindows() || h.Sni is null) return null;
        byte[] real = Record(h), fake = (byte[])real.Clone();
        Encoding.ASCII.GetBytes(DecoyName(h.SniLength)).CopyTo(fake, 5 + h.SniStart);
        return [new(real, ttl, Fake: fake)];
    });

    /// <summary>Aynı uzunlukta, engelli olmayan rastgele bir ad (uzunluk alanları bozulmasın diye).</summary>
    public static string DecoyName(int length)
    {
        string letters = Random.Shared.GetString("abcdefghijklmnoprstuvyz", Math.Max(1, length));
        return length > 5 ? letters[..^4] + ".com" : letters;
    }

    private static Part[] Reversed(ClientHello h, int cut)
    {
        byte[] r = Record(h);
        return [new(r[..cut], Ttl: 1), new(r[cut..])];
    }

    private static Part[] WithOob(ClientHello h, int cut, int ttl)
    {
        byte[] r = Record(h);
        return [new(r[..cut], ttl, Oob: true), new(r[cut..])];
    }

    /// <summary>Alan adının ortası, TLS kayıt başlığı dahil offset.</summary>
    private static int Mid(ClientHello h) =>
        5 + (h.Sni is null ? h.Handshake.Length / 2 : h.SniStart + h.SniLength / 2);

    private static byte[] Record(ClientHello h, params int[] cuts)
    {
        using var ms = new MemoryStream(h.Handshake.Length + 5 * (cuts.Length + 1));
        Span<byte> header = stackalloc byte[5];
        int start = 0;
        foreach (int end in cuts.Append(h.Handshake.Length))
        {
            if (end <= start) continue;
            header[0] = 0x16;
            BinaryPrimitives.WriteUInt16BigEndian(header[1..], h.RecordVersion);
            BinaryPrimitives.WriteUInt16BigEndian(header[3..], (ushort)(end - start));
            ms.Write(header);
            ms.Write(h.Handshake, start, end - start);
            start = end;
        }
        return ms.ToArray();
    }

    private static Part[] Cut(byte[] data, params int[] cuts)
    {
        var parts = new List<Part>();
        int start = 0;
        foreach (int end in cuts.Append(data.Length))
        {
            if (end <= start) continue;
            parts.Add(new(data[start..end]));
            start = end;
        }
        return [.. parts];
    }

    // DPI'ın bölünmüş başlığı doğru okuduğu extension'lar: SNI, supported_groups, ECH, eski ESNI/ECH ve GREASE.
    private static bool ReadsCorrectly(ushort type) =>
        type is 0x0000 or 0x000a or 0xfe0d or 0xffce or 0xfe0a || (type & 0x0f0f) == 0x0a0a;

    private static Part[]? HeaderCut(ClientHello h)
    {
        // Kesilen extension SNI'dan önce olmalı; yoksa DPI adı çoktan okumuş olur.
        foreach (var (type, offset) in h.Extensions)
        {
            if (type == 0) return null;
            if (!ReadsCorrectly(type)) return Cut(Record(h), 5 + offset + 3);
        }
        return null;
    }
}
