using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Gecit;

[SupportedOSPlatform("windows")]
public static partial class WindowsIntegration
{
    private const string InternetSettings = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string BackupFile => Path.Combine(LocalAppData, "Gecit", "onceki-ayarlar.txt");

    public static Process[] DiscordProcesses() => Process.GetProcessesByName("Discord");

    /// <summary>Discord'u proxy ayarlarıyla başlatır.</summary>
    /// <param name="restart">true ise açık olan kapatılır; false ise Discord yalnızca öne gelir.</param>
    public static Process? LaunchDiscord(int port, bool restart = true)
    {
        string root = Path.Combine(LocalAppData, "Discord");
        string? exe = !Directory.Exists(root) ? null : Directory.GetDirectories(root, "app-*")
            .Select(d => (Path: Path.Combine(d, "Discord.exe"), Version: Version.TryParse(Path.GetFileName(d)[4..], out var v) ? v : new Version()))
            .Where(x => File.Exists(x.Path)).OrderByDescending(x => x.Version).Select(x => x.Path).FirstOrDefault();
        if (exe is null)
        {
            Log.Info($"Discord bulunamadı ({root}).");
            return null;
        }

        var running = DiscordProcesses();
        if (restart && running.Length > 0)
        {
            // Discord tek kopya çalışır; açıkken verilen yeni ayarlar yok sayılır.
            Log.Info("Discord açıktı, yeniden başlatılıyor.");
            foreach (var p in running)
            {
                try { p.Kill(); p.WaitForExit(3000); }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }

        string proxy = $"http://127.0.0.1:{port}";
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
        info.ArgumentList.Add($"--proxy-server={proxy}");  // Chromium tarafı
        foreach (var name in new[] { "HTTP_PROXY", "HTTPS_PROXY" }) info.Environment[name] = proxy; // güncelleyici
        info.Environment["NO_PROXY"] = "localhost,127.0.0.1";
        // Discord'un kendi logları bu pencereye karışmasın.
        info.RedirectStandardOutput = info.RedirectStandardError = true;
        var process = Process.Start(info)!;
        process.OutputDataReceived += static (_, _) => { };
        process.ErrorDataReceived += static (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    /// <summary>Tarayıcılar için kullanıcı düzeyinde PAC tanımlar. Yalnızca listedeki alan adları proxy'ye gider.</summary>
    public static void EnablePac(int port) => Change(key => key.SetValue("AutoConfigURL", $"http://127.0.0.1:{port}/proxy.pac"));

    /// <summary>
    /// Discord'un güncelleyicisi ortam değişkenlerini ve PAC'i değil, yalnızca bu ayarı okur.
    /// Bütün programları etkilediği için yalnızca Discord açılırken kısa süreliğine kullanılır.
    /// </summary>
    public static void EnableUserProxy(int port) => Change(key =>
    {
        key.SetValue("ProxyServer", $"127.0.0.1:{port}");
        key.SetValue("ProxyEnable", 1, RegistryValueKind.DWord);
    });

    private static void Change(Action<RegistryKey> apply)
    {
        lock (SettingsLock)
        {
            using var key = Registry.CurrentUser.CreateSubKey(InternetSettings);
            // Önceki çalıştırma düzgün kapanmadıysa yedek hâlâ duruyordur; üzerine yazma.
            if (!File.Exists(BackupFile))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(BackupFile)!);
                File.WriteAllLines(BackupFile, [
                    key.GetValue("AutoConfigURL") as string ?? "",
                    key.GetValue("ProxyServer") as string ?? "",
                    (key.GetValue("ProxyEnable") as int? ?? 0).ToString()]);
            }
            apply(key);
            NotifySettingsChanged();
        }
    }

    /// <summary>Kullanıcının kendi proxy ayarlarını geri yükler. Yedek yoksa hiçbir şeye dokunmaz.</summary>
    public static void RestoreSettings()
    {
        lock (SettingsLock)
        {
            if (!File.Exists(BackupFile)) return;
            string[] old = File.ReadAllLines(BackupFile);
            using var key = Registry.CurrentUser.CreateSubKey(InternetSettings);
            Put("AutoConfigURL", old.ElementAtOrDefault(0));
            Put("ProxyServer", old.ElementAtOrDefault(1));
            key.SetValue("ProxyEnable", old.ElementAtOrDefault(2) == "1" ? 1 : 0, RegistryValueKind.DWord);
            File.Delete(BackupFile);
            NotifySettingsChanged();

            void Put(string name, string? value)
            {
                if (string.IsNullOrEmpty(value)) key.DeleteValue(name, throwOnMissingValue: false);
                else key.SetValue(name, value);
            }
        }
    }

    private static readonly Lock SettingsLock = new();

    private static void NotifySettingsChanged()
    {
        InternetSetOption(0, 39, 0, 0); // SETTINGS_CHANGED
        InternetSetOption(0, 37, 0, 0); // REFRESH
    }

    [LibraryImport("wininet.dll", EntryPoint = "InternetSetOptionW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool InternetSetOption(nint handle, int option, nint buffer, int length);
}
