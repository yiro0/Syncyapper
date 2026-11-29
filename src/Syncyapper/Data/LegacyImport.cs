using Microsoft.EntityFrameworkCore;

namespace Syncyapper.Data;

/// <summary>Moves single-server data and config into the server set in Bot:GuildId. Does nothing once moved.</summary>
public static class LegacyImport
{
    public static async Task RunAsync(BotDbContext db, BotOptions bot, AuditLogOptions audit)
    {
        if (bot.GuildId == 0) return;

        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Members.Where(m => m.GuildId == 0).ExecuteUpdateAsync(s => s.SetProperty(m => m.GuildId, bot.GuildId));
        await db.Events.Where(e => e.GuildId == 0).ExecuteUpdateAsync(s => s.SetProperty(e => e.GuildId, bot.GuildId));
        await db.AuditEntries.Where(a => a.GuildId == 0).ExecuteUpdateAsync(s => s.SetProperty(a => a.GuildId, bot.GuildId));

        if (!await db.GuildSettings.AnyAsync(g => g.GuildId == bot.GuildId))
        {
            var settings = new GuildSettings
            {
                GuildId = bot.GuildId,
                LogChannelId = audit.ChannelId == 0 ? null : audit.ChannelId,
                Logging = LogLevelSettings.From(audit)
            };
            if (bot.LeadRoleId != 0) settings.Roles.Add(new GuildRole { RoleId = bot.LeadRoleId, Kind = RoleKind.Lead });
            if (bot.MemberRoleId != 0) settings.Roles.Add(new GuildRole { RoleId = bot.MemberRoleId, Kind = RoleKind.Member });
            db.GuildSettings.Add(settings);
            await db.SaveChangesAsync();
        }
        await tx.CommitAsync();
    }
}
