using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Syncyapper.Data;

namespace Syncyapper.Services;

public sealed record SetupInput(
    ulong? AddLeadRole = null,
    ulong? AddMemberRole = null,
    ulong? RemoveRole = null,
    ulong? SignupChannel = null,
    ulong? LogChannel = null,
    LogLevelSetting? Logging = null,
    ulong? VoiceChannel = null,
    int? CloseMinutes = null,
    string? TimeZone = null);

/// <summary>Per-server settings: roles, channels and logging.</summary>
public sealed class GuildSettingsService(BotDbContext db, AuditLog audit, IOptionsSnapshot<AuditLogOptions> defaults, IOptionsSnapshot<EventOptions> events)
{
    public Task<GuildSettings?> GetAsync(ulong guildId) =>
        db.GuildSettings.Include(g => g.Roles).FirstOrDefaultAsync(g => g.GuildId == guildId);

    public int CloseMinutesBefore(GuildSettings? settings) => settings?.CloseMinutesBefore ?? events.Value.CloseMinutesBefore;

    public string TimeZone(GuildSettings? settings) => settings?.TimeZone ?? events.Value.TimeZone;

    /// <summary>True if any of the roles has the given access in this server. Leads also count as members.</summary>
    public async Task<bool> HasAccessAsync(ulong guildId, IEnumerable<ulong> roleIds, RoleKind kind)
    {
        var settings = await GetAsync(guildId);
        if (settings is null) return false;
        var ids = roleIds.ToHashSet();
        return settings.Roles.Any(r => ids.Contains(r.RoleId) && (r.Kind == kind || r.Kind == RoleKind.Lead));
    }

    public async Task<Result<GuildSettings>> UpdateAsync(ulong guildId, ulong actorId, SetupInput input)
    {
        if (input.AddLeadRole == guildId)
            return Result<GuildSettings>.Fail("@everyone can't be a Lead role.");

        if (input.CloseMinutes is { } minutes && (minutes < 0 || minutes > events.Value.CloseMinutesMax))
            return Result<GuildSettings>.Fail($"Closing time must be 0–{events.Value.CloseMinutesMax} minutes before the start.");

        if (input.TimeZone is { } zone && !TimeZoneInfo.TryFindSystemTimeZoneById(zone.Trim(), out _))
            return Result<GuildSettings>.Fail($"Unknown time zone `{zone}`. Pick one from the list or type one like `Europe/Warsaw`.");

        var settings = await GetAsync(guildId);
        if (input.RemoveRole is { } unknown && settings?.Roles.Any(r => r.RoleId == unknown) != true)
            return Result<GuildSettings>.Fail("That role isn't assigned to the bot.");

        if (settings is null)
        {
            settings = new GuildSettings { GuildId = guildId, Logging = LogLevelSettings.From(defaults.Value) };
            db.GuildSettings.Add(settings);
        }

        if (input.RemoveRole is { } removed) settings.Roles.RemoveAll(r => r.RoleId == removed);
        if (input.AddLeadRole is { } lead) AddRole(settings, lead, RoleKind.Lead);
        if (input.AddMemberRole is { } member) AddRole(settings, member, RoleKind.Member);
        if (input.SignupChannel is { } signup) settings.SignupChannelId = signup;
        if (input.VoiceChannel is { } voice) settings.VoiceChannelId = voice;
        if (input.LogChannel is { } log) settings.LogChannelId = log;
        if (input.CloseMinutes is { } close) settings.CloseMinutesBefore = close;
        if (input.TimeZone is { } time) settings.TimeZone = time.Trim();
        if (input.Logging is { } level) settings.Logging = level;
        await db.SaveChangesAsync();

        await audit.BasicAsync(guildId, actorId, "setup");
        return Result<GuildSettings>.Success(settings);
    }

    private static void AddRole(GuildSettings settings, ulong roleId, RoleKind kind)
    {
        if (!settings.Roles.Any(r => r.RoleId == roleId && r.Kind == kind))
            settings.Roles.Add(new GuildRole { GuildId = settings.GuildId, RoleId = roleId, Kind = kind });
    }
}
