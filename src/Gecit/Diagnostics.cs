using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;

namespace Gecit;

/// <summary>Her yöntemi gerçek Discord sunucularında dener, tabloyu basar ve çalışanları kaydeder.</summary>
public static class Diagnostics
{
    private static readonly string[] Hosts = ["discord.com", "gateway.discord.gg", "updates.discord.com", "cdn.discordapp.com"];

    public static async Task<int> RunAsync(Resolver resolver, StrategyMemory memory, CancellationToken ct)
    {
        Console.WriteLine($"Geçit {typeof(Diagnostics).Assembly.GetName().Version?.ToString(3)}\n\n1) DNS sunucularına bağlantı (TCP 443)");
        string[] servers = ["1.1.1.1", "8.8.8.8", "9.9.9.9"];
        foreach (var line in await Task.WhenAll(servers.Select(async ip => $"  {ip,-34}{await TcpAsync(ip, ct)}"))) Console.WriteLine(line);

        Console.WriteLine("\n2) DNS kaynakları (discord.com)");
        foreach (var line in await Task.WhenAll(resolver.Sources.Select(async s =>
        {
            var r = await resolver.AskAsync(s, "discord.com", ct);
            return $"  {s.Name,-34}{(r.Error is not null ? "✗ " + r.Error : r.Ips.Length == 0 ? "✗ boş cevap" : "✓ " + r.Ips[0])}";
        }))) Console.WriteLine(line);

        Console.WriteLine("\n3) Kullanılacak adresler");
        var ips = new Dictionary<string, IPAddress[]>();
        foreach (var host in Hosts)
        {
            try { ips[host] = await resolver.ResolveAsync(host, ct); }
            catch (IOException) { }
            Console.WriteLine($"  {host,-34}{(ips.TryGetValue(host, out var found) ? string.Join(", ", found.Take(2)) : "ÇÖZÜLEMEDİ")}");
        }
        if (ips.Count == 0)
        {
            Console.WriteLine("\nHiçbir DNS kaynağı doğru cevap vermedi. Çıktının tamamını saklayın.");
            return 2;
        }

        // Uygulama Chromium'dur; güncelleyici ise SNI'ı başta yollayan farklı bir TLS kütüphanesi kullanır.
        (string Title, string Host, bool Chrome)[] columns =
        [
            ("discord.com", "discord.com", true), ("gateway", "gateway.discord.gg", true),
            ("güncelleyici", "updates.discord.com", false), ("cdn (engelsiz)", "cdn.discordapp.com", true),
        ];
        Console.WriteLine("\n4) DPI denemesi");
        Console.WriteLine($"  {"yöntem",-12}{string.Concat(columns.Select(c => $"{c.Title,-17}"))}");
        var app = new List<Strategy>();
        var updater = new List<Strategy>();
        // Yöntemsiz deneme sonda: DPI'ın önceki engeli hatırlama ihtimali diğer sonuçları bozmasın.
        foreach (var strategy in Strategy.All.Append(Strategy.None))
        {
            var r = await Task.WhenAll(columns.Select(c => !ips.TryGetValue(c.Host, out var ip) ? Task.FromResult("DNS yok")
                : c.Chrome ? ProbeChromeAsync(c.Host, ip[0], strategy, ct) : ProbeAsync(c.Host, ip[0], strategy, ct)));
            Console.WriteLine($"  {strategy.Name,-12}{string.Concat(r.Select(x => $"{x,-17}"))}");
            if (strategy == Strategy.None) continue;
            if (Passed(r[0]) && Passed(r[1])) app.Add(strategy);
            if (Passed(r[2])) updater.Add(strategy);
        }

        // Her ikisinde çalışan yöntemler öne.
        memory.Replace(app.Intersect(updater).Concat(app).Concat(updater).Distinct());
        Console.WriteLine($"\nUygulama:     {Names(app)}\nGüncelleyici: {Names(updater)}");
        return app.Count > 0 && updater.Count > 0 ? 0 : app.Count + updater.Count > 0 ? 1 : 2;
    }

    private static bool Passed(string result) => result.StartsWith("GEÇTİ");
    private static string Names(List<Strategy> s) => s.Count == 0 ? "ÇALIŞAN YÖNTEM YOK" : string.Join(", ", s.Select(x => x.Name));

    private static async Task<string> TcpAsync(string ip, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        using var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try { await s.ConnectAsync(IPAddress.Parse(ip), 443, timeout.Token); return "✓ bağlandı"; }
        catch (OperationCanceledException) { return "✗ yanıt yok (zaman aşımı)"; }
        catch (SocketException e) { return $"✗ {e.SocketErrorCode}"; }
    }

    /// <summary>Tam TLS bağlantısı kurar (Windows'un TLS kütüphanesiyle).</summary>
    public static Task<string> ProbeAsync(string host, IPAddress ip, Strategy strategy, CancellationToken ct, int port = 443,
        RemoteCertificateValidationCallback? validate = null) => ProbeCoreAsync(ip, port, async (socket, token) =>
    {
        await using var tls = new SslStream(new FirstWriteStream(socket, strategy), false, validate);
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, token);
        return true;
    }, ct);

    /// <summary>Chromium tipi ClientHello yollar ve ServerHello bekler.</summary>
    public static Task<string> ProbeChromeAsync(string host, IPAddress ip, Strategy strategy, CancellationToken ct, int port = 443) =>
        ProbeCoreAsync(ip, port, async (socket, token) =>
        {
            var plan = strategy.Plan(ChromeHello.Build(host)) ?? throw new NotSupportedException();
            await Sender.SendPlanAsync(socket, plan, token);
            var reply = new byte[6];
            for (int n = 0; n < reply.Length;)
            {
                int got = await socket.ReceiveAsync(reply.AsMemory(n), token);
                if (got == 0) throw new IOException();
                n += got;
            }
            return reply[0] == 0x16 && reply[5] == 2;
        }, ct);

    private static async Task<string> ProbeCoreAsync(IPAddress ip, int port, Func<Socket, CancellationToken, Task<bool>> attempt, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            var start = System.Diagnostics.Stopwatch.StartNew();
            await socket.ConnectAsync(ip, port, timeout.Token);
            return await attempt(socket, timeout.Token) ? $"GEÇTİ {start.ElapsedMilliseconds} ms" : "TLS uyarısı";
        }
        catch (NotSupportedException) { return "uygulanamaz"; }
        catch (OperationCanceledException) { return "yanıt yok"; }
        catch (AuthenticationException) { return "TLS hatası"; }
        catch (Exception e) when (e is IOException or SocketException)
        {
            Log.Debug(e.Message);
            return e.Message.StartsWith("TransmitFile") ? "gönderilemedi" : "KESİLDİ";
        }
    }
}
