namespace Syncyapper.Data;

public sealed class Member
{
    public int Id { get; set; }
    public ulong GuildId { get; set; }
    public ulong DiscordUserId { get; set; }
    /// <summary>False after /unregister: can't sign up and won't be pinged.</summary>
    public bool IsRegistered { get; set; } = true;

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

public sealed class SanctuaryEvent
{
    public int Id { get; set; }
    public ulong GuildId { get; set; }
    public string Sanctuary { get; set; } = "";
    public DateTime StartsAtUtc { get; set; }
    public string? Note { get; set; }
    public EventStatus Status { get; set; } = EventStatus.Open;

    public ulong ChannelId { get; set; }
    public ulong MessageId { get; set; }

    /// <summary>Voice channel people meet in. Null = not shown.</summary>
    public ulong? VoiceChannelId { get; set; }
    public ulong CreatedByUserId { get; set; }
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
