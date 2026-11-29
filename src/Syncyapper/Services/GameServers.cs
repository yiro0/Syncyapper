using Microsoft.Extensions.Options;

namespace Syncyapper.Services;

/// <summary>Looks up game servers from the GameServers config list by full name or 3-letter tag.</summary>
public sealed class GameServers(IOptionsMonitor<List<GameServer>> servers)
{
    public IReadOnlyList<GameServer> All => servers.CurrentValue;

    public GameServer? Find(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var text = input.Trim().Trim('[', ']');
        return All.FirstOrDefault(s => string.Equals(s.Name, text, StringComparison.OrdinalIgnoreCase))
            ?? All.FirstOrDefault(s => string.Equals(s.Tag, text, StringComparison.OrdinalIgnoreCase));
    }

    public IEnumerable<GameServer> Search(string? typed) =>
        string.IsNullOrWhiteSpace(typed)
            ? All
            : All.Where(s => s.Name.Contains(typed.Trim(), StringComparison.OrdinalIgnoreCase)
                          || s.Tag.StartsWith(typed.Trim(), StringComparison.OrdinalIgnoreCase));

    public static string FullName(string character, GameServer? server) =>
        server is null ? character : $"{character} [{server.Tag}]";
}
