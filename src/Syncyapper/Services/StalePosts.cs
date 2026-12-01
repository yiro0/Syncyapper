using System.Collections.Concurrent;

namespace Syncyapper.Services;

/// <summary>
/// What's known about posts since the bot started: which may be older than the database, and which can't be V2.
/// After a restart every post is updated anyway.
/// </summary>
public sealed class StalePosts
{
    private readonly ConcurrentDictionary<int, ulong> _guilds = new();
    private readonly ConcurrentDictionary<int, bool> _noUpgrade = new();
    private readonly ConcurrentDictionary<int, SemaphoreSlim> _locks = new();
    private int _all;

    public void Add(int eventId, ulong guildId) => _guilds[eventId] = guildId;
    public void Remove(int eventId) => _guilds.TryRemove(eventId, out _);

    /// <summary>Asks for every current post to be updated once.</summary>
    public void AddAll() => Interlocked.Exchange(ref _all, 1);
    public bool TakeAll() => Interlocked.Exchange(ref _all, 0) == 1;

    public IReadOnlyList<(int EventId, ulong GuildId)> Snapshot() => _guilds.Select(p => (p.Key, p.Value)).ToList();

    public void ForbidUpgrade(int eventId) => _noUpgrade[eventId] = true;
    public void AllowUpgrade(int eventId) => _noUpgrade.TryRemove(eventId, out _);
    public bool MayUpgrade(int eventId) => !_noUpgrade.ContainsKey(eventId);

    /// <summary>One change to a post at a time, so an older update can't overwrite a newer one.</summary>
    public async Task<IDisposable> LockAsync(int eventId)
    {
        var gate = _locks.GetOrAdd(eventId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        return new Release(gate);
    }

    private sealed class Release(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}
