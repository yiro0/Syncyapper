using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Syncyapper.Data;

namespace Syncyapper.Services;

public sealed record ProfileInput(string? CharacterName, string? Class, int? CombatPower, int? GearScore);

public sealed class MemberService(
    BotDbContext db,
    AuditLog audit,
    IOptionsSnapshot<SanctuaryOptions> sanctuary,
    IOptionsSnapshot<ProfileOptions> profile)
{
    public Task<Member?> FindAsync(ulong guildId, ulong userId) =>
        db.Members.FirstOrDefaultAsync(m => m.GuildId == guildId && m.DiscordUserId == userId);

    public async Task<Result<Member>> RegisterAsync(ulong guildId, ulong userId, ProfileInput input)
    {
        var existing = await FindAsync(guildId, userId);
        if (existing is { IsRegistered: true })
            return Result<Member>.Fail("You're already registered. Use `/member update` to change your details.");

        var error = Validate(input, requireAll: true);
        if (error is not null) return Result<Member>.Fail(error);

        var now = DateTime.UtcNow;
        var member = existing ?? new Member { GuildId = guildId, DiscordUserId = userId };
        Apply(member, input);
        member.IsRegistered = true;
        member.RegisteredAtUtc = now;
        member.UpdatedAtUtc = now;
        if (existing is null) db.Members.Add(member);
        await db.SaveChangesAsync();

        await audit.BasicAsync(guildId, userId, existing is null ? "register" : "re-register", details: Describe(member));
        return Result<Member>.Success(member);
    }

    public async Task<Result<Member>> UpdateAsync(ulong guildId, ulong userId, ProfileInput input)
    {
        var member = await FindAsync(guildId, userId);
        if (member is not { IsRegistered: true })
            return Result<Member>.Fail("You're not registered yet. Use `/register` first.");

        if (input is { CharacterName: null, Class: null, CombatPower: null, GearScore: null })
            return Result<Member>.Fail("Nothing to update — fill in at least one field.");

        var error = Validate(input, requireAll: false);
        if (error is not null) return Result<Member>.Fail(error);

        var before = Describe(member);
        Apply(member, input);
        member.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync();

        await audit.VerboseAsync(guildId, userId, "profile-update", details: $"{before} → {Describe(member)}");
        return Result<Member>.Success(member);
    }

    /// <summary>Opt out: withdraws from all open events, no sign ups or pings until /register again.</summary>
    public async Task<Result<int>> UnregisterAsync(ulong guildId, ulong userId)
    {
        var member = await FindAsync(guildId, userId);
        if (member is not { IsRegistered: true })
            return Result<int>.Fail("You're not registered.");

        var openSignups = await db.Signups
            .Where(s => s.MemberId == member.Id && s.Event.Status == EventStatus.Open)
            .ToListAsync();
        db.Signups.RemoveRange(openSignups);

        member.IsRegistered = false;
        member.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync();

        await audit.BasicAsync(guildId, userId, "unregister", details: $"left {openSignups.Count} open event(s)");
        return Result<int>.Success(openSignups.Count);
    }

    /// <summary>Returns the configured class name with canonical casing, or null if unknown.</summary>
    public string? MatchClass(string input) =>
        sanctuary.Value.Classes.FirstOrDefault(c => string.Equals(c, input.Trim(), StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<string> Classes => sanctuary.Value.Classes;

    /// <summary>Parses "209.1k", "209,1", "209100"... into a whole number.</summary>
    public Result<int> ParseCombatPower(string input) =>
        CombatPower.TryParse(input, profile.Value.CombatPowerThousandsBelow, out var cp)
            ? Result<int>.Success(cp)
            : Result<int>.Fail($"Couldn't read combat power `{input}`. Examples: `209.1k`, `209,1`, `209100`.");

    private string? Validate(ProfileInput input, bool requireAll)
    {
        var p = profile.Value;

        if (requireAll && (string.IsNullOrWhiteSpace(input.CharacterName) || input.Class is null || input.CombatPower is null || input.GearScore is null))
            return "All fields are required.";

        if (input.CharacterName is { } name)
        {
            name = name.Trim();
            if (name.Length == 0 || name.Length > p.CharacterNameMaxLength)
                return $"Character name must be 1–{p.CharacterNameMaxLength} characters.";
        }

        if (input.Class is { } cls && MatchClass(cls) is null)
            return $"Unknown class `{cls}`. Pick one of: {string.Join(", ", Classes)}.";

        if (input.CombatPower is { } cp && (cp < p.CombatPowerMin || cp > p.CombatPowerMax))
            return $"Combat power must be between {p.CombatPowerMin} and {p.CombatPowerMax}.";

        if (input.GearScore is { } gs && (gs < p.GearScoreMin || gs > p.GearScoreMax))
            return $"Gear score must be between {p.GearScoreMin} and {p.GearScoreMax}.";

        return null;
    }

    private void Apply(Member m, ProfileInput input)
    {
        if (input.CharacterName is { } name) m.CharacterName = name.Trim();
        if (input.Class is { } cls) m.Class = MatchClass(cls)!;
        if (input.CombatPower is { } cp) m.CombatPower = cp;
        if (input.GearScore is { } gs) m.GearScore = gs;
    }

    private static string Describe(Member m) => $"{m.CharacterName} / {m.Class} / CP {CombatPower.Format(m.CombatPower)} / GS {m.GearScore}";
}
