using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;

namespace Gecit;

/// <summary>Bir alan adını çözmenin tek bir yolu.</summary>
public sealed record DnsSource(string Name, Func<string, CancellationToken, Task<(IPAddress[] Ips, int Ttl)>> Query)
{
    /// <summary>DNS over HTTPS (RFC 8484).</summary>
    public static DnsSource Doh(string authority, RemoteCertificateValidationCallback? validate = null)
    {
        var http = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = validate },
            ConnectCallback = async (ctx, ct) =>
            {
                var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try { await s.ConnectAsync(ctx.DnsEndPoint, ct); return new NetworkStream(s, ownsSocket: true); }
                catch { s.Dispose(); throw; }
            },
        });
        return new($"DoH {authority}", async (host, ct) =>
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"https://{authority}/dns-query")
            {
                Version = HttpVersion.Version20,
                VersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
                Content = new ByteArrayContent(DnsWire.BuildQuery(host)),
            };
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/dns-message");
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/dns-message"));
            using var res = await http.SendAsync(req, ct);
            res.EnsureSuccessStatusCode();
            return DnsWire.ParseResponse(await res.Content.ReadAsByteArrayAsync(ct));
        });
    }

    /// <summary>53 dışındaki bir porttan düz DNS; ISS genelde yalnızca 53'ü yakalar.</summary>
    public static DnsSource Udp(string ip, int port) => new($"UDP {ip}:{port}", async (host, ct) =>
    {
        using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        await s.ConnectAsync(IPAddress.Parse(ip), port, ct);
        ushort id = (ushort)Random.Shared.Next(1, 65536);
        await s.SendAsync(DnsWire.BuildQuery(host, id), ct);
        var buffer = new byte[4096];
        while (true)
        {
            int n = await s.ReceiveAsync(buffer, ct);
            if (n >= 12 && buffer[0] == id >> 8 && buffer[1] == (byte)id) return DnsWire.ParseResponse(buffer[..n]);
        }
    });

    public static readonly DnsSource System = new("Windows DNS ayarı", async (host, ct) =>
        (await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, ct), 300));

    /// <summary>Kademeler sırayla, kademe içindekiler aynı anda denenir.</summary>
    public static DnsSource[][] Default() =>
    [
        [Doh("1.1.1.1"), Doh("8.8.8.8"), Doh("9.9.9.9")],
        [Udp("208.67.222.222", 5353), Udp("9.9.9.9", 9953)],
        [System],
    ];
}
