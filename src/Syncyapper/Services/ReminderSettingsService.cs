using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Syncyapper.Data;

namespace Syncyapper.Services;

/// <summary>Which reminders a server, or one event, uses.</summary>
public sealed class ReminderSettingsService(
    BotDbContext db,
    AuditLog audit,
    IOptionsSnapshot<ReminderOptions> options,
    IOptionsSnapshot<AuditLogOptions> logDefaults)
{
    /// <summary>eventId = null changes the whole server. preset = null on an event goes back to the server's setting.</summary>
    public async Task<Result<bool>> SetAsync(ulong guildId, ulong leadId, int? eventId, ReminderPreset? preset, string? custom)
    {
        if (preset == ReminderPreset.Custom)
        {
            var rules = ReminderRules.Parse(custom, options.Value);
            if (!rules.Ok) return Result<bool>.Fail($"{rules.Error}\n{ReminderRules.Syntax}");
        }
        else custom = null;

        if (eventId is { } id)
        {
            var ev = await db.Events.FirstOrDefaultAsync(e => e.GuildId == guildId && e.Id == id);
            if (ev is null) return Result<bool>.Fail("Event not found.");
            ev.Reminders = preset;
            ev.CustomReminders = custom;
        }
        else
        {
            var settings = await db.GuildSettings.FirstOrDefaultAsync(g => g.GuildId == guildId);
            if (settings is null)
            {
                settings = new GuildSettings { GuildId = guildId, Logging = LogLevelSettings.From(logDefaults.Value) };
                db.GuildSettings.Add(settings);
            }
            settings.Reminders = preset ?? ReminderPreset.Default;
            settings.CustomReminders = custom;
        }
        await db.SaveChangesAsync();
        await audit.BasicAsync(guildId, leadId, "reminders", eventId: eventId, details: custom ?? preset?.ToString() ?? "server setting");
        return Result<bool>.Success(true);
    }

    /// <summary>What's in effect, as text.</summary>
    public async Task<string> DescribeAsync(ulong guildId, int? eventId)
    {
        var settings = await db.GuildSettings.AsNoTracking().FirstOrDefaultAsync(g => g.GuildId == guildId);
        var ev = eventId is { } id ? await db.Events.AsNoTracking().FirstOrDefaultAsync(e => e.GuildId == guildId && e.Id == id) : null;
        var (preset, custom) = InEffect(ev, settings);
        var text = preset switch
        {
            ReminderPreset.None => "no automatic reminders",
            ReminderPreset.Custom => custom,
            _ => options.Value.Default
        };
        return $"**{preset}**: {text}";
    }

    public static (ReminderPreset Preset, string? Custom) InEffect(SanctuaryEvent? ev, GuildSettings? settings) =>
        ev?.Reminders is { } own ? (own, ev.CustomReminders) : (settings?.Reminders ?? ReminderPreset.Default, settings?.CustomReminders);
}
