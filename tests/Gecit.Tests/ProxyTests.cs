using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Xunit;
using Dpi = Gecit.Tests.FakeIsp.Dpi;

namespace Gecit.Tests;

public class ProxyTests
{
    private static readonly IPAddress[] Loopback = [IPAddress.Loopback];

    private static ProxyServer StartProxy(FakeIsp isp, Domains? domains = null, StrategyMemory? memory = null)
    {
        var proxy = new ProxyServer(domains ?? new Domains(Domains.Discord), (_, _) => Task.FromResult(Loopback), memory ?? new StrategyMemory(),
            async (_, _, ct) => // DNS ne derse desin sahte ISS'ye bağlan
            {
                var s = new Socket(SocketType.Stream, ProtocolType.Tcp);
                await s.ConnectAsync(IPAddress.Loopback, isp.Port, ct);
                return s;
            }) { FirstByteTimeout = TimeSpan.FromSeconds(2) };
        proxy.Start(0);
        _ = proxy.RunAsync(CancellationToken.None);
        return proxy;
    }

    private static async Task<SslStream> OpenAsync(ProxyServer proxy, string host = "discord.com")
    {
        var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, proxy.Port);
        var net = tcp.GetStream();
        await net.WriteAsync(Encoding.ASCII.GetBytes($"CONNECT {host}:443 HTTP/1.1\r\nHost: {host}:443\r\n\r\n"));
        var reply = new byte[39];
        await net.ReadExactlyAsync(reply);
        Assert.StartsWith("HTTP/1.1 200", Encoding.ASCII.GetString(reply));
        var tls = new SslStream(net, false, (_, _, _, _) => true);
        await tls.AuthenticateAsClientAsync(host).WaitAsync(TimeSpan.FromSeconds(30));
        return tls;
    }

    [Theory]
    [InlineData("bolmesiz", Dpi.FirstRecordOnly, "KESİLDİ")]
    [InlineData("kayit-sni", Dpi.FirstRecordOnly, "GEÇTİ")]
    [InlineData("tcp-coklu", Dpi.FirstRecordOnly, "KESİLDİ")]
    [InlineData("tcp-coklu", Dpi.FirstSegmentAllRecords, "GEÇTİ")]
    [InlineData("kayit-sni", Dpi.Perfect, "KESİLDİ")]
    [InlineData("baslik", Dpi.HeaderBug, "GEÇTİ")]
    [InlineData("tcp-coklu", Dpi.HeaderBug, "KESİLDİ")]
    public async Task Chrome_probe_reports_what_the_dpi_does(string name, Dpi dpi, string expected)
    {
        using var isp = new FakeIsp(dpi);
        string result = await Diagnostics.ProbeChromeAsync("discord.com", Loopback[0], Named(name), default, isp.Port);
        Assert.StartsWith(expected, result);
    }

    /// <summary>Her yöntem, gerçek bir TLS sunucusunda bozulmadan tamamlanmalı.</summary>
    [Theory]
    [InlineData("baslik")]
    [InlineData("ters-sni")]
    [InlineData("ters-bas")]
    [InlineData("oob-bas")]
    [InlineData("oob-sni")]
    [InlineData("ters-oob")]
    [InlineData("tcp-coklu")]
    [InlineData("kayit-sni")]
    public async Task Server_understands_every_strategy(string name)
    {
        using var isp = new FakeIsp(Dpi.Perfect);
        Assert.StartsWith("GEÇTİ", await Diagnostics.ProbeChromeAsync("discord.com", Loopback[0], Named(name), default, isp.ServerPort));
        string full = await Diagnostics.ProbeAsync("discord.com", Loopback[0], Named(name), default, isp.ServerPort, (_, _, _, _) => true);
        Assert.True(full.StartsWith("GEÇTİ") || full == "uygulanamaz");
    }

    private static Strategy Named(string name) => Strategy.All.Append(Strategy.None).Single(s => s.Name == name);

    [Fact]
    public async Task Proxy_passes_and_relays_large_data_intact()
    {
        using var isp = new FakeIsp(Dpi.FirstRecordOnly);
        using var proxy = StartProxy(isp);
        await using var tls = await OpenAsync(proxy);
        byte[] sent = RandomNumberGenerator.GetBytes(3_000_000), got = new byte[sent.Length];
        await Task.WhenAll(tls.WriteAsync(sent).AsTask(), tls.ReadExactlyAsync(got).AsTask()).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(sent.AsSpan().SequenceEqual(got));
    }

    [Fact]
    public async Task Proxy_falls_back_silently_and_remembers()
    {
        string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".txt");
        var memory = new StrategyMemory(file);
        using var isp = new FakeIsp(Dpi.FirstRecordOnly);
        using var proxy = StartProxy(isp, memory: memory);
        await using (await OpenAsync(proxy)) { }
        Assert.Equal("kayit-sni", memory.Order()[0].Name);
        int before = isp.Blocked;
        Assert.True(before > 0);
        await using (await OpenAsync(proxy)) { }
        Assert.Equal(before, isp.Blocked);
        Assert.Equal("kayit-sni", new StrategyMemory(file).Order()[0].Name); // yeniden açılışta da hatırlanır
        File.Delete(file);
    }

    [Fact]
    public async Task Proxy_gives_up_cleanly_on_perfect_dpi()
    {
        using var isp = new FakeIsp(Dpi.Perfect);
        using var proxy = StartProxy(isp);
        await Assert.ThrowsAnyAsync<IOException>(() => OpenAsync(proxy));
    }

    [Fact]
    public async Task Unlisted_domains_are_not_split()
    {
        using var isp = new FakeIsp(Dpi.FirstRecordOnly);
        using var proxy = StartProxy(isp, new Domains(["baska.com"]));
        await Assert.ThrowsAnyAsync<IOException>(() => OpenAsync(proxy)); // bölünmediği için engellenir
        Assert.Equal(1, isp.Blocked);
    }

    [Fact]
    public async Task Pac_is_served()
    {
        using var isp = new FakeIsp(Dpi.FirstRecordOnly);
        using var proxy = StartProxy(isp);
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        string pac = await http.GetStringAsync($"http://127.0.0.1:{proxy.Port}/proxy.pac");
        Assert.Contains($"PROXY 127.0.0.1:{proxy.Port}; DIRECT", pac);
    }

    [Theory]
    [InlineData("discord.com", true)]
    [InlineData("gateway.discord.gg", true)]
    [InlineData("notdiscord.com", false)]
    [InlineData("discord.com.evil.net", false)]
    public void Domain_matching(string host, bool expected) => Assert.Equal(expected, new Domains(Domains.Discord).Contains(host));

    [Fact]
    public void Header_cut_skips_grease_and_lands_before_sni()
    {
        var hello = ChromeHello.Build("discord.com");
        Assert.Equal("discord.com", hello.Sni);
        var parts = Named("baslik").Plan(hello)!;
        Assert.Equal(2, parts.Length);
        Assert.Equal(new byte[] { 0x2a, 0x2a, 0, 0, 0, 0x17, 0 }, parts[0].Data[^7..]);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(11)]
    [InlineData(40)]
    public void Decoy_name_keeps_length(int length) => Assert.Equal(length, Strategy.DecoyName(length).Length);

    [Fact]
    public void Dns_response_with_cname_and_compression()
    {
        byte[] m = [0,0,0x81,0x80,0,1,0,2,0,0,0,0, .. DnsWire.BuildQuery("a.discord.com")[12..],
            0xC0,12,0,5,0,1,0,0,1,0,0,2,0xC0,14,
            0xC0,14,0,1,0,1,0,0,0,60,0,4,162,159,1,2];
        var (ips, ttl) = DnsWire.ParseResponse(m);
        Assert.Equal("162.159.1.2", Assert.Single(ips).ToString());
        Assert.Equal(60, ttl);
        Assert.Throws<InvalidDataException>(() => DnsWire.ParseResponse(m[..^3]));
    }
}
