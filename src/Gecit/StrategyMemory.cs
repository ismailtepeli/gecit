namespace Gecit;

/// <summary>Hangi yöntemin bu hatta çalıştığını tutar; çalışanlar önce, art arda başarısız olanlar en son denenir.</summary>
public sealed class StrategyMemory
{
    private readonly Lock _lock = new();
    private readonly List<string> _good = [];
    private readonly Dictionary<string, int> _fails = [];
    private readonly string? _file;

    public StrategyMemory(string? file = null)
    {
        _file = file;
        if (file is not null && File.Exists(file))
            _good.AddRange(File.ReadAllLines(file).Where(n => Strategy.Find(n) is not null));
    }

    public static string DefaultFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Gecit", "yontemler.txt");

    public bool IsEmpty { get { lock (_lock) return _good.Count == 0; } }

    public Strategy[] Order()
    {
        lock (_lock)
            return [.. Strategy.All.OrderBy(s =>
            {
                int fails = _fails.GetValueOrDefault(s.Name), good = _good.IndexOf(s.Name);
                return fails < 3 && good >= 0 ? good : fails == 0 ? 100 : 200;
            })];
    }

    /// <returns>Yöntem ilk kez çalıştıysa true.</returns>
    public bool Succeeded(Strategy s)
    {
        lock (_lock)
        {
            _fails.Remove(s.Name);
            if (_good.Contains(s.Name)) return false;
            _good.Add(s.Name);
            Save();
            return true;
        }
    }

    public void Failed(Strategy s) { lock (_lock) _fails[s.Name] = _fails.GetValueOrDefault(s.Name) + 1; }

    public void Replace(IEnumerable<Strategy> working)
    {
        lock (_lock) { _good.Clear(); _fails.Clear(); _good.AddRange(working.Select(s => s.Name)); Save(); }
    }

    private void Save()
    {
        if (_file is null) return;
        try { Directory.CreateDirectory(Path.GetDirectoryName(_file)!); File.WriteAllLines(_file, _good); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Debug($"Yöntem kaydedilemedi: {e.Message}"); }
    }
}
