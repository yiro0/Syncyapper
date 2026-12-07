using Discord;
using Discord.Interactions;
using Syncyapper.Data;
using Syncyapper.Preconditions;
using Syncyapper.Services;

namespace Syncyapper.Modules;

[RequireContext(ContextType.Guild)]
[RequireMember]
public sealed class RegistrationModule(MemberService members, ClassIcons icons, EventPosts posts) : BotModule
{
    [SlashCommand("register", "Register a character with the bot (use again to add another one)")]
    public async Task Register(
        [Summary("character", "Character name")] string character,
        [Summary("server", "Game server: pick from the list or type its name or tag"), Autocomplete(typeof(GameServerAutocomplete))] string server,
        [Summary("class", "Your class")] CharacterClass @class,
        [Summary("cp", CpHelp.Text)] string? combatPower = null,
        [Summary("gs", "Optional. Gear score, whole number e.g. 300")] int? gearScore = null)
    {
        int? cpValue = null;
        if (combatPower is not null)
        {
            var cp = members.ParseCombatPower(combatPower);
            if (!cp.Ok)
            {
                await FollowupAsync(cp.Error, ephemeral: true);
                return;
            }
            cpValue = cp.Value;
        }
        var result = await members.RegisterAsync(GuildId, Context.User.Id, new ProfileInput(character, @class.Name, cpValue, gearScore, server));
        if (!result.Ok)
        {
            await FollowupAsync(result.Error, ephemeral: true);
            return;
        }
        await posts.RefreshCharacterAsync(result.Value!.Id);
        await FollowupAsync($"**{result.Value.FullName}** is registered!", embed: MemberEmbeds.Profile(result.Value.Member, Context.User, icons), ephemeral: true);
    }

    [SlashCommand("unregister", "Stop using the bot: leaves open events, no more sign ups or pings")]
    public async Task Unregister()
    {
        var result = await members.UnregisterAsync(GuildId, Context.User.Id);
        if (result.Ok) await posts.RefreshAllAsync(result.Value!);
        await FollowupAsync(result.Ok
                ? $"You're unregistered and were removed from {result.Value!.Count} open event(s). Use `/register` to come back."
                : result.Error,
            ephemeral: true);
    }
}

[RequireContext(ContextType.Guild)]
[RequireMember]
[Group("member", "Your character profile")]
public sealed class MemberModule(MemberService members, ClassIcons icons, EventPosts posts, IServiceProvider services) : BotModule
{
    [SlashCommand("update", "Update a character (only fill what changed)")]
    public async Task Update(
        [Summary("character", "Which character (default: your default one)"), Autocomplete(typeof(OwnCharacterAutocomplete))] int? characterId = null,
        [Summary("name", "New character name")] string? name = null,
        [Summary("server", "Game server: pick from the list or type its name or tag"), Autocomplete(typeof(GameServerAutocomplete))] string? server = null,
        [Summary("class", "Your class")] CharacterClass? @class = null,
        [Summary("cp", CpHelp.Text)] string? combatPower = null,
        [Summary("gs", "Gear score, whole number e.g. 300")] int? gearScore = null,
        [Summary("make_default", "Use this character when you sign up")] bool makeDefault = false,
        [Summary("hide_stats", "Remove this character's CP and GS")] bool hideStats = false)
    {
        int? cpValue = null;
        if (combatPower is not null)
        {
            var cp = members.ParseCombatPower(combatPower);
            if (!cp.Ok)
            {
                await FollowupAsync(cp.Error, ephemeral: true);
                return;
            }
            cpValue = cp.Value;
        }
        var input = new ProfileInput(name, @class?.Name, cpValue, gearScore, server);
        if (hideStats && (cpValue is not null || gearScore is not null))
        {
            await FollowupAsync("Either fill in CP and GS or hide them, not both.", ephemeral: true);
            return;
        }

        var onlySwitches = (makeDefault || hideStats) && input == new ProfileInput(null, null, null, null);
        var result = onlySwitches ? null : await members.UpdateAsync(GuildId, Context.User.Id, input, characterId);
        if (hideStats && result is null or { Ok: true })
            result = await members.HideStatsAsync(GuildId, Context.User.Id, characterId);
        if (makeDefault && result is null or { Ok: true })
            result = await members.SetDefaultAsync(GuildId, Context.User.Id, characterId);
        if (!result!.Ok)
        {
            await FollowupAsync(result.Error, ephemeral: true);
            return;
        }
        if (!onlySwitches || hideStats) await posts.RefreshCharacterAsync(result.Value!.Id);
        await FollowupAsync("Profile updated.", embed: MemberEmbeds.Profile(result.Value!.Member, Context.User, icons), ephemeral: true);
    }

    [SlashCommand("remove", "Remove one of your characters")]
    public async Task Remove([Summary("character", "Which character"), Autocomplete(typeof(OwnCharacterAutocomplete))] int characterId)
    {
        var result = await members.RemoveCharacterAsync(GuildId, Context.User.Id, characterId);
        await FollowupAsync(result.Ok ? $"**{result.Value!.FullName}** was removed." : result.Error, ephemeral: true);
    }

    [SlashCommand("view", "Show a profile (yours by default; Leads can view anyone)")]
    public async Task View([Summary("user", "Whose profile")] IUser? user = null)
    {
        user ??= Context.User;
        if (user.Id != Context.User.Id && !await Access.HasAsync(Context, services, RoleKind.Lead))
        {
            await FollowupAsync("Only Leads can view other members' profiles.", ephemeral: true);
            return;
        }

        var member = await members.FindAsync(GuildId, user.Id);
        if (member is null)
        {
            await FollowupAsync(user.Id == Context.User.Id ? "You're not registered yet. Use `/register`." : $"{user.Mention} isn't registered.",
                ephemeral: true, allowedMentions: AllowedMentions.None);
            return;
        }
        await FollowupAsync(embed: MemberEmbeds.Profile(member, user, icons), ephemeral: true);
    }
}

internal static class CpHelp
{
    public const string Text = "Optional. Combat power: 209.1k, 209,1 or 209100 (small numbers = thousands)";
}

internal static class MemberEmbeds
{
    public static Embed Profile(Member m, IUser user, ClassIcons icons)
    {
        var embed = new EmbedBuilder()
            .WithAuthor(user)
            .WithTitle(m.IsRegistered ? "Characters" : "Characters (unregistered)");
        foreach (var c in MemberService.Active(m))
        {
            var updated = new DateTimeOffset(DateTime.SpecifyKind(c.UpdatedAtUtc, DateTimeKind.Utc)).ToUnixTimeSeconds();
            embed.AddField((c.IsDefault ? "⭐ " : "") + c.FullName,
                $"{icons.Label(c.Class)}{CombatPower.Suffix(c.CombatPower)}{(c.GearScore is { } gs ? $" · GS {gs:N0}" : "")} · updated <t:{updated}:R>");
        }
        return embed.Build();
    }
}
