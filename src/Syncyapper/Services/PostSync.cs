namespace Syncyapper.Services;

/// <summary>Updates posts that missed a change, e.g. because the connection was down.</summary>
public sealed class PostSync(EventService events, EventPosts posts, StalePosts stale, BackupFiles backups, INotifier notifier)
{
    public async Task RunAsync()
    {
        if (stale.TakeAll())
        {
            backups.DeleteOld();
            foreach (var ev in await events.ListPostedAsync())
                stale.Add(ev.Id, ev.GuildId);
        }

        foreach (var (eventId, guildId) in stale.Snapshot())
        {
            if (notifier.Serves(guildId) && await events.GetFreshAsync(eventId) is { } ev) await posts.RefreshAsync(ev);
            else stale.Remove(eventId);
        }
    }
}
