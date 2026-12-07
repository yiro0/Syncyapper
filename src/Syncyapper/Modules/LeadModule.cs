using Discord;
using Discord.Interactions;
using Syncyapper.Data;
using Syncyapper.Preconditions;
using Syncyapper.Services;

namespace Syncyapper.Modules;

[RequireContext(ContextType.Guild)]
[RequireLead]
[Group("lead", "Things Leads do for others")]
public sealed class LeadModule(MemberService members, EventService events, EventPosts posts, ReminderService reminders, INotifier notifier) : BotModule
{
    [SlashCommand("register", "Register a character for someone else, and sign them up if you pick an event")]
    public async Task Register(
        [Summary("user", "Who plays this character")] IUser user,
        [Summary("character", "Character name")] string character,
        [Summary("server", "Game server: pick from the list or type its name or tag"), Autocomplete(typeof(GameServerAutocomplete))] string server,
        [Summary("class", "Their class")] CharacterClass @class,
        [Summary("cp", CpHelp.Text)] string? combatPower = null,
        [Summary("gs", "Optional. Gear score, whole number e.g. 300")] int? gearScore = null,
        [Summary("event", "Also sign them up for this event"), Autocomplete(typeof(ManagedEventAutocomplete))] int? eventId = null,
        [Summary("even_if_unregistered", "Also if they used /unregister")] bool evenIfUnregistered = false,
        [Summary("tell", "Send them a message (default: yes)")] bool tell = true)
    {
        if (user.IsBot || user is not IGuildUser)
        {
            await FollowupAsync("Pick a person who is on this server.", ephemeral: true);
            return;
        }
        int? cp = null;
        if (combatPower is not null)
        {
            var parsed = members.ParseCombatPower(combatPower);
            if (!parsed.Ok)
            {
                await FollowupAsync(parsed.Error, ephemeral: true);
                return;
            }
            cp = parsed.Value;
        }

        var result = await members.RegisterForAsync(GuildId, Context.User.Id, user.Id,
            new ProfileInput(character, @class.Name, cp, gearScore, server), evenIfUnregistered);
        if (!result.Ok)
        {
            await FollowupAsync(result.Error, ephemeral: true);
            return;
        }

        await posts.RefreshCharacterAsync(result.Value!.Id);
        var name = result.Value.FullName;
        var text = $"{user.Mention} is registered as **{name}**.";
        var message = $"{Context.User.Mention} registered you on **{Context.Guild.Name}** as **{name}**. `/help` there shows what you can do, `/unregister` takes you off.";
        if (eventId is { } id)
        {
            var added = await events.AddAsync(GuildId, id, Context.User.Id, user.Id, result.Value.Id, evenIfNo: false);
            if (added.Ok)
            {
                var updated = await posts.RefreshAsync(added.Value!);
                text += $" They're signed up for {EventBoard.Jump(added.Value!)}.{Outdated(updated)}";
                if (tell) await reminders.TellAsync(added.Value!, user.Id, message + " You're signed up for this event.");
            }
            else text += $"\n⚠️ They're not signed up: {added.Error}";
            if (!added.Ok && tell) await notifier.DmAsync(user.Id, message);
        }
        else if (tell && !await notifier.DmAsync(user.Id, message)) text += "\nI couldn't message them, their DMs are closed. Please let them know.";
        await FollowupAsync(text, ephemeral: true, allowedMentions: AllowedMentions.None);
    }

    [SlashCommand("unregister", "Unregister someone, the same as their own /unregister")]
    public async Task Unregister(
        [Summary("member", "Who to unregister")] IUser user,
        [Summary("tell", "Send them a message (default: yes)")] bool tell = true)
    {
        var result = await members.UnregisterForAsync(GuildId, Context.User.Id, user.Id);
        if (!result.Ok)
        {
            await FollowupAsync(result.Error, ephemeral: true);
            return;
        }
        var updated = await posts.RefreshAllAsync(result.Value!);
        var text = $"{user.Mention} is unregistered and was removed from {result.Value!.Count} open event(s).{Outdated(updated)}";
        var message = $"{Context.User.Mention} unregistered you on **{Context.Guild.Name}**: you were taken off open events and won't be signed up or pinged. `/register` there brings you back.";
        if (tell && user.Id != Context.User.Id && !await notifier.DmAsync(user.Id, message))
            text += "\nI couldn't message them, their DMs are closed.";
        await FollowupAsync(text, ephemeral: true, allowedMentions: AllowedMentions.None);
    }
}

[RequireContext(ContextType.Guild)]
[RequireLead]
[Group("members", "Everyone registered on this server")]
public sealed class MembersModule(MemberService members, MemberList list) : BotModule
{
    [SlashCommand("view", "List everyone who is registered, with their characters")]
    public async Task View([Summary("class", "Only this class")] CharacterClass? @class = null)
    {
        var (embed, buttons) = list.Build(await members.ListAsync(GuildId), 0, @class?.Name);
        await FollowupAsync(embed: embed, components: buttons, ephemeral: true, allowedMentions: AllowedMentions.None);
    }

    [ComponentInteraction(MemberList.PageButton + ":*:*", ignoreGroupNames: true)]
    public async Task Page(int page, string characterClass)
    {
        var (embed, buttons) = list.Build(await members.ListAsync(GuildId), page, characterClass == MemberList.AnyClass ? null : characterClass);
        await ModifyOriginalResponseAsync(m =>
        {
            m.Embed = embed;
            m.Components = buttons;
        });
    }
}
