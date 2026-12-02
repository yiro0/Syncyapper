namespace Syncyapper.Data;

public enum RoleKind
{
    Lead,
    Member
}

public enum LogLevelSetting
{
    Off,
    Basic,
    Verbose
}

public static class LogLevelSettings
{
    public static LogLevelSetting From(AuditLogOptions o) =>
        !o.Enabled ? LogLevelSetting.Off : o.Verbose ? LogLevelSetting.Verbose : LogLevelSetting.Basic;
}

/// <summary>Settings of one Discord server, managed with /setup.</summary>
public sealed class GuildSettings
{
    public ulong GuildId { get; set; }

    /// <summary>Where event posts go when no channel is given. Null = the channel the command is used in.</summary>
    public ulong? SignupChannelId { get; set; }

    /// <summary>Voice channel people meet in, used for new events. Null = not shown.</summary>
    public ulong? VoiceChannelId { get; set; }

    /// <summary>Where audit entries are mirrored. Null = not mirrored.</summary>
    public ulong? LogChannelId { get; set; }

    public LogLevelSetting Logging { get; set; }

    /// <summary>How many minutes before the start members' sign-ups close. Null = Events:CloseMinutesBefore.</summary>
    public int? CloseMinutesBefore { get; set; }

    /// <summary>Time zone Leads type event times in. Null = Events:TimeZone.</summary>
    public string? TimeZone { get; set; }

    public ReminderPreset Reminders { get; set; }
    public string? CustomReminders { get; set; }

    public List<GuildRole> Roles { get; set; } = [];
}

public sealed class GuildRole
{
    public ulong GuildId { get; set; }
    public ulong RoleId { get; set; }
    public RoleKind Kind { get; set; }
}
