using System.Collections.Concurrent;

namespace Syncyapper.Services;

/// <summary>Events whose post on Discord may be older than the database. Kept in memory: after a restart every post is updated anyway.</summary>
public sealed class StalePosts
{
    private readonly ConcurrentDictionary<int, ulong> _guilds = new();
    private int _all;

    public void Add(int eventId, ulong guildId) => _guilds[eventId] = guildId;
    public void Remove(int eventId) => _guilds.TryRemove(eventId, out _);

    /// <summary>Asks for every current post to be updated once.</summary>
    public void AddAll() => Interlocked.Exchange(ref _all, 1);
    public bool TakeAll() => Interlocked.Exchange(ref _all, 0) == 1;

    public IReadOnlyList<(int EventId, ulong GuildId)> Snapshot() => _guilds.Select(p => (p.Key, p.Value)).ToList();
}
