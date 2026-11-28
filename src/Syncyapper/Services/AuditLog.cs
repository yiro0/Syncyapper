using Discord;
using Discord.WebSocket;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Syncyapper.Data;

namespace Syncyapper.Services;

/// <summary>
/// Audit trail. Basic entries (register, sign up, withdraw) are kept when AuditLog:Enabled.
/// Verbose entries (profile edits, party moves, notifications) only when AuditLog:Verbose.
/// Entries go to the DB, the app log and optionally a Discord channel.
/// </summary>
public sealed class AuditLog(
    BotDbContext db,
    DiscordSocketClient client,
    IOptionsSnapshot<AuditLogOptions> options,
    ILogger<AuditLog> logger)
{
    public Task BasicAsync(ulong actorId, string action, ulong? targetId = null, int? eventId = null, string? details = null) =>
        WriteAsync(verbose: false, actorId, action, targetId, eventId, details);

    public Task VerboseAsync(ulong actorId, string action, ulong? targetId = null, int? eventId = null, string? details = null) =>
        WriteAsync(verbose: true, actorId, action, targetId, eventId, details);

    private async Task WriteAsync(bool verbose, ulong actorId, string action, ulong? targetId, int? eventId, string? details)
    {
        var opt = options.Value;
        if (!opt.Enabled || (verbose && !opt.Verbose)) return;

        var entry = new AuditEntry
        {
            AtUtc = DateTime.UtcNow,
            ActorUserId = actorId,
            TargetUserId = targetId,
            EventId = eventId,
            Action = action,
            Details = details
        };
        db.AuditEntries.Add(entry);
        await db.SaveChangesAsync();

        logger.LogInformation("AUDIT {Action} actor={Actor} target={Target} event={Event} {Details}",
            action, actorId, targetId, eventId, details);

        if (opt.ChannelId == 0) return;
        try
        {
            if (client.GetChannel(opt.ChannelId) is IMessageChannel channel)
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
            logger.LogWarning(ex, "Could not mirror audit entry to channel {Channel}", opt.ChannelId);
        }
    }
}
