namespace Syncyapper.Data;

public sealed class Member
{
    public int Id { get; set; }
    public ulong GuildId { get; set; }
    public ulong DiscordUserId { get; set; }
    /// <summary>False after /unregister: can't sign up and won't be pinged.</summary>
    public bool IsRegistered { get; set; } = true;

    /// <summary>The Lead who registered them, until they use the bot themselves. They aren't asked for answers until then.</summary>
    public ulong? RegisteredByUserId { get; set; }

    public DateTime RegisteredAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    public List<Character> Characters { get; set; } = [];
    public List<Signup> Signups { get; set; } = [];
}

/// <summary>One of a member's characters. Exactly one that isn't removed is the default.</summary>
public sealed class Character
{
    public int Id { get; set; }

    public int MemberId { get; set; }
    public Member Member { get; set; } = null!;

    public string Name { get; set; } = "";

    /// <summary>Tag from GameServers config. Null = registered before game servers existed.</summary>
    public string? ServerTag { get; set; }

    public string Class { get; set; } = "";

    /// <summary>Optional, null = the user keeps it private.</summary>
    public int? CombatPower { get; set; }

    /// <summary>Optional, null = the user keeps it private.</summary>
    public int? GearScore { get; set; }

    public bool IsDefault { get; set; }

    /// <summary>Removed characters stay in the database so old events still show them.</summary>
    public bool IsRemoved { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    public string FullName => ServerTag is null ? Name : $"{Name} [{ServerTag}]";
}

public enum EventStatus
{
    Open,
    Closed,
    Cancelled
}

/// <summary>V1 = embed, V2 = components. A V2 message can't become V1 again, it has to be sent anew.</summary>
public enum PostStyle
{
    V1,
    V2
}

public sealed class SanctuaryEvent
{
    public int Id { get; set; }
    public ulong GuildId { get; set; }
    public string Sanctuary { get; set; } = "";
    public DateTime StartsAtUtc { get; set; }
    public string? Note { get; set; }
    public EventStatus Status { get; set; } = EventStatus.Open;

    /// <summary>Closed by the bot at the closing time, not by a Lead.</summary>
    public bool ClosedAutomatically { get; set; }

    /// <summary>Last time a Lead reopened sign-ups.</summary>
    public DateTime? ReopenedAtUtc { get; set; }

    public ulong ChannelId { get; set; }
    public ulong MessageId { get; set; }
    public PostStyle PostStyle { get; set; }

    /// <summary>Voice channel people meet in. Null = not shown.</summary>
    public ulong? VoiceChannelId { get; set; }
    public ulong CreatedByUserId { get; set; }

    /// <summary>The Lead who took the event over, if anyone did.</summary>
    public ulong? TakenOverByUserId { get; set; }

    public ulong LeadUserId => TakenOverByUserId ?? CreatedByUserId;

    /// <summary>When a Lead marked the parties as final. Null = still being arranged.</summary>
    public DateTime? SettledAtUtc { get; set; }

    /// <summary>Last party change that people haven't been told about by settling.</summary>
    public DateTime? PartiesChangedAtUtc { get; set; }

    /// <summary>How many times in a row Leads were asked to place people.</summary>
    public int LeadPings { get; set; }
    public DateTime? LeadPingedAtUtc { get; set; }
    public DateTime? ManualPingAtUtc { get; set; }

    /// <summary>Which group the last manual ping went to, so the same one isn't pinged twice by a double click.</summary>
    public string? ManualPingGroup { get; set; }

    /// <summary>Null = the server's setting.</summary>
    public ReminderPreset? Reminders { get; set; }
    public string? CustomReminders { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public List<Signup> Signups { get; set; } = [];
}

public enum SignupStatus
{
    SignedUp,
    Declined
}

public sealed class Signup
{
    public int Id { get; set; }

    public int EventId { get; set; }
    public SanctuaryEvent Event { get; set; } = null!;

    public int MemberId { get; set; }
    public Member Member { get; set; } = null!;

    public int CharacterId { get; set; }
    public Character Character { get; set; } = null!;

    public SignupStatus Status { get; set; }
    public DateTime SignedAtUtc { get; set; }

    /// <summary>Index into SanctuaryOptions.Parties, null = not assigned yet.</summary>
    public int? PartyIndex { get; set; }

    /// <summary>Index into that party's Slots.</summary>
    public int? SlotIndex { get; set; }

    /// <summary>The position the user was last told about.</summary>
    public int? ToldPartyIndex { get; set; }
    public int? ToldSlotIndex { get; set; }
}

public enum ReminderPreset
{
    Default,
    None,
    Custom
}

/// <summary>A reminder for one person, set up by a Lead. It comes on top of the server's reminders.</summary>
public sealed class PersonalReminder
{
    public int Id { get; set; }
    public ulong GuildId { get; set; }
    public ulong UserId { get; set; }

    /// <summary>Null = every event.</summary>
    public int? EventId { get; set; }

    public int BeforeMinutes { get; set; }

    /// <summary>Repeats this often before that, only for reminders that wait for an answer.</summary>
    public int? EveryMinutes { get; set; }

    public bool Dm { get; set; }

    /// <summary>True = only while they haven't answered. False = once, unless they said No.</summary>
    public bool UntilAnswered { get; set; }

    public ulong CreatedByUserId { get; set; }
}

/// <summary>A reminder that was already sent (or tried), so it's never sent twice.</summary>
public sealed class SentReminder
{
    public int EventId { get; set; }
    public string Rule { get; set; } = "";
    public DateTime DueAtUtc { get; set; }
}

/// <summary>A ping the bot posted, deleted when a newer one of the same kind replaces it.</summary>
public sealed class PingMessage
{
    public int Id { get; set; }
    public int EventId { get; set; }
    public string Kind { get; set; } = "";
    public ulong ChannelId { get; set; }
    public ulong MessageId { get; set; }
}

public sealed class AuditEntry
{
    public int Id { get; set; }
    public ulong GuildId { get; set; }
    public DateTime AtUtc { get; set; }
    public ulong ActorUserId { get; set; }
    public ulong? TargetUserId { get; set; }
    public int? EventId { get; set; }
    public string Action { get; set; } = "";
    public string? Details { get; set; }
}
