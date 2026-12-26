using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.Versioning;

namespace Gecit;

/// <summary>Proxy, DNS ve Discord'u birlikte yöneten oturum. Konsol da Windows uygulaması da bunu kullanır.</summary>
public sealed class Session : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _launching = new(1, 1);
    private readonly ProxyServer _proxy;
    private Process? _discord;
    private bool _browser;

    public Resolver Resolver { get; } = new(DnsSource.Default());
    public StrategyMemory Memory { get; } = new(StrategyMemory.DefaultFile);
    public CancellationToken Stopping => _stop.Token;
    public int Port => _proxy.Port;
    public Task Completion { get; private set; } = Task.CompletedTask;

    public Session(IEnumerable<string>? domains = null, Strategy? forced = null) =>
        _proxy = new ProxyServer(new Domains(domains ?? Domains.Discord), Resolver.ResolveAsync, Memory) { Forced = forced };

    /// <param name="attempts">Port doluysa sıradaki kaç portun deneneceği.</param>
    public void Start(int port, int attempts = 1)
    {
        for (int i = 0; ; i++)
        {
            try { _proxy.Start(port + i); break; }
            catch (SocketException) when (i + 1 < attempts) { }
        }
        if (OperatingSystem.IsWindows()) WindowsIntegration.RestoreSettings(); // yarıda kalmış önceki oturumdan kalan
        Completion = _proxy.RunAsync(_stop.Token);
        Log.Info($"Proxy hazır: 127.0.0.1:{Port}");
    }

    /// <summary>Bizim başlattığımız Discord hâlâ açık mı?</summary>
    public bool DiscordIsOurs { get { try { return _discord is { HasExited: false }; } catch (InvalidOperationException) { return false; } } }

    [SupportedOSPlatform("windows")]
    public bool BrowserSupport
    {
        get => _browser;
        set
        {
            _browser = value;
            if (value) WindowsIntegration.EnablePac(Port);
            else WindowsIntegration.RestoreSettings();
            Log.Info(value ? "Tarayıcı desteği açık (yalnızca Discord adresleri)." : "Tarayıcı desteği kapalı.");
        }
    }

    /// <summary>Discord'u Geçit üzerinden açar. Zaten bizim açtığımız Discord çalışıyorsa yalnızca öne getirir.</summary>
    [SupportedOSPlatform("windows")]
    public async Task<bool> OpenDiscordAsync()
    {
        await _launching.WaitAsync(_stop.Token);
        try
        {
            if (DiscordIsOurs) return WindowsIntegration.LaunchDiscord(Port, restart: false) is not null;

            var updater = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnConnected(string host)
            {
                if (host.StartsWith("updates.discord", StringComparison.OrdinalIgnoreCase)) updater.TrySetResult();
            }
            _proxy.Connected += OnConnected;
            WindowsIntegration.EnableUserProxy(Port);
            try
            {
                _discord = WindowsIntegration.LaunchDiscord(Port);
                if (_discord is null) return false;
                Log.Info("Discord başlatıldı, güncelleyicisi bekleniyor...");
                await Task.WhenAny(updater.Task, Task.Delay(TimeSpan.FromSeconds(45), _stop.Token));
                if (updater.Task.IsCompleted) await Task.WhenAny(Task.Delay(TimeSpan.FromSeconds(10), _stop.Token)); // indirme de başlasın
                Log.Info(updater.Task.IsCompleted ? "Güncelleyici bağlandı." : "Güncelleyici Geçit üzerinden bağlanmadı.");
                return true;
            }
            finally
            {
                _proxy.Connected -= OnConnected;
                WindowsIntegration.RestoreSettings();
                if (_browser && !_stop.IsCancellationRequested) WindowsIntegration.EnablePac(Port);
                Log.Info("Windows proxy ayarı eski haline döndürüldü.");
            }
        }
        finally { _launching.Release(); }
    }

    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        if (OperatingSystem.IsWindows()) WindowsIntegration.RestoreSettings();
        _proxy.Dispose();
    }
}
