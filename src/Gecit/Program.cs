using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Gecit;

Console.OutputEncoding = Encoding.UTF8;

const string Help = """
    Gecit: Discord için DPI atlatan yerel proxy

      Gecit                    Proxy'yi açar ve Discord uygulamasını onunla başlatır
      Gecit --test             Hangi yöntemin bu hatta çalıştığını dener, sonucu yazar
      Gecit --tarayici         Ayrıca tarayıcılarda da çalışsın (kapanınca geri alır)
      Gecit --yalniz-proxy     Discord'u başlatmaz, sadece proxy'yi açar

      --port N                 Varsayılan 8881
      --yontem AD              Tek yönteme sabitler (adlar --test çıktısında)
      --alan ad.com            Listeye alan adı ekler (tekrarlanabilir)
      --kayit DOSYA            Çıktıyı dosyaya da yazar
      --ayrinti                Her bağlantıyı yazar
    """;

int port = 8881;
bool test = false, browser = false, proxyOnly = false;
Strategy? forced = null;
var names = new List<string>(Domains.Discord);

for (int i = 0; i < args.Length; i++)
{
    string? Next() => i + 1 < args.Length ? args[++i] : null;
    switch (args[i])
    {
        case "--test": test = true; break;
        case "--tarayici": browser = true; break;
        case "--yalniz-proxy": proxyOnly = true; break;
        case "--ayrinti": Log.Verbose = true; break;
        case "--kayit" when Next() is { Length: > 0 } f: Log.CopyConsoleTo(f); break;
        case "--port" when ushort.TryParse(Next(), out ushort p) && p > 0: port = p; break;
        case "--yontem" when Next() is { } name && Strategy.Find(name) is { } s: forced = s; break;
        case "--alan" when Next() is { Length: > 0 } d: names.Add(d); break;
        default:
            Console.WriteLine(Help);
            return args[i] is "--yardim" or "--help" or "-h" ? 0 : 1;
    }
}

using var session = new Session(names, forced);
if (test)
{
    int code = await Diagnostics.RunAsync(session.Resolver, session.Memory, session.Stopping);
    if (OperatingSystem.IsWindows() && !Console.IsInputRedirected) { Console.Write("\nKapatmak için Enter..."); Console.ReadLine(); }
    return code;
}
if (session.Memory.IsEmpty && forced is null)
{
    Console.WriteLine("İlk açılış: hattınızda çalışan yöntem aranıyor (1-2 dakika sürebilir).\n");
    if (await Diagnostics.RunAsync(session.Resolver, session.Memory, session.Stopping) == 2) return 1;
    Console.WriteLine();
}

try { session.Start(port); }
catch (SocketException e)
{
    Console.WriteLine($"{port} portu açılamadı ({e.Message}). Gecit zaten açık olabilir; değilse --port ile başka port verin.");
    return 1;
}

// Ctrl+C, pencerenin kapatılması ve oturum kapanışı
using var s1 = PosixSignalRegistration.Create(PosixSignal.SIGINT, c => { c.Cancel = true; session.Dispose(); });
using var s2 = PosixSignalRegistration.Create(PosixSignal.SIGHUP, _ => session.Dispose());
using var s3 = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c => { c.Cancel = true; session.Dispose(); });

if (OperatingSystem.IsWindows())
{
    if (!proxyOnly) await session.OpenDiscordAsync();
    if (browser && !session.Stopping.IsCancellationRequested) session.BrowserSupport = true;
}
Log.Info("Discord'u kullandığınız sürece bu pencere açık kalsın. Çıkış: Ctrl+C");
await session.Completion;
return 0;
