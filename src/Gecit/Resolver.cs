using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace Gecit;

/// <summary>
/// Kademeli DNS: DoH, olmazsa farklı portlu DNS, olmazsa Windows'un DNS'i. Yanlış bir IP güvenlik sorunu
/// yaratmaz (sertifikayı Discord istemcisi doğrular); yine de sahte olduğu belli cevaplar elenir.
/// </summary>
public sealed class Resolver(DnsSource[][] tiers)
{
    private readonly ConcurrentDictionary<string, (IPAddress[] Ips, DateTime Expires)> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly DateTime[] _skipUntil = new DateTime[tiers.Length];

    public IEnumerable<DnsSource> Sources => tiers.SelectMany(t => t);
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(3);

    public async Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct)
    {
        if (IPAddress.TryParse(host, out var literal)) return [literal];
        if (_cache.TryGetValue(host, out var hit) && hit.Expires > DateTime.UtcNow) return hit.Ips;

        for (int t = 0; t < tiers.Length; t++)
        {
            bool last = t == tiers.Length - 1;
            if (!last && _skipUntil[t] > DateTime.UtcNow) continue;
            var (ips, ttl, answered) = await RaceAsync(tiers[t], host, ct);
            if (ips.Length > 0)
            {
                _cache[host] = (ips, DateTime.UtcNow.AddSeconds(Math.Clamp(ttl, 30, 3600)));
                return ips;
            }
            // Hiç cevap vermeyen kademe için her sorguda yeniden beklemeyelim.
            if (!answered && !last)
            {
                _skipUntil[t] = DateTime.UtcNow.AddMinutes(5);
                Log.Debug($"DNS: {t + 1}. kademeye ulaşılamadı, 5 dk atlanacak");
            }
        }

        // Discord'un Cloudflare adresleri ortaktır; doğru siteyi IP değil, TLS'teki ad seçer.
        if (OnCloudflare(host) && !host.Equals("discord.com", StringComparison.OrdinalIgnoreCase))
        {
            Log.Debug($"{host} çözülemedi, discord.com'un IP'si deneniyor");
            return await ResolveAsync("discord.com", ct);
        }
        throw new IOException($"{host} hiçbir DNS kaynağından çözülemedi");
    }

    private async Task<(IPAddress[] Ips, int Ttl, bool Answered)> RaceAsync(DnsSource[] sources, string host, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pending = sources.Select(s => AskAsync(s, host, stop.Token)).ToList();
        bool answered = false;
        while (pending.Count > 0)
        {
            var done = await Task.WhenAny(pending);
            pending.Remove(done);
            var r = await done;
            answered |= r.Error is null;
            if (r.Ips.Length == 0) continue;
            await stop.CancelAsync();
            return (r.Ips, r.Ttl, true);
        }
        ct.ThrowIfCancellationRequested();
        return ([], 0, answered);
    }

    /// <summary>Tek kaynağa sorar; hata fırlatmaz, nedenini metin olarak döner.</summary>
    public async Task<(IPAddress[] Ips, int Ttl, string? Error)> AskAsync(DnsSource source, string host, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            var (ips, ttl) = await source.Query(host, timeout.Token).WaitAsync(timeout.Token);
            var good = ips.Where(ip => Plausible(host, ip)).ToArray();
            return good.Length == 0 && ips.Length > 0
                ? ([], 0, $"sahte cevap ({ips[0]})")
                : (good, ttl, null);
        }
        catch (OperationCanceledException) { return ([], 0, "yanıt yok (zaman aşımı)"); }
        catch (Exception e) when (e is HttpRequestException or IOException or SocketException or InvalidDataException)
        {
            return ([], 0, e.GetBaseException().Message);
        }
    }

    // Ses sunucuları (discord.media) Cloudflare'de değildir.
    private static readonly Domains CloudflareHosted = new(Domains.Discord.Where(d => d != "discord.media"));
    private static bool OnCloudflare(string host) => CloudflareHosted.Contains(host);

    // https://www.cloudflare.com/ips-v4
    private static readonly IPNetwork[] Cloudflare =
    [
        .. new[]
        {
            "173.245.48.0/20", "103.21.244.0/22", "103.22.200.0/22", "103.31.4.0/22", "141.101.64.0/18",
            "108.162.192.0/18", "190.93.240.0/20", "188.114.96.0/20", "197.234.240.0/22", "198.41.128.0/17",
            "162.158.0.0/15", "104.16.0.0/13", "104.24.0.0/14", "172.64.0.0/13", "131.0.72.0/22",
        }.Select(n => IPNetwork.Parse(n)),
    ];

    public static bool Plausible(string host, IPAddress ip)
    {
        if (OnCloudflare(host)) return Cloudflare.Any(n => n.Contains(ip));
        byte[] b = ip.GetAddressBytes();
        return b.Length != 4 || !(b[0] is 0 or 10 or 127 || (b[0] == 192 && b[1] == 168) || (b[0] == 172 && b[1] is >= 16 and < 32));
    }
}
