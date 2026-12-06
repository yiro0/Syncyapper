using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Syncyapper.Data;

namespace Syncyapper.Services;

public sealed record ProfileInput(string? CharacterName, string? Class, int? CombatPower, int? GearScore, string? Server = null);

public sealed class MemberService(
    BotDbContext db,
    AuditLog audit,
    GameServers servers,
    IOptionsSnapshot<SanctuaryOptions> sanctuary,
    IOptionsSnapshot<ProfileOptions> profile)
{
    public Task<Member?> FindAsync(ulong guildId, ulong userId) =>
        db.Members.Include(m => m.Characters).FirstOrDefaultAsync(m => m.GuildId == guildId && m.DiscordUserId == userId);

    /// <summary>The user's characters, oldest first, without removed ones.</summary>
    public async Task<IReadOnlyList<Character>> CharactersAsync(ulong guildId, ulong userId) =>
        await FindAsync(guildId, userId) is { } member ? Active(member) : [];

    public static IReadOnlyList<Character> Active(Member member) =>
        member.Characters.Where(c => !c.IsRemoved).OrderBy(c => c.Id).ToList();

    /// <summary>Adds a character. The first one, or the one a user comes back with, becomes the default.</summary>
    public Task<Result<Character>> RegisterAsync(ulong guildId, ulong userId, ProfileInput input) =>
        RegisterAsync(guildId, userId, userId, input, evenIfUnregistered: true);

    /// <summary>A Lead registers a character for someone. They're asked for answers only once they use the bot themselves.</summary>
    public Task<Result<Character>> RegisterForAsync(ulong guildId, ulong leadId, ulong userId, ProfileInput input, bool evenIfUnregistered) =>
        RegisterAsync(guildId, leadId, userId, input, evenIfUnregistered);

    /// <summary>Everyone registered in a server, by the name of their default character.</summary>
    public async Task<IReadOnlyList<Member>> ListAsync(ulong guildId) =>
        (await db.Members.AsNoTracking().Include(m => m.Characters).Where(m => m.GuildId == guildId && m.IsRegistered).ToListAsync())
        .OrderBy(m => Active(m).FirstOrDefault(c => c.IsDefault)?.Name, StringComparer.OrdinalIgnoreCase).ToList();

    private async Task<Result<Character>> RegisterAsync(ulong guildId, ulong actorId, ulong userId, ProfileInput input, bool evenIfUnregistered)
    {
        var error = Validate(input, requireAll: true);
        if (error is not null) return Result<Character>.Fail(error);

        var existing = await FindAsync(guildId, userId);
        var member = existing ?? new Member { GuildId = guildId, DiscordUserId = userId };
        var joining = existing is not { IsRegistered: true };
        var self = actorId == userId;
        if (existing is { IsRegistered: false } && !evenIfUnregistered)
            return Result<Character>.Fail("⚠️ They're unregistered (`/unregister` or `/lead unregister`), so they aren't signed up or pinged. "
                + "If they should come back, use `even_if_unregistered: True`.");
        var tag = servers.Find(input.Server)?.Tag;

        var known = member.Characters
            .Where(c => SameName(c.Name, input.CharacterName!) && (c.ServerTag == tag || c.ServerTag is null))
            .OrderBy(c => c.IsRemoved).ThenBy(c => c.ServerTag is null)
            .FirstOrDefault();
        if (!joining && known is { IsRemoved: false } && known.ServerTag == tag)
            return Result<Character>.Fail($"**{known.FullName}** is already registered. Use `/member update` to change it.");

        var max = profile.Value.MaxCharacters;
        if (known is not { IsRemoved: false } && Active(member).Count >= max)
            return Result<Character>.Fail(joining
                ? $"You already have {max} characters saved. Come back with one of them: {string.Join(", ", Active(member).Select(c => c.FullName))}."
                : $"You can have at most {max} characters. Use `/member remove` first.");

        var now = DateTime.UtcNow;
        var character = known ?? new Character();
        if (known is null) member.Characters.Add(character);
        Apply(character, input);
        character.IsRemoved = false;
        character.UpdatedAtUtc = now;
        if (joining) MakeDefault(member, character);

        if (joining)
        {
            member.IsRegistered = true;
            member.RegisteredAtUtc = now;
        }
        if (self) member.RegisteredByUserId = null;
        else if (joining) member.RegisteredByUserId = actorId;
        member.UpdatedAtUtc = now;
        if (existing is null) db.Members.Add(member);
        await db.SaveChangesAsync();

        var action = existing is null ? "register" : joining ? "re-register" : "character-add";
        await audit.BasicAsync(guildId, actorId, action, self ? null : userId, details: Describe(character));
        return Result<Character>.Success(character);
    }

    /// <summary>Changes one of the user's characters (the default one if none is picked).</summary>
    public async Task<Result<Character>> UpdateAsync(ulong guildId, ulong userId, ProfileInput input, int? characterId = null)
    {
        var picked = await PickAsync(guildId, userId, characterId);
        if (!picked.Ok) return picked;
        var character = picked.Value!;

        if (input is { CharacterName: null, Class: null, CombatPower: null, GearScore: null, Server: null })
            return Result<Character>.Fail("Nothing to update — fill in at least one field.");

        var error = Validate(input, requireAll: false);
        if (error is not null) return Result<Character>.Fail(error);

        var name = input.CharacterName ?? character.Name;
        var tag = input.Server is null ? character.ServerTag : servers.Find(input.Server)?.Tag;
        if (Active(character.Member).Any(c => c != character && SameName(c.Name, name) && c.ServerTag == tag))
            return Result<Character>.Fail("You already have a character with that name on that game server.");

        var before = Describe(character);
        Apply(character, input);
        character.Member.RegisteredByUserId = null;
        character.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync();

        await audit.VerboseAsync(guildId, userId, "profile-update", details: $"{before} → {Describe(character)}");
        return Result<Character>.Success(character);
    }

    /// <summary>Makes this the character used when signing up.</summary>
    public async Task<Result<Character>> SetDefaultAsync(ulong guildId, ulong userId, int? characterId)
    {
        var picked = await PickAsync(guildId, userId, characterId);
        if (!picked.Ok) return picked;

        MakeDefault(picked.Value!.Member, picked.Value);
        await db.SaveChangesAsync();
        await audit.VerboseAsync(guildId, userId, "character-default", details: picked.Value.FullName);
        return picked;
    }

    /// <summary>Forgets a character's CP and GS. Their old values aren't written to the log.</summary>
    public async Task<Result<Character>> HideStatsAsync(ulong guildId, ulong userId, int? characterId)
    {
        var picked = await PickAsync(guildId, userId, characterId);
        if (!picked.Ok) return picked;

        picked.Value!.CombatPower = null;
        picked.Value.GearScore = null;
        picked.Value.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync();
        await audit.VerboseAsync(guildId, userId, "stats-hidden", details: picked.Value.FullName);
        return picked;
    }

    public async Task<Result<Character>> RemoveCharacterAsync(ulong guildId, ulong userId, int characterId)
    {
        var picked = await PickAsync(guildId, userId, characterId);
        if (!picked.Ok) return picked;
        var character = picked.Value!;

        var others = Active(character.Member).Where(c => c != character).ToList();
        if (others.Count == 0)
            return Result<Character>.Fail("That's your only character. Use `/member update` to change it or `/unregister` to leave.");

        var signedUp = await db.Signups.AnyAsync(s =>
            s.CharacterId == character.Id && s.Status != SignupStatus.Declined && s.Event.Status == EventStatus.Open);
        if (signedUp)
            return Result<Character>.Fail($"**{character.FullName}** is signed up for an open event. Switch the character there or answer No first.");

        if (character.IsDefault) MakeDefault(character.Member, others[0]);
        character.IsRemoved = true;
        await db.SaveChangesAsync();

        await audit.BasicAsync(guildId, userId, "character-remove", details: character.FullName);
        return Result<Character>.Success(character);
    }

    private async Task<Result<Character>> PickAsync(ulong guildId, ulong userId, int? characterId)
    {
        var member = await FindAsync(guildId, userId);
        if (member is not { IsRegistered: true })
            return Result<Character>.Fail("You're not registered yet. Use `/register` first.");

        var character = Active(member).FirstOrDefault(c => characterId is { } id ? c.Id == id : c.IsDefault);
        return character is null
            ? Result<Character>.Fail("That isn't one of your characters. Pick one from the list.")
            : Result<Character>.Success(character);
    }

    private static void MakeDefault(Member member, Character character)
    {
        foreach (var c in member.Characters) c.IsDefault = c == character;
    }

    private static bool SameName(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Opt out: withdraws from all open events, no sign ups or pings until /register again. Returns the events they left.</summary>
    public Task<Result<IReadOnlyList<int>>> UnregisterAsync(ulong guildId, ulong userId) => UnregisterAsync(guildId, userId, userId);

    /// <summary>The same as /unregister, done by a Lead for someone else.</summary>
    public Task<Result<IReadOnlyList<int>>> UnregisterForAsync(ulong guildId, ulong leadId, ulong userId) => UnregisterAsync(guildId, leadId, userId);

    private async Task<Result<IReadOnlyList<int>>> UnregisterAsync(ulong guildId, ulong actorId, ulong userId)
    {
        var self = actorId == userId;
        var member = await FindAsync(guildId, userId);
        if (member is not { IsRegistered: true })
            return Result<IReadOnlyList<int>>.Fail(self ? "You're not registered." : "They're not registered.");

        var openSignups = await db.Signups
            .Where(s => s.MemberId == member.Id && s.Event.Status == EventStatus.Open)
            .ToListAsync();
        db.Signups.RemoveRange(openSignups);

        member.IsRegistered = false;
        member.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync();

        await audit.BasicAsync(guildId, actorId, "unregister", self ? null : userId, details: $"left {openSignups.Count} open event(s)");
        return Result<IReadOnlyList<int>>.Success(openSignups.Select(s => s.EventId).Distinct().ToList());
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

    public int MaxCharacters => profile.Value.MaxCharacters;

    /// <summary>What's wrong with the filled in fields, or null.</summary>
    public string? Check(ProfileInput input) => Validate(input, requireAll: false);

    private string? Validate(ProfileInput input, bool requireAll)
    {
        var p = profile.Value;

        if (requireAll && (string.IsNullOrWhiteSpace(input.CharacterName) || input.Class is null))
            return "Character name and class are required.";

        if (requireAll && servers.All.Count > 0 && string.IsNullOrWhiteSpace(input.Server))
            return "Pick your game server.";

        if (input.Server is { } server && servers.All.Count > 0 && servers.Find(server) is null)
            return $"Unknown game server `{server}`. Pick one from the list, or type its full name or 3-letter tag.";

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

    private void Apply(Character c, ProfileInput input)
    {
        if (input.CharacterName is { } name) c.Name = name.Trim();
        if (input.Server is { } server) c.ServerTag = servers.Find(server)?.Tag;
        if (input.Class is { } cls) c.Class = MatchClass(cls)!;
        if (input.CombatPower is { } cp) c.CombatPower = cp;
        if (input.GearScore is { } gs) c.GearScore = gs;
    }

    private static string Describe(Character c) => $"{c.FullName} / {c.Class}"
        + (c.CombatPower is { } cp ? $" / CP {CombatPower.Format(cp)}" : "")
        + (c.GearScore is { } gs ? $" / GS {gs}" : "");
}
