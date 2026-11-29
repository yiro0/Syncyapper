using Discord;
using Discord.Interactions;
using Syncyapper.Data;
using Syncyapper.Preconditions;
using Syncyapper.Services;

namespace Syncyapper.Modules;

[RequireContext(ContextType.Guild)]
[RequireMember]
public sealed class RegistrationModule(MemberService members) : InteractionModuleBase<SocketInteractionContext>
{
    private ulong GuildId => Context.Interaction.GuildId!.Value;

    [SlashCommand("register", "Register your character with the bot")]
    public async Task Register(
        [Summary("character", "Character name")] string character,
        [Summary("class", "Your class")] CharacterClass @class,
        [Summary("cp", CpHelp.Text)] string combatPower,
        [Summary("gs", "Gear score, whole number e.g. 300")] int gearScore)
    {
        var cp = members.ParseCombatPower(combatPower);
        if (!cp.Ok)
        {
            await RespondAsync(cp.Error, ephemeral: true);
            return;
        }
        var result = await members.RegisterAsync(GuildId, Context.User.Id, new ProfileInput(character, @class.Name, cp.Value, gearScore));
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
        var result = await members.UnregisterAsync(GuildId, Context.User.Id);
        await RespondAsync(result.Ok
                ? $"You're unregistered and were removed from {result.Value} open event(s). Use `/register` to come back."
                : result.Error,
            ephemeral: true);
    }
}

[RequireContext(ContextType.Guild)]
[RequireMember]
[Group("member", "Your character profile")]
public sealed class MemberModule(MemberService members, IServiceProvider services) : InteractionModuleBase<SocketInteractionContext>
{
    private ulong GuildId => Context.Interaction.GuildId!.Value;

    [SlashCommand("update", "Update your character details (only fill what changed)")]
    public async Task Update(
        [Summary("character", "Character name")] string? character = null,
        [Summary("class", "Your class")] CharacterClass? @class = null,
        [Summary("cp", CpHelp.Text)] string? combatPower = null,
        [Summary("gs", "Gear score, whole number e.g. 300")] int? gearScore = null)
    {
        int? cpValue = null;
        if (combatPower is not null)
        {
            var cp = members.ParseCombatPower(combatPower);
            if (!cp.Ok)
            {
                await RespondAsync(cp.Error, ephemeral: true);
                return;
            }
            cpValue = cp.Value;
        }
        var result = await members.UpdateAsync(GuildId, Context.User.Id, new ProfileInput(character, @class?.Name, cpValue, gearScore));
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
        if (user.Id != Context.User.Id && !await Access.HasAsync(Context, services, RoleKind.Lead))
        {
            await RespondAsync("Only Leads can view other members' profiles.", ephemeral: true);
            return;
        }

        var member = await members.FindAsync(GuildId, user.Id);
        if (member is null)
        {
            await RespondAsync(user.Id == Context.User.Id ? "You're not registered yet. Use `/register`." : $"{user.Mention} isn't registered.",
                ephemeral: true, allowedMentions: AllowedMentions.None);
            return;
        }
        await RespondAsync(embed: MemberEmbeds.Profile(member, user), ephemeral: true);
    }
}

internal static class CpHelp
{
    public const string Text = "Combat power: 209.1k, 209,1 or 209100 (small numbers = thousands)";
}

internal static class MemberEmbeds
{
    public static Embed Profile(Member m, IUser user) => new EmbedBuilder()
        .WithAuthor(user)
        .WithTitle(m.CharacterName)
        .AddField("Class", m.Class, inline: true)
        .AddField("Combat power", CombatPower.Format(m.CombatPower), inline: true)
        .AddField("Gear score", m.GearScore.ToString("N0"), inline: true)
        .AddField("Status", m.IsRegistered ? "Registered" : "Unregistered", inline: true)
        .WithFooter("Last updated")
        .WithTimestamp(new DateTimeOffset(DateTime.SpecifyKind(m.UpdatedAtUtc, DateTimeKind.Utc)))
        .Build();
}
