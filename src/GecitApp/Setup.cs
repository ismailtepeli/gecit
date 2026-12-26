using Gecit;
using Microsoft.Win32;

namespace GecitApp;

/// <summary>Kısayollar ve Windows ile başlatma. Hepsi yalnızca bu kullanıcı içindir, yönetici izni gerekmez.</summary>
internal static class Setup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool StartsWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue("Gecit") is not null;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue("Gecit", $"\"{Environment.ProcessPath}\" --baslangic");
            else key.DeleteValue("Gecit", throwOnMissingValue: false);
        }
    }

    public static void Install()
    {
        StartsWithWindows = true;
        foreach (var folder in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.DesktopDirectory })
        {
            try
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
                dynamic link = shell.CreateShortcut(Path.Combine(Environment.GetFolderPath(folder), "Geçit.lnk"));
                link.TargetPath = Environment.ProcessPath;
                link.WorkingDirectory = AppContext.BaseDirectory;
                link.Description = "Discord'u Geçit üzerinden açar";
                link.Save();
            }
            catch (Exception e) { Log.Info($"Kısayol oluşturulamadı ({folder}): {e.Message}"); }
        }
        Log.Info("Kurulum tamam: kısayollar ve Windows ile başlatma ayarlandı.");
    }
}
