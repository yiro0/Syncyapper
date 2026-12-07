using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Syncyapper.Data;

namespace Syncyapper.Services;

/// <summary>Sends event posts and keeps them in sync with the database, in the style set in config.</summary>
public sealed class EventPosts(
    EventService events,
    EventBoard board,
    INotifier notifier,
    StalePosts stale,
    BackupFiles backups,
    TimeProvider clock,
    IOptionsSnapshot<PostOptions> options,
    ILogger<EventPosts> logger)
{
    /// <summary>Posts a new event. If Discord doesn't accept the configured style, the simple one is used.</summary>
    public async Task<EditResult> PublishAsync(SanctuaryEvent ev)
    {
        using var _ = await stale.LockAsync(ev.Id);
        return await SendAsync(ev, options.Value.Style);
    }

    /// <summary>Updates the posts of several events. False if any of them couldn't be updated.</summary>
    public async Task<bool> RefreshAllAsync(IEnumerable<int> eventIds)
    {
        var all = true;
        foreach (var id in eventIds)
            if (await events.GetFreshAsync(id) is { } ev) all &= await RefreshAsync(ev);
        return all;
    }

    /// <summary>Updates the posts of upcoming events this character is on, after its name, class, CP or GS changed.</summary>
    public async Task<bool> RefreshCharacterAsync(int characterId) => await RefreshAllAsync(await events.UpcomingWithAsync(characterId));

    /// <summary>Brings the post up to date. False = it still shows old data (retried later if that can help).</summary>
    public async Task<bool> RefreshAsync(SanctuaryEvent ev)
    {
        using var _ = await stale.LockAsync(ev.Id);
        if (await events.GetFreshAsync(ev.Id) is not { } current) return true;
        await backups.WriteAsync(current);
        if (current.MessageId == 0) return true;

        var result = await UpdateAsync(current);
        if (result == EditResult.Failed) stale.Add(current.Id, current.GuildId);
        else stale.Remove(current.Id);
        return result == EditResult.Done;
    }

    /// <summary>Sends the event again as a new message, with everything as it is in the database, and deletes the old one.</summary>
    public async Task<EditResult> RepostAsync(SanctuaryEvent ev, ulong? channelId = null, PostStyle? style = null)
    {
        using var _ = await stale.LockAsync(ev.Id);
        if (await events.GetFreshAsync(ev.Id) is not { } current) return EditResult.Rejected;
        stale.AllowUpgrade(ev.Id);
        return await ReplaceAsync(current, style ?? options.Value.Style, channelId ?? current.ChannelId);
    }

    private async Task<EditResult> UpdateAsync(SanctuaryEvent ev)
    {
        var wanted = options.Value.Style;
        if (ev.PostStyle == PostStyle.V1 && wanted == PostStyle.V2 && stale.MayUpgrade(ev.Id))
        {
            var upgraded = await EditAsync(ev, PostStyle.V2);
            if (upgraded == EditResult.Done) await events.SetPostAsync(ev.Id, ev.ChannelId, ev.MessageId, PostStyle.V2);
            if (upgraded != EditResult.Invalid) return upgraded;
            logger.LogWarning("Discord didn't accept event {Event} as V2, its post stays V1", ev.Id);
            stale.ForbidUpgrade(ev.Id);
        }

        var canReplace = ev.Status != EventStatus.Cancelled && ev.StartsAtUtc > clock.GetUtcNow().UtcDateTime;
        if (ev.PostStyle == PostStyle.V2 && wanted == PostStyle.V1 && canReplace)
            return await ReplaceAsync(ev, PostStyle.V1, ev.ChannelId);

        var result = await EditAsync(ev, ev.PostStyle);
        if (result != EditResult.Invalid || ev.PostStyle == PostStyle.V1 || !canReplace) return result;

        logger.LogWarning("Discord doesn't accept event {Event} as V2 anymore, sending it again as V1", ev.Id);
        stale.ForbidUpgrade(ev.Id);
        return await ReplaceAsync(ev, PostStyle.V1, ev.ChannelId);
    }

    private async Task<EditResult> ReplaceAsync(SanctuaryEvent ev, PostStyle style, ulong channelId)
    {
        var (oldChannel, oldMessage) = (ev.ChannelId, ev.MessageId);
        ev.ChannelId = channelId;
        var result = await SendAsync(ev, style);
        if (result == EditResult.Done && oldMessage != 0) await notifier.DeleteAsync(oldChannel, oldMessage);
        return result;
    }

    private async Task<EditResult> SendAsync(SanctuaryEvent ev, PostStyle style)
    {
        var (result, id) = Build(ev, style) is { } content ? await notifier.SendPostAsync(ev.ChannelId, content) : (EditResult.Invalid, 0);
        if (result == EditResult.Invalid && style == PostStyle.V2)
        {
            logger.LogWarning("Discord didn't accept event {Event} as V2, sending it as V1", ev.Id);
            stale.ForbidUpgrade(ev.Id);
            style = PostStyle.V1;
            (result, id) = await notifier.SendPostAsync(ev.ChannelId, board.Build(ev, style));
        }
        if (result != EditResult.Done) return result;

        (ev.MessageId, ev.PostStyle) = (id, style);
        await events.SetPostAsync(ev.Id, ev.ChannelId, id, style);
        stale.Remove(ev.Id);
        if (await events.GetFreshAsync(ev.Id) is { } saved) await backups.WriteAsync(saved);
        return result;
    }

    private async Task<EditResult> EditAsync(SanctuaryEvent ev, PostStyle style) =>
        Build(ev, style) is { } content ? await notifier.EditPostAsync(ev.ChannelId, ev.MessageId, content) : EditResult.Invalid;

    /// <summary>Null when the library refuses to build it.</summary>
    private PostContent? Build(SanctuaryEvent ev, PostStyle style)
    {
        try
        {
            return board.Build(ev, style);
        }
        catch (Exception ex) when (style == PostStyle.V2)
        {
            logger.LogError(ex, "Event {Event} can't be built as V2", ev.Id);
            return null;
        }
    }
}
