using System.Text;

namespace Gecit;

public static class Log
{
    public static bool Verbose { get; set; }
    private static TextWriter? _file;
    public static void Info(string m) => Console.WriteLine($"{DateTime.Now:HH:mm:ss}  {m}");

    /// <summary>Ayrıntılar kayıt dosyasına her zaman, ekrana yalnızca --ayrinti ile yazılır.</summary>
    public static void Debug(string m)
    {
        if (Verbose) Info("· " + m);
        else _file?.WriteLine($"{DateTime.Now:HH:mm:ss}  · {m}");
    }

    /// <summary>Konsola yazılan her şeyi dosyaya da yazar; pencere kapansa bile çıktı kalır.</summary>
    public static void CopyConsoleTo(string file)
    {
        try
        {
            var writer = TextWriter.Synchronized(new StreamWriter(new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true });
            _file = writer;
            Console.SetOut(TextWriter.Synchronized(new Tee(Console.Out, writer)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Info($"Kayıt dosyası açılamadı: {e.Message}"); }
    }

    private sealed class Tee(TextWriter a, TextWriter b) : TextWriter
    {
        public override Encoding Encoding => a.Encoding;
        public override void Write(char value) { a.Write(value); b.Write(value); }
        public override void Write(string? value) { a.Write(value); b.Write(value); }
        public override void WriteLine(string? value) { a.WriteLine(value); b.WriteLine(value); }
    }
}
