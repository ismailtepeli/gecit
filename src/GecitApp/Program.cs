using Gecit;

namespace GecitApp;

internal static class Program
{
    private const string InstanceName = @"Local\Gecit.TekKopya", OpenName = @"Local\Gecit.Ac", QuitName = @"Local\Gecit.Kapat";

    [STAThread]
    private static void Main(string[] args)
    {
        using var open = new EventWaitHandle(false, EventResetMode.AutoReset, OpenName);
        using var quit = new EventWaitHandle(false, EventResetMode.AutoReset, QuitName);
        using var instance = new Mutex(false, InstanceName);

        bool first = Acquire(instance, 0);
        if (args.Contains("--kapat"))
        {
            if (!first)
            {
                quit.Set();
                first = Acquire(instance, 15_000);
            }
            if (first) instance.ReleaseMutex();
            return;
        }
        if (!first)
        {
            open.Set(); // zaten açık: ondan Discord'u açmasını iste
            return;
        }

        Directory.CreateDirectory(TrayApp.DataFolder);
        Log.CopyConsoleTo(TrayApp.LogFile);
        ApplicationConfiguration.Initialize();
        Application.ThreadException += (_, e) => Log.Info($"Beklenmeyen hata: {e.Exception}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Info($"Beklenmeyen hata: {e.ExceptionObject}");
        if (args.Contains("--kur")) Setup.Install();

        using (var app = new TrayApp(open, quit, openDiscord: !args.Contains("--baslangic"))) Application.Run(app);
        instance.ReleaseMutex();
    }

    private static bool Acquire(Mutex m, int timeout)
    {
        try { return m.WaitOne(timeout); }
        catch (AbandonedMutexException) { return true; } // önceki kopya çökmüş
    }
}
