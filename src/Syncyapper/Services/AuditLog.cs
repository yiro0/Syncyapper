using Discord;
using Discord.WebSocket;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Syncyapper.Data;

namespace Syncyapper.Services;

/// <summary>
/// Audit trail. Basic entries (register, sign up, withdraw) are kept when logging is Basic or Verbose.
/// Verbose entries (profile edits, party moves, notifications) only when it is Verbose.
/// Entries go to the DB, the app log and the server's log channel if one is set.
/// </summary>
public sealed class AuditLog(
    BotDbContext db,
    DiscordSocketClient client,
    IOptionsSnapshot<AuditLogOptions> options,
    ILogger<AuditLog> logger)
{
    public Task BasicAsync(ulong guildId, ulong actorId, string action, ulong? targetId = null, int? eventId = null, string? details = null) =>
        WriteAsync(verbose: false, guildId, actorId, action, targetId, eventId, details);

    public Task VerboseAsync(ulong guildId, ulong actorId, string action, ulong? targetId = null, int? eventId = null, string? details = null) =>
        WriteAsync(verbose: true, guildId, actorId, action, targetId, eventId, details);

    private async Task WriteAsync(bool verbose, ulong guildId, ulong actorId, string action, ulong? targetId, int? eventId, string? details)
    {
        var settings = await db.GuildSettings.FindAsync(guildId);
        var level = settings?.Logging ?? LogLevelSettings.From(options.Value);
        if (level == LogLevelSetting.Off || (verbose && level != LogLevelSetting.Verbose)) return;

        var entry = new AuditEntry
        {
            GuildId = guildId,
            AtUtc = DateTime.UtcNow,
            ActorUserId = actorId,
            TargetUserId = targetId,
            EventId = eventId,
            Action = action,
            Details = details
        };
        db.AuditEntries.Add(entry);
        await db.SaveChangesAsync();

        logger.LogInformation("AUDIT {Action} guild={Guild} actor={Actor} target={Target} event={Event} {Details}",
            action, guildId, actorId, targetId, eventId, details);

        if (settings?.LogChannelId is not { } channelId) return;
        try
        {
            if (client.GetGuild(guildId)?.GetChannel(channelId) is IMessageChannel channel)
            {
                var line = $"<t:{new DateTimeOffset(entry.AtUtc).ToUnixTimeSeconds()}:f> **{action}** by <@{actorId}>"
                         + (targetId is { } t && t != actorId ? $" → <@{t}>" : "")
                         + (eventId is { } e ? $" (event #{e})" : "")
                         + (details is null ? "" : $" — {details}");
                await channel.SendMessageAsync(line, allowedMentions: AllowedMentions.None);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not mirror audit entry to channel {Channel}", channelId);
        }
    }
}
