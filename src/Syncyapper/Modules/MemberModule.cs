using Discord;
using Discord.Interactions;
using Microsoft.Extensions.Options;
using Syncyapper.Data;
using Syncyapper.Preconditions;
using Syncyapper.Services;

namespace Syncyapper.Modules;

[RequireContext(ContextType.Guild)]
[RequireMember]
public sealed class RegistrationModule(MemberService members) : InteractionModuleBase<SocketInteractionContext>
{
    [SlashCommand("register", "Register your character with the bot")]
    public async Task Register(
        [Summary("character", "Character name")] string character,
        [Summary("class", "Your class"), Autocomplete(typeof(ClassAutocomplete))] string @class,
        [Summary("cp", "Combat power")] int combatPower,
        [Summary("gs", "Gear score")] int gearScore)
    {
        var result = await members.RegisterAsync(Context.User.Id, new ProfileInput(character, @class, combatPower, gearScore));
        if (!result.Ok)
        {
            await RespondAsync(result.Error, ephemeral: true);
            return;
        }
        await RespondAsync("You're registered!", embed: MemberEmbeds.Profile(result.Value!, Context.User), ephemeral: true);
    }

    [SlashCommand("unregister", "Stop using the bot: leaves open events, no more sign ups or pings")]
    public async Task Unregister()
    {
        var result = await members.UnregisterAsync(Context.User.Id);
        await RespondAsync(result.Ok
                ? $"You're unregistered and were removed from {result.Value} open event(s). Use `/register` to come back."
                : result.Error,
            ephemeral: true);
    }
}

[RequireContext(ContextType.Guild)]
[RequireMember]
[Group("member", "Your character profile")]
public sealed class MemberModule(MemberService members, IOptions<BotOptions> bot) : InteractionModuleBase<SocketInteractionContext>
{
    [SlashCommand("update", "Update your character details (only fill what changed)")]
    public async Task Update(
        [Summary("character", "Character name")] string? character = null,
        [Summary("class", "Your class"), Autocomplete(typeof(ClassAutocomplete))] string? @class = null,
        [Summary("cp", "Combat power")] int? combatPower = null,
        [Summary("gs", "Gear score")] int? gearScore = null)
    {
        var result = await members.UpdateAsync(Context.User.Id, new ProfileInput(character, @class, combatPower, gearScore));
        if (!result.Ok)
        {
            await RespondAsync(result.Error, ephemeral: true);
            return;
        }
        await RespondAsync("Profile updated.", embed: MemberEmbeds.Profile(result.Value!, Context.User), ephemeral: true);
    }

    [SlashCommand("view", "Show a profile (yours by default; Leads can view anyone)")]
    public async Task View([Summary("user", "Whose profile")] IUser? user = null)
    {
        user ??= Context.User;
        if (user.Id != Context.User.Id && !RequireLeadAttribute.HasRole(Context, bot.Value.LeadRoleId))
        {
            await RespondAsync("Only Leads can view other members' profiles.", ephemeral: true);
            return;
        }

        var member = await members.FindAsync(user.Id);
        if (member is null)
        {
            await RespondAsync(user.Id == Context.User.Id ? "You're not registered yet. Use `/register`." : $"{user.Mention} isn't registered.",
                ephemeral: true, allowedMentions: AllowedMentions.None);
            return;
        }
        await RespondAsync(embed: MemberEmbeds.Profile(member, user), ephemeral: true);
    }
}

internal static class MemberEmbeds
{
    public static Embed Profile(Member m, IUser user) => new EmbedBuilder()
        .WithAuthor(user)
        .WithTitle(m.CharacterName)
        .AddField("Class", m.Class, inline: true)
        .AddField("Combat power", m.CombatPower.ToString("N0"), inline: true)
        .AddField("Gear score", m.GearScore.ToString("N0"), inline: true)
        .AddField("Status", m.IsRegistered ? "Registered" : "Unregistered", inline: true)
        .WithFooter("Last updated")
        .WithTimestamp(new DateTimeOffset(DateTime.SpecifyKind(m.UpdatedAtUtc, DateTimeKind.Utc)))
        .Build();
}
