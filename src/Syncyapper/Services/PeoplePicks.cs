using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace Syncyapper.Services;

/// <summary>
/// People a Lead picked in the /reminders menu. A menu id is too short to hold many people, so they're kept here
/// for a while under a random key. One person is kept in the menu id itself. After a restart the keys are gone.
/// </summary>
public sealed class PeoplePicks(TimeProvider clock, IOptionsMonitor<ReminderOptions> options)
{
    private const string Prefix = "m";
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, IReadOnlyList<ulong> Users)> _picks = new();

    private TimeSpan KeepFor => TimeSpan.FromMinutes(options.CurrentValue.PickedPeopleMinutes);

    /// <summary>What to put in the menu id: the user id for one person, otherwise a key.</summary>
    public string Save(IReadOnlyList<ulong> users)
    {
        users = users.Distinct().ToList();
        if (users.Count == 1) return users[0].ToString();
        var now = clock.GetUtcNow();
        foreach (var (key, pick) in _picks)
            if (now - pick.At >= KeepFor) _picks.TryRemove(key, out _);
        var id = Prefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToLowerInvariant();
        _picks[id] = (now, users);
        return id;
    }

    /// <summary>The people behind a menu id. Null when the key is too old or unknown.</summary>
    public IReadOnlyList<ulong>? Find(string who) =>
        ulong.TryParse(who, out var one) ? [one]
        : _picks.TryGetValue(who, out var pick) && clock.GetUtcNow() - pick.At < KeepFor ? pick.Users
        : null;
}
