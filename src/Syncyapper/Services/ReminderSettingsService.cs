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

    /// <summary>The group reminders in effect for the server, or for one event.</summary>
    public async Task<IReadOnlyList<ReminderRule>> RulesAsync(ulong guildId, int? eventId)
    {
        var (preset, custom) = await InEffectAsync(guildId, eventId);
        return preset switch
        {
            ReminderPreset.None => [],
            ReminderPreset.Custom => ReminderRules.Parse(custom, options.Value).Value ?? [],
            _ => ReminderRules.Parse(options.Value.Default, options.Value).Value ?? []
        };
    }

    /// <summary>Adds one group reminder to what's in effect. The result is saved as custom reminders.</summary>
    public async Task<Result<bool>> AddRuleAsync(ulong guildId, ulong leadId, int? eventId, string rule)
    {
        var parsed = ReminderRules.Parse(rule, options.Value);
        if (!parsed.Ok || parsed.Value!.Count != 1) return Result<bool>.Fail(parsed.Error ?? "Add one reminder at a time.");
        var rules = (await RulesAsync(guildId, eventId)).Select(ReminderRules.Format).Append(ReminderRules.Format(parsed.Value[0]));
        return await SetAsync(guildId, leadId, eventId, ReminderPreset.Custom, string.Join("; ", rules));
    }

    /// <summary>Removes one group reminder from what's in effect. Removing the last one turns reminders off.</summary>
    public async Task<Result<bool>> RemoveRuleAsync(ulong guildId, ulong leadId, int? eventId, int index)
    {
        var rules = (await RulesAsync(guildId, eventId)).ToList();
        if (index < 0 || index >= rules.Count) return Result<bool>.Fail("That reminder is already gone.");
        rules.RemoveAt(index);
        return rules.Count == 0
            ? await SetAsync(guildId, leadId, eventId, ReminderPreset.None, null)
            : await SetAsync(guildId, leadId, eventId, ReminderPreset.Custom, string.Join("; ", rules.Select(ReminderRules.Format)));
    }

    /// <summary>Adds a reminder for one person. eventId = null means every event.</summary>
    public async Task<Result<PersonalReminder>> AddPersonalAsync(ulong guildId, ulong leadId, ulong userId, int? eventId, TimeSpan before, TimeSpan? every, bool dm, bool untilAnswered)
    {
        if (!await db.Members.AnyAsync(m => m.GuildId == guildId && m.DiscordUserId == userId && m.IsRegistered))
            return Result<PersonalReminder>.Fail($"<@{userId}> isn't registered, so there's nothing to remind them about.");
        if (eventId is { } id && !await db.Events.AnyAsync(e => e.GuildId == guildId && e.Id == id && e.Status != EventStatus.Cancelled))
            return Result<PersonalReminder>.Fail("Event not found.");
        if (!untilAnswered) every = null;
        if (every < TimeSpan.FromHours(options.Value.MinRepeatHours))
            return Result<PersonalReminder>.Fail($"Repeat at most every {options.Value.MinRepeatHours}h.");
        var theirs = await db.PersonalReminders.Where(r => r.GuildId == guildId && r.UserId == userId).ToListAsync();
        if (theirs.Count >= options.Value.MaxPersonal)
            return Result<PersonalReminder>.Fail($"<@{userId}> already has {options.Value.MaxPersonal} reminders. Remove one first.");

        var reminder = new PersonalReminder
        {
            GuildId = guildId, UserId = userId, EventId = eventId, BeforeMinutes = (int)before.TotalMinutes,
            EveryMinutes = every is { } e ? (int)e.TotalMinutes : null, Dm = dm, UntilAnswered = untilAnswered, CreatedByUserId = leadId
        };
        if (theirs.Any(r => r.EventId == reminder.EventId && r.BeforeMinutes == reminder.BeforeMinutes && r.EveryMinutes == reminder.EveryMinutes
                            && r.Dm == reminder.Dm && r.UntilAnswered == reminder.UntilAnswered))
            return Result<PersonalReminder>.Fail("They already have that reminder.");

        db.PersonalReminders.Add(reminder);
        await db.SaveChangesAsync();
        await audit.BasicAsync(guildId, leadId, "reminder-person", userId, eventId, Describe(reminder));
        return Result<PersonalReminder>.Success(reminder);
    }

    public async Task<Result<bool>> RemovePersonalAsync(ulong guildId, ulong leadId, int reminderId)
    {
        var reminder = await db.PersonalReminders.FirstOrDefaultAsync(r => r.GuildId == guildId && r.Id == reminderId);
        if (reminder is null) return Result<bool>.Fail("That reminder is already gone.");
        db.PersonalReminders.Remove(reminder);
        await db.SaveChangesAsync();
        await audit.BasicAsync(guildId, leadId, "reminder-person-removed", reminder.UserId, reminder.EventId, Describe(reminder));
        return Result<bool>.Success(true);
    }

    /// <summary>Reminders for single people: those for this event and those for every event. eventId = null lists only the every-event ones.</summary>
    public async Task<List<PersonalReminder>> PersonalAsync(ulong guildId, int? eventId) =>
        (await db.PersonalReminders.AsNoTracking()
            .Where(r => r.GuildId == guildId && (r.EventId == null || (eventId != null && r.EventId == eventId)))
            .ToListAsync())
            .OrderBy(r => r.EventId == null).ThenBy(r => r.UserId).ThenByDescending(r => r.BeforeMinutes)
            .ToList();

    /// <summary>A personal reminder in plain words, without who it's for.</summary>
    public static string Describe(PersonalReminder r) =>
        $"{ReminderRules.Time(TimeSpan.FromMinutes(r.BeforeMinutes))} before"
        + (r.EveryMinutes is { } every ? $", then every {ReminderRules.Time(TimeSpan.FromMinutes(every))} before that" : "")
        + (r.Dm ? " · DM" : " · channel")
        + (r.UntilAnswered ? " · until they answer" : " · once")
        + (r.EventId is null ? " · every event" : " · this event");

    private async Task<(ReminderPreset Preset, string? Custom)> InEffectAsync(ulong guildId, int? eventId)
    {
        var settings = await db.GuildSettings.AsNoTracking().FirstOrDefaultAsync(g => g.GuildId == guildId);
        var ev = eventId is { } id ? await db.Events.AsNoTracking().FirstOrDefaultAsync(e => e.GuildId == guildId && e.Id == id) : null;
        return InEffect(ev, settings);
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
