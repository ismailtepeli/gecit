using System.Diagnostics;
using System.Net.Sockets;
using Gecit;
using Microsoft.Win32;

namespace GecitApp;

/// <summary>Bildirim alanındaki uygulama. Proxy'yi çalıştırır, Discord'u açar ve Geçit'siz açılan Discord'u yakalar.</summary>
internal sealed class TrayApp : ApplicationContext
{
    public static readonly string DataFolder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Gecit");
    public static readonly string LogFile = Path.Combine(DataFolder, "gecit.log");

    private readonly Session _session = new();
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _status = new() { Enabled = false };
    private readonly ToolStripMenuItem _openItem, _testItem;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    private readonly EventWaitHandle _open, _quit;
    private readonly List<DateTime> _catches = [];
    private bool _busy, _gaveUp, _closed;
    private int _foreignSeconds;

    public TrayApp(EventWaitHandle open, EventWaitHandle quit, bool openDiscord)
    {
        (_open, _quit) = (open, quit);
        // async işlerin devamı arayüz iş parçacığında çalışsın
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());

        _openItem = new ToolStripMenuItem("Discord'u aç", null, (_, _) => OpenDiscord());
        _openItem.Font = new Font(_openItem.Font, FontStyle.Bold);
        _testItem = new ToolStripMenuItem("Bağlantıyı test et", null, async (_, _) => await TestAsync(showLog: true));
        var browser = new ToolStripMenuItem("Tarayıcıda da kullan") { CheckOnClick = true };
        browser.CheckedChanged += (_, _) => _session.BrowserSupport = browser.Checked;
        var startup = new ToolStripMenuItem("Windows ile başlat") { CheckOnClick = true, Checked = Setup.StartsWithWindows };
        startup.CheckedChanged += (_, _) => Setup.StartsWithWindows = startup.Checked;

        var menu = new ContextMenuStrip();
        menu.Items.AddRange([
            _status, new ToolStripSeparator(), _openItem, browser, startup, new ToolStripSeparator(),
            _testItem, new ToolStripMenuItem("Günlüğü aç", null, (_, _) => ShowLog()), new ToolStripSeparator(),
            new ToolStripMenuItem("Çıkış", null, (_, _) => Quit())]);

        _icon = new NotifyIcon
        {
            Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? SystemIcons.Application,
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => OpenDiscord();
        SystemEvents.SessionEnding += OnSessionEnding;
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Begin(openDiscord);
    }

    private async void Begin(bool openDiscord)
    {
        try { _session.Start(8881, attempts: 10); }
        catch (SocketException e)
        {
            SetStatus("Proxy açılamadı");
            Notify("Geçit başlatılamadı", e.Message, ToolTipIcon.Error);
            return;
        }
        SetStatus("Çalışıyor");
        if (_session.Memory.IsEmpty)
        {
            Notify("İlk açılış", "Hattınızda çalışan yöntem aranıyor, bir dakika kadar sürebilir.");
            await TestAsync(showLog: false);
        }
        if (openDiscord) OpenDiscord();
    }

    private async void OpenDiscord()
    {
        if (_busy) return;
        _busy = true;
        _openItem.Enabled = false;
        SetStatus("Discord açılıyor...");
        try
        {
            if (!await Task.Run(_session.OpenDiscordAsync))
                Notify("Discord bulunamadı", "Discord bu kullanıcı için kurulu görünmüyor.", ToolTipIcon.Warning);
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Log.Info($"Discord açılamadı: {e}");
            Notify("Discord açılamadı", e.Message, ToolTipIcon.Error);
        }
        finally
        {
            _busy = false;
            _foreignSeconds = 0;
            if (!_closed) { _openItem.Enabled = true; SetStatus("Çalışıyor"); }
        }
    }

    private void Tick()
    {
        if (_quit.WaitOne(0)) { Quit(); return; }
        if (_open.WaitOne(0)) { _gaveUp = false; OpenDiscord(); }
        if (!_busy) CatchForeignDiscord();
    }

    /// <summary>
    /// Discord kendi simgesinden, Windows açılışından ya da güncelleme sonrası Geçit'siz açılırsa bağlanamaz.
    /// Birkaç saniye bekleyip Geçit üzerinden yeniden başlatır; döngüye girmemek için 5 dakikada en fazla 3 kez.
    /// </summary>
    private void CatchForeignDiscord()
    {
        if (_gaveUp || _session.DiscordIsOurs) { _foreignSeconds = 0; return; }
        var processes = WindowsIntegration.DiscordProcesses();
        foreach (var p in processes) p.Dispose();
        if (processes.Length == 0) { _foreignSeconds = 0; return; }
        if (++_foreignSeconds < 5) return;

        _foreignSeconds = 0;
        _catches.RemoveAll(t => t < DateTime.UtcNow.AddMinutes(-5));
        if (_catches.Count >= 3)
        {
            _gaveUp = true;
            Log.Info("Discord art arda Geçit'siz açıldı, otomatik yakalama durduruldu.");
            Notify("Discord Geçit'siz açılıyor", "Discord'u Geçit simgesine çift tıklayarak açmayı deneyin.", ToolTipIcon.Warning);
            return;
        }
        _catches.Add(DateTime.UtcNow);
        Log.Info("Discord Geçit'siz açılmış, Geçit üzerinden yeniden başlatılıyor.");
        OpenDiscord();
    }

    private async Task TestAsync(bool showLog)
    {
        _testItem.Enabled = false;
        SetStatus("Bağlantı test ediliyor...");
        try
        {
            int result = await Task.Run(() => Diagnostics.RunAsync(_session.Resolver, _session.Memory, _session.Stopping));
            if (result == 0) Notify("Test tamam", "Bu hatta çalışan yöntemler bulundu.");
            else Notify("Test tamam", "Bazı adresler için çalışan yöntem bulunamadı. Ayrıntılar günlükte.", ToolTipIcon.Warning);
            if (showLog) ShowLog();
        }
        catch (OperationCanceledException) { }
        finally { if (!_closed) { _testItem.Enabled = true; SetStatus("Çalışıyor"); } }
    }

    private void SetStatus(string text)
    {
        _status.Text = text;
        _icon.Text = $"Geçit: {text}";
    }

    private void Notify(string title, string text, ToolTipIcon icon = ToolTipIcon.Info)
    {
        if (!_closed) _icon.ShowBalloonTip(5000, title, text, icon);
    }

    private static void ShowLog() => Process.Start(new ProcessStartInfo("notepad.exe", $"\"{LogFile}\"") { UseShellExecute = false });

    private void OnSessionEnding(object? sender, SessionEndingEventArgs e) => _session.Dispose();

    private void Quit()
    {
        if (_closed) return;
        _closed = true;
        _timer.Stop();
        _icon.Visible = false;
        _session.Dispose();
        Log.Info("Geçit kapatıldı.");
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.SessionEnding -= OnSessionEnding;
            _session.Dispose();
            _timer.Dispose();
            _icon.Dispose();
        }
        base.Dispose(disposing);
    }
}
