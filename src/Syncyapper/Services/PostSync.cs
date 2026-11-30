namespace Syncyapper.Services;

/// <summary>Updates posts that missed a change, e.g. because the connection was down.</summary>
public sealed class PostSync(EventService events, EventBoard board, StalePosts stale, INotifier notifier)
{
    public async Task RunAsync()
    {
        if (stale.TakeAll())
            foreach (var ev in await events.ListPostedAsync())
                stale.Add(ev.Id, ev.GuildId);

        foreach (var (eventId, guildId) in stale.Snapshot())
        {
            if (notifier.Serves(guildId) && await events.GetAsync(guildId, eventId) is { } ev) await board.RefreshAsync(ev);
            else stale.Remove(eventId);
        }
    }
}
