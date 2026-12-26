using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Xunit;

namespace Gecit.Tests;

public class ResolverTests
{
    private static readonly IPAddress Real = IPAddress.Parse("162.159.138.232");

    private static DnsSource Fixed(string ip, Action? onCall = null) => new("sabit", (_, _) =>
    {
        onCall?.Invoke();
        return Task.FromResult<(IPAddress[], int)>(([IPAddress.Parse(ip)], 60));
    });
    private static DnsSource Broken(Action? onCall = null) => new("kapalı", (_, _) =>
    {
        onCall?.Invoke();
        throw new SocketException((int)SocketError.ConnectionReset);
    });

    [Fact]
    public async Task Doh_works_over_http2_by_ip()
    {
        using var rsa = RSA.Create(2048);
        using var c = new CertificateRequest("CN=dns", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var cert = X509CertificateLoader.LoadPkcs12(c.Export(X509ContentType.Pfx), null);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseKestrelHttpsConfiguration().ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0, o => { o.Protocols = HttpProtocols.Http2; o.UseHttps(cert); }));
        await using var app = builder.Build();
        app.MapPost("/dns-query", async (HttpContext ctx) =>
        {
            using var ms = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(ms);
            byte[] q = ms.ToArray();
            q[2] |= 0x80; q[7] = 1;
            await ctx.Response.Body.WriteAsync((byte[])[.. q, 0xC0, 12, 0, 1, 0, 1, 0, 0, 0, 60, 0, 4, .. Real.GetAddressBytes()]);
        });
        await app.StartAsync();
        var source = DnsSource.Doh(new Uri(app.Urls.Single()).Authority, (_, _, _, _) => true);
        var r = await new Resolver([[source]]).AskAsync(source, "discord.com", default);
        Assert.Null(r.Error);
        Assert.Equal(Real, r.Ips.Single());
    }

    [Fact]
    public async Task Falls_to_system_dns_when_doh_is_blocked_and_stops_retrying()
    {
        int calls = 0;
        var r = new Resolver([[Broken(() => calls++)], [Fixed("162.159.138.232")]]);
        Assert.Equal(Real, (await r.ResolveAsync("discord.com", default)).Single());
        await r.ResolveAsync("discord.gg", default);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Forged_answer_is_rejected()
    {
        var r = new Resolver([[Fixed("195.175.254.2")], [Fixed("162.159.138.232")]]);
        Assert.Equal(Real, (await r.ResolveAsync("discord.com", default)).Single());
    }

    [Fact]
    public async Task Unresolvable_host_borrows_discord_ip()
    {
        // updates.discord.gg çözülmüyor, discord.com çözülüyor
        var r = new Resolver([[new DnsSource("kısmi", (h, _) => h == "discord.com"
            ? Task.FromResult<(IPAddress[], int)>(([Real], 60)) : throw new SocketException((int)SocketError.HostNotFound))]]);
        Assert.Equal(Real, (await r.ResolveAsync("updates.discord.gg", default)).Single());
        await Assert.ThrowsAnyAsync<IOException>(() => r.ResolveAsync("frankfurt.discord.media", default));
    }

    [Fact]
    public async Task Udp_source_reads_matching_reply()
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        _ = Task.Run(async () =>
        {
            var q = await server.ReceiveAsync();
            byte[] m = q.Buffer; m[2] |= 0x80; m[7] = 1;
            byte[] ok = [.. m, 0xC0, 12, 0, 1, 0, 1, 0, 0, 0, 60, 0, 4, .. Real.GetAddressBytes()];
            byte[] wrongId = [.. ok]; wrongId[0] ^= 0xFF;
            await server.SendAsync(wrongId, q.RemoteEndPoint);
            await server.SendAsync(ok, q.RemoteEndPoint);
        });
        var source = DnsSource.Udp("127.0.0.1", ((IPEndPoint)server.Client.LocalEndPoint!).Port);
        Assert.Equal(Real, (await new Resolver([[source]]).ResolveAsync("discord.com", default)).Single());
    }
}
