using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Gecit;

/// <summary>
/// Yalnızca 127.0.0.1'i dinleyen HTTP CONNECT proxy'si. Listedeki alan adlarında ClientHello'yu böler;
/// bağlantı kesilirse istemciye hissettirmeden sıradaki stratejiyi dener ve çalışanı hatırlar.
/// </summary>
public sealed class ProxyServer(
    Domains domains,
    Func<string, CancellationToken, Task<IPAddress[]>> resolve,
    StrategyMemory memory,
    Func<IPAddress, int, CancellationToken, Task<Socket>>? connect = null) : IDisposable
{
    private readonly Func<IPAddress, int, CancellationToken, Task<Socket>> _connect = connect ?? ConnectAsync;
    private Socket? _listener;

    public TimeSpan FirstByteTimeout { get; init; } = TimeSpan.FromSeconds(3);
    public int Port { get; private set; }

    /// <summary>Tek bir stratejiye sabitler; null ise otomatik seçilir.</summary>
    public Strategy? Forced { get; init; }

    /// <summary>Listedeki bir adrese bağlantı kurulduğunda alan adıyla tetiklenir.</summary>
    public event Action<string>? Connected;

    public void Start(int port)
    {
        _listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        _listener.Bind(new IPEndPoint(IPAddress.Loopback, port));
        _listener.Listen(256);
        Port = ((IPEndPoint)_listener.LocalEndPoint!).Port;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Socket client;
            try { client = await _listener!.AcceptAsync(ct); }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { continue; }
            _ = HandleAsync(client, ct);
        }
    }

    private async Task HandleAsync(Socket client, CancellationToken ct)
    {
        string target = "?";
        using (client)
        {
            try
            {
                client.NoDelay = true;
                using var headTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                headTimeout.CancelAfter(TimeSpan.FromSeconds(15));
                string? head = await ReadHeadAsync(client, headTimeout.Token);
                if (head is null) return;

                string[] line = head[..head.IndexOf("\r\n", StringComparison.Ordinal)].Split(' ');
                if (line.Length != 3) { await ReplyAsync(client, "400 Bad Request", "", ct); return; }
                target = line[1];

                if (line[0] == "CONNECT") await TunnelAsync(client, target, ct);
                else if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) await PlainHttpAsync(client, line, head, ct);
                else if (target == "/proxy.pac") await ReplyAsync(client, "200 OK", domains.ToPac(Port), ct);
                else await ReplyAsync(client, "404 Not Found", "", ct);
            }
            catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                if (!ct.IsCancellationRequested) Log.Debug($"{target}: {e.Message}");
            }
            catch (Exception e)
            {
                Log.Info($"Beklenmeyen hata ({target}): {e}");
            }
        }
    }

    private async Task TunnelAsync(Socket client, string authority, CancellationToken ct)
    {
        int colon = authority.LastIndexOf(':');
        if (colon < 1 || !ushort.TryParse(authority.AsSpan(colon + 1), out ushort port))
        {
            await ReplyAsync(client, "400 Bad Request", "", ct);
            return;
        }
        string host = authority[..colon].Trim('[', ']');
        bool split = port == 443 && domains.Contains(host);

        IPAddress[] ips;
        try { ips = await ResolveAsync(host, split, ct); }
        catch (Exception e) when (e is IOException or SocketException)
        {
            Log.Info($"✗ {host}: {e.Message}");
            await ReplyAsync(client, "502 Bad Gateway", "", ct);
            return;
        }

        if (!split)
        {
            using var direct = await ConnectAnyAsync(ips, port, ct);
            await EstablishedAsync(client, ct);
            await RelayAsync(client, direct, ct);
            return;
        }

        await EstablishedAsync(client, ct);
        var (hello, raw) = await ReadClientHelloAsync(client, ct);
        if (hello is null)
        {
            // TLS değil: bölecek bir şey yok, okunanı aynen ilet.
            using var direct = await ConnectAnyAsync(ips, port, ct);
            await Sender.SendAsync(direct, raw, ct);
            await RelayAsync(client, direct, ct);
            return;
        }

        foreach (var strategy in Forced is null ? memory.Order() : [Forced])
        {
            if (strategy.Plan(hello) is not { } plan) continue;
            var (upstream, reply) = await TryAsync(hello, strategy, plan, ips, port, ct);
            if (upstream is null) { memory.Failed(strategy); continue; }
            using (upstream)
            {
                if (memory.Succeeded(strategy)) Log.Info($"Çalışan yöntem bulundu: {strategy.Name}");
                Log.Debug($"✓ {host} ({strategy.Name})");
                Connected?.Invoke(host);
                await Sender.SendAsync(client, reply!, ct);
                await RelayAsync(client, upstream, ct);
            }
            return;
        }
        Log.Info($"✗ {host}: hiçbir yöntem sonuç vermedi.");
    }

    /// <summary>Stratejiyi dener. Sunucudan gerçek bir handshake kaydı gelirse açık soketi ve ilk baytları döner.</summary>
    private async Task<(Socket? Upstream, byte[]? Reply)> TryAsync(
        ClientHello hello, Strategy strategy, Part[] plan, IPAddress[] ips, int port, CancellationToken ct)
    {
        Socket? s = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            s = await ConnectAnyAsync(ips, port, ct);
            timeout.CancelAfter(FirstByteTimeout);
            await Sender.SendPlanAsync(s, plan, timeout.Token);
            var buffer = new byte[16 * 1024];
            int n = await s.ReceiveAsync(buffer, timeout.Token);
            if (n > 0 && buffer[0] == 0x16) return (s, buffer[..n]);
            Log.Debug($"{hello.Sni}: {strategy.Name} → {(n == 0 ? "bağlantı kapatıldı" : $"TLS uyarısı/beklenmeyen yanıt 0x{buffer[0]:x2}")}");
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is SocketException or IOException or OperationCanceledException)
        {
            Log.Debug($"{hello.Sni}: {strategy.Name} → {(e is OperationCanceledException ? "yanıt yok" : e.Message)}");
        }
        s?.Dispose();
        return default;
    }

    private async Task<IPAddress[]> ResolveAsync(string host, bool blocked, CancellationToken ct)
    {
        if (!blocked)
        {
            // Engelli olmayan adreslerde Windows'un DNS'i hem hızlı hem doğrudur.
            try { return await Dns.GetHostAddressesAsync(host, ct); }
            catch (SocketException) { }
        }
        return await resolve(host, ct);
    }

    private async Task PlainHttpAsync(Socket client, string[] line, string head, CancellationToken ct)
    {
        if (!Uri.TryCreate(line[1], UriKind.Absolute, out var uri)) { await ReplyAsync(client, "400 Bad Request", "", ct); return; }
        using var up = await ConnectAnyAsync(await ResolveAsync(uri.Host, domains.Contains(uri.Host), ct), uri.Port, ct);
        var headers = head.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Skip(1).Where(h =>
            !h.StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase) && !h.StartsWith("Connection:", StringComparison.OrdinalIgnoreCase));
        string request = $"{line[0]} {uri.PathAndQuery} {line[2]}\r\n{string.Join("\r\n", headers)}\r\nConnection: close\r\n\r\n";
        await Sender.SendAsync(up, Encoding.Latin1.GetBytes(request), ct);
        await RelayAsync(client, up, ct);
    }

    private static async Task<string?> ReadHeadAsync(Socket s, CancellationToken ct)
    {
        // Bayt bayt okuyoruz ki başlıktan sonraki tünel verisini yanlışlıkla yutmayalım.
        var data = new List<byte>(512);
        var one = new byte[1];
        while (data.Count < 32 * 1024)
        {
            if (await s.ReceiveAsync(one, ct) == 0) return null;
            data.Add(one[0]);
            if (one[0] == '\n' && data.Count >= 4 && data[^2] == '\r' && data[^3] == '\n' && data[^4] == '\r')
                return Encoding.Latin1.GetString([.. data]);
        }
        return null;
    }

    private static async Task<(ClientHello? Hello, byte[] Raw)> ReadClientHelloAsync(Socket s, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30)); // tarayıcılar yedek bağlantı açıp bekletebilir
        var raw = new MemoryStream();
        var handshake = new MemoryStream();
        ushort version = 0;
        while (true)
        {
            var header = new byte[5];
            int got = await ReadExactAsync(s, header, 1, timeout.Token);
            if (got == 0) throw new IOException("istemci veri göndermeden kapattı");
            raw.Write(header, 0, 1);
            if (header[0] != 0x16) return (null, raw.ToArray());
            await FillAsync(s, header.AsMemory(1), timeout.Token);
            raw.Write(header, 1, 4);

            int length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(3));
            if (length is 0 or > 16384) return (null, raw.ToArray());
            var body = new byte[length];
            await FillAsync(s, body, timeout.Token);
            raw.Write(body);
            if (handshake.Length == 0) version = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(1));
            handshake.Write(body);

            byte[] h = handshake.ToArray();
            if (h[0] != 0x01) return (null, raw.ToArray());
            if (h.Length < 4) continue;
            int need = 4 + ((h[1] << 16) | (h[2] << 8) | h[3]);
            if (need > 65536 || h.Length > need) return (null, raw.ToArray());
            if (h.Length == need) return (ClientHello.Parse(h, version), raw.ToArray());
        }
    }

    private static async Task<int> ReadExactAsync(Socket s, byte[] b, int count, CancellationToken ct) =>
        await s.ReceiveAsync(b.AsMemory(0, count), ct);

    private static async Task FillAsync(Socket s, Memory<byte> b, CancellationToken ct)
    {
        while (b.Length > 0)
        {
            int n = await s.ReceiveAsync(b, ct);
            if (n == 0) throw new IOException("istemci bağlantıyı yarıda kesti");
            b = b[n..];
        }
    }

    private async Task<Socket> ConnectAnyAsync(IPAddress[] ips, int port, CancellationToken ct)
    {
        Exception? last = null;
        foreach (var ip in ips.Take(4))
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            try { return await _connect(ip, port, timeout.Token); }
            catch (Exception e) when (!ct.IsCancellationRequested && e is SocketException or OperationCanceledException) { last = e; }
        }
        throw new IOException($"sunucuya bağlanılamadı ({last?.Message})");
    }

    private static async Task<Socket> ConnectAsync(IPAddress ip, int port, CancellationToken ct)
    {
        var s = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try { await s.ConnectAsync(ip, port, ct); return s; }
        catch { s.Dispose(); throw; }
    }

    private static async Task RelayAsync(Socket a, Socket b, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        await Task.WhenAll(PumpAsync(a, b, stop), PumpAsync(b, a, stop));
    }

    private static async Task PumpAsync(Socket from, Socket to, CancellationTokenSource stop)
    {
        var buffer = new byte[32 * 1024];
        try
        {
            int n;
            while ((n = await from.ReceiveAsync(buffer, stop.Token)) > 0)
                for (int sent = 0; sent < n;)
                    sent += await to.SendAsync(buffer.AsMemory(sent, n - sent), stop.Token);
            to.Shutdown(SocketShutdown.Send); // karşı yön açık kalabilir
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException or ObjectDisposedException)
        {
            await stop.CancelAsync();
        }
    }

    private static Task EstablishedAsync(Socket c, CancellationToken ct) =>
        Sender.SendAsync(c, "HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), ct);

    private static Task ReplyAsync(Socket c, string status, string body, CancellationToken ct) =>
        Sender.SendAsync(c, Encoding.UTF8.GetBytes(
            $"HTTP/1.1 {status}\r\nContent-Type: application/x-ns-proxy-autoconfig\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}"), ct);

    public void Dispose() => _listener?.Dispose();
}
