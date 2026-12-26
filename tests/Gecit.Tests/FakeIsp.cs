using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Gecit.Tests;

/// <summary>Gerçek bir TLS sunucusunun önüne, seçilen davranışta bir DPI koyar. Engellediğinde RST atar.</summary>
public sealed class FakeIsp : IDisposable
{
    public enum Dpi
    {
        /// <summary>TCP'yi birleştirir ama yalnızca ilk TLS kaydını okur.</summary>
        FirstRecordOnly,
        /// <summary>Daha akıllı: TLS kayıtlarını da birleştirir ama yalnızca ilk TCP segmentinde.</summary>
        FirstSegmentAllRecords,
        /// <summary>Superonline'da ölçülen hata: ilk segment bir extension başlığının ortasında biterse vazgeçip geçirir.</summary>
        HeaderBug,
        /// <summary>Kusursuz: her şeyi birleştirir.</summary>
        Perfect,
    }

    private readonly TcpListener _dpi = new(IPAddress.Loopback, 0), _server = new(IPAddress.Loopback, 0);
    private readonly X509Certificate2 _cert;
    private int _blocked;
    public int Blocked => _blocked;
    public int Port => ((IPEndPoint)_dpi.LocalEndpoint).Port;

    public int ServerPort => ((IPEndPoint)_server.LocalEndpoint).Port;

    public FakeIsp(Dpi mode)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=discord.com", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var c = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        _cert = X509CertificateLoader.LoadPkcs12(c.Export(X509ContentType.Pfx), null);
        _dpi.Start(); _server.Start();
        _ = ServeAsync();
        _ = InspectAsync(mode);
    }

    private async Task ServeAsync()
    {
        while (true)
        {
            var c = await _server.AcceptTcpClientAsync();
            _ = Task.Run(async () =>
            {
                using var tls = new SslStream(c.GetStream());
                await tls.AuthenticateAsServerAsync(_cert);
                var b = new byte[65536]; int n;
                while ((n = await tls.ReadAsync(b)) > 0) await tls.WriteAsync(b.AsMemory(0, n)); // echo
            });
        }
    }

    private async Task InspectAsync(Dpi mode)
    {
        while (true)
        {
            var c = await _dpi.AcceptSocketAsync();
            _ = Task.Run(async () =>
            {
                var seen = new List<byte>(); var b = new byte[65536]; int first = 0;
                var next = c.ReceiveAsync(b.AsMemory()).AsTask();
                do // hat 60 ms susana kadar topla
                {
                    int n = await next;
                    if (n == 0) return;
                    if (first == 0) first = n;
                    seen.AddRange(b[..n]);
                    next = c.ReceiveAsync(b.AsMemory()).AsTask();
                } while (await Task.WhenAny(next, Task.Delay(60)) == next);

                byte[] all = [.. seen];
                byte[] view = mode switch
                {
                    Dpi.FirstRecordOnly => Handshake(all, 1),
                    Dpi.FirstSegmentAllRecords => Handshake(all[..first], 99),
                    Dpi.HeaderBug when ClientHello.FromSingleRecord(all) is { } h &&
                        h.Extensions.Any(e => first - 5 - e.Offset is 2 or 3 && e.Type is not (0 or 10 or 0x2a2a)) => [],
                    _ => Handshake(all, 99),
                };
                if (Encoding.ASCII.GetString(view).Contains("discord.com"))
                {
                    Interlocked.Increment(ref _blocked);
                    c.LingerState = new LingerOption(true, 0);
                    c.Close(); // RST
                    return;
                }
                using var up = new Socket(SocketType.Stream, ProtocolType.Tcp);
                await up.ConnectAsync(_server.LocalEndpoint);
                await up.SendAsync(all.AsMemory());
                using var a = new NetworkStream(c, true); using var z = new NetworkStream(up);
                await Task.WhenAny(Task.Run(async () =>
                {
                    for (int n; (n = await next) > 0; next = c.ReceiveAsync(b.AsMemory()).AsTask()) await z.WriteAsync(b.AsMemory(0, n));
                }), z.CopyToAsync(a));
            });
        }
    }

    private static byte[] Handshake(byte[] raw, int maxRecords)
    {
        var body = new List<byte>();
        for (int p = 0; p + 5 <= raw.Length && maxRecords-- > 0;)
        {
            int len = BinaryPrimitives.ReadUInt16BigEndian(raw.AsSpan(p + 3));
            body.AddRange(raw.Skip(p + 5).Take(len));
            p += 5 + len;
        }
        return [.. body];
    }

    public void Dispose() { _dpi.Dispose(); _server.Dispose(); }
}
