namespace Gecit;

/// <summary>Bölme uygulanacak alan adları (alt alan adları dahil). Diğer trafiğe dokunulmaz.</summary>
public sealed class Domains(IEnumerable<string> names)
{
    public static readonly string[] Discord =
    [
        "discord.com", "discord.gg", "discord.media", "discordapp.com", "discordapp.net", "discordcdn.com",
        "discord.co", "discord.dev", "discord.gift", "discord.new", "discordstatus.com", "discordsays.com",
        "discordactivities.com", "dis.gd",
    ];

    public IReadOnlyList<string> Names { get; } = [.. names.Select(n => n.Trim().ToLowerInvariant()).Distinct()];

    public bool Contains(string host) => Names.Any(d =>
        host.Equals(d, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + d, StringComparison.OrdinalIgnoreCase));

    /// <summary>Yalnızca listedeki adları proxy'ye yollayan PAC dosyası. Proxy kapalıysa doğrudan bağlanır.</summary>
    public string ToPac(int port) =>
        $$"""
        function FindProxyForURL(url, host) {
          var d = [{{string.Join(", ", Names.Select(n => $"\"{n}\""))}}];
          for (var i = 0; i < d.length; i++)
            if (host === d[i] || dnsDomainIs(host, "." + d[i])) return "PROXY 127.0.0.1:{{port}}; DIRECT";
          return "DIRECT";
        }
        """;
}
