namespace Syncyapper;

public sealed class BotOptions
{
    public string Token { get; set; } = "";
    /// <summary>Only used to move data from the single-server version. New servers use /setup.</summary>
    public ulong GuildId { get; set; }
    public ulong LeadRoleId { get; set; }
    public ulong MemberRoleId { get; set; }
}

public sealed class SanctuaryOptions
{
    public List<string> Classes { get; set; } = [];
    public List<PartyTemplate> Parties { get; set; } = [];

    /// <summary>Slot name → classes that fit it. Used for the waitlist and pings, a Lead can place anyone anywhere.</summary>
    public Dictionary<string, List<string>> SlotClasses { get; set; } = [];

    /// <summary>Class name → icon file in ClassIconFolder.</summary>
    public Dictionary<string, string> ClassIcons { get; set; } = [];

    /// <summary>Folder with the icon files, relative to where the bot runs.</summary>
    public string ClassIconFolder { get; set; } = "class-icons";
}

public sealed class EventOptions
{
    /// <summary>IANA or Windows time zone id that Leads type event times in, unless the server sets its own.</summary>
    public string TimeZone { get; set; } = "UTC";

    /// <summary>Time zones suggested in /setup. Any other valid one can be typed.</summary>
    public List<string> TimeZones { get; set; } = [];

    /// <summary>Format Leads type event times in.</summary>
    public string DateTimeFormat { get; set; } = "yyyy-MM-dd HH:mm";

    /// <summary>Known sanctuary names for autocomplete. Empty = any name allowed.</summary>
    public List<string> Sanctuaries { get; set; } = [];

    /// <summary>If true, only names from Sanctuaries are accepted.</summary>
    public bool RestrictToKnownSanctuaries { get; set; }

    /// <summary>How many minutes before the start members' sign-ups close, unless the server sets its own. 0 = at start.</summary>
    public int CloseMinutesBefore { get; set; } = 30;
    public int CloseMinutesMax { get; set; } = 10080;

    /// <summary>How long after the start Leads are still offered an event in command suggestions.</summary>
    public int ManageDaysAfterStart { get; set; } = 7;

    public int NoteMaxLength { get; set; } = 500;
}

public sealed class PostOptions
{
    /// <summary>How event posts are built. Existing posts are switched over after a restart.</summary>
    public Data.PostStyle Style { get; set; } = Data.PostStyle.V2;

    /// <summary>Folder for the text copies of events, inside the storage folder. Empty = none.</summary>
    public string BackupFolder { get; set; } = "";

    /// <summary>Copies that haven't changed for this long are deleted.</summary>
    public int BackupDays { get; set; } = 60;
    public int RestoreMaxSignups { get; set; } = 300;
    public int RestoreMaxBytes { get; set; } = 500_000;
}

public sealed class ProfileOptions
{
    /// <summary>How many characters one user can have in a server.</summary>
    public int MaxCharacters { get; set; } = 6;

    /// <summary>Characters on one page of /members view.</summary>
    public int MembersPageSize { get; set; } = 20;

    public int CharacterNameMaxLength { get; set; } = 32;
    public int CombatPowerMin { get; set; } = 0;
    public int CombatPowerMax { get; set; } = 10_000_000;

    /// <summary>Combat power typed without k/m and below this number is read as thousands (209.1 → 209 100).</summary>
    public int CombatPowerThousandsBelow { get; set; } = 10_000;
    public int GearScoreMin { get; set; } = 0;
    public int GearScoreMax { get; set; } = 100_000;
}

public sealed class ReminderOptions
{
    /// <summary>Reminders used by the Default preset.</summary>
    public string Default { get; set; } = "yes 3d channel; yes 1d channel; noreaction 1d every 2d channel; going 10m dm unless-voice";

    public int CheckSeconds { get; set; } = 30;

    /// <summary>A reminder later than this (bot was off) is skipped.</summary>
    public int GraceMinutes { get; set; } = 15;

    /// <summary>Channel reminders are skipped while an event is newer than this.</summary>
    public int MinEventAgeMinutes { get; set; } = 60;

    public int MaxRules { get; set; } = 10;
    public int MinRepeatHours { get; set; } = 12;

    /// <summary>After settling, how long parties must stay unchanged before people are told about moves.</summary>
    public int PartyQuietMinutes { get; set; } = 2;

    /// <summary>How long after a Yes the Lead is asked to place people.</summary>
    public int LeadPingAfterMinutes { get; set; } = 60;
    public int LeadPingRepeatMinutes { get; set; } = 1440;

    /// <summary>Used instead of LeadPingRepeatMinutes during the last day.</summary>
    public int LeadPingRepeatLastDayMinutes { get; set; } = 180;

    /// <summary>How many times the event's Lead is asked to place people.</summary>
    public int EventLeadPings { get; set; } = 2;

    /// <summary>How many times everyone with a Lead role is pinged after that. 0 = only the event's Lead is ever pinged.</summary>
    public int LeadRolePings { get; set; }

    /// <summary>How long before the start the Lead is told once which places nobody fits. 0 = never.</summary>
    public int MissingSlotsHours { get; set; } = 24;

    /// <summary>Times offered in the /reminders menus.</summary>
    public List<string> MenuTimes { get; set; } = [];

    /// <summary>How often a reminder can repeat, offered in the /reminders menus.</summary>
    public List<string> MenuRepeats { get; set; } = [];

    /// <summary>Most reminders one person can have.</summary>
    public int MaxPersonal { get; set; } = 10;

    /// <summary>Leads can ping any time, but the same group of an event only once in this many seconds.</summary>
    public int ManualPingRepeatSeconds { get; set; } = 30;

    /// <summary>How long people picked in the /reminders menu are remembered for the next steps.</summary>
    public int PickedPeopleMinutes { get; set; } = 60;
    public int ManualPingMaxLength { get; set; } = 300;
}

public sealed class PartyTemplate
{
    public string Name { get; set; } = "";
    public List<string> Slots { get; set; } = [];
}

public sealed class AuditLogOptions
{
    /// <summary>Whether a new server starts with the basic log (registrations, sign ups) on.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Whether a new server starts with the verbose log (profile edits, party moves) on.</summary>
    public bool Verbose { get; set; }

    /// <summary>Only used to move data from the single-server version. Servers set theirs with /setup.</summary>
    public ulong ChannelId { get; set; }
}

public enum HelpFor
{
    Everyone,
    Lead,
    Admin
}

public sealed class HelpLine
{
    public string Command { get; set; } = "";
    public HelpFor For { get; set; }
    public string Pl { get; set; } = "";
    public string En { get; set; } = "";
}

public sealed class GameServer
{
    public string Name { get; set; } = "";
    public string Tag { get; set; } = "";
    public string Faction { get; set; } = "";
    public string Region { get; set; } = "";
    public string Group { get; set; } = "";
}
