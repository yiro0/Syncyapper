namespace Syncyapper;

public sealed class BotOptions
{
    public string Token { get; set; } = "";
    public ulong GuildId { get; set; }
    public ulong LeadRoleId { get; set; }
    public ulong MemberRoleId { get; set; }
}

public sealed class SanctuaryOptions
{
    public List<string> Classes { get; set; } = [];
    public List<PartyTemplate> Parties { get; set; } = [];
}

public sealed class ProfileOptions
{
    public int CharacterNameMaxLength { get; set; } = 32;
    public int CombatPowerMin { get; set; } = 0;
    public int CombatPowerMax { get; set; } = 10_000_000;
    public int GearScoreMin { get; set; } = 0;
    public int GearScoreMax { get; set; } = 100_000;
}

public sealed class PartyTemplate
{
    public string Name { get; set; } = "";
    public List<string> Slots { get; set; } = [];
}

public sealed class AuditLogOptions
{
    /// <summary>Basic audit log: sign ups, withdrawals, registrations.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Broader log: every command, party moves, notifications, profile edits.</summary>
    public bool Verbose { get; set; }

    /// <summary>Optional Discord channel to mirror audit entries into. 0 = off.</summary>
    public ulong ChannelId { get; set; }
}
