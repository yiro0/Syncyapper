using Discord;
using Discord.Interactions;
using Syncyapper.Data;
using Syncyapper.Preconditions;
using Syncyapper.Services;

namespace Syncyapper.Modules;

[RequireContext(ContextType.Guild)]
[RequireLead]
[Group("party", "Party setup for an event")]
public sealed class PartyModule(PartyService parties, EventBoard board, EventPosts posts) : BotModule
{
    [SlashCommand("assign", "Put a signed-up member into a party slot (swaps if the slot is taken)")]
    public async Task Assign(
        [Summary("event"), Autocomplete(typeof(ManagedEventAutocomplete))] int eventId,
        [Summary("user", "Member to place")] IUser user,
        [Summary("party"), Autocomplete(typeof(PartyNameAutocomplete))] int party,
        [Summary("slot"), Autocomplete(typeof(PartySlotAutocomplete))] int slot)
    {
        var result = await parties.AssignAsync(GuildId, eventId, Context.User.Id, user.Id, party, slot);
        if (!result.Ok)
        {
            await FollowupAsync(result.Error, ephemeral: true);
            return;
        }

        var o = result.Value!;
        var text = $"{user.Mention} → **{parties.SlotName(party, slot)}**";
        if (o.Displaced is { } d)
        {
            var moved = o.Event.Signups.First(s => s.MemberId == d.Id);
            text += $"\n<@{d.DiscordUserId}> → **{parties.SlotName(moved.PartyIndex, moved.SlotIndex)}**";
        }
        await Done(o.Event, text);
    }

    [SlashCommand("unassign", "Remove a member from their party slot")]
    public async Task Unassign(
        [Summary("event"), Autocomplete(typeof(ManagedEventAutocomplete))] int eventId,
        [Summary("user")] IUser user)
    {
        var result = await parties.UnassignAsync(GuildId, eventId, Context.User.Id, user.Id);
        if (!result.Ok)
        {
            await FollowupAsync(result.Error, ephemeral: true);
            return;
        }
        await Done(result.Value!, $"{user.Mention} unassigned.");
    }

    [SlashCommand("clear", "Unassign everyone in an event")]
    public async Task Clear([Summary("event"), Autocomplete(typeof(ManagedEventAutocomplete))] int eventId)
    {
        var result = await parties.ClearAsync(GuildId, eventId, Context.User.Id);
        if (!result.Ok)
        {
            await FollowupAsync(result.Error, ephemeral: true);
            return;
        }
        await Done(result.Value!, "All parties cleared.");
    }

    [SlashCommand("settle", "Mark parties as final: everyone in a party is told their spot")]
    public async Task Settle(
        [Summary("event"), Autocomplete(typeof(ManagedEventAutocomplete))] int eventId,
        [Summary("settled", "False = keep arranging")] bool settled = true)
    {
        var result = await parties.SettleAsync(GuildId, eventId, Context.User.Id, settled);
        if (!result.Ok)
        {
            await FollowupAsync(result.Error, ephemeral: true);
            return;
        }
        await Done(result.Value!, settled ? "Parties settled. People will be told their spot shortly." : "Parties are open for changes again.");
    }

    [SlashCommand("view", "Show parties for an event")]
    public async Task View(
        [Summary("event"), Autocomplete(typeof(ManagedEventAutocomplete))] int eventId,
        [Summary("public", "Post it in the channel instead of only to you")] bool isPublic = false)
    {
        var ev = await parties.GetEventAsync(GuildId, eventId);
        if (ev is null)
        {
            await FollowupAsync("Event not found.", ephemeral: true);
            return;
        }
        if (!isPublic)
        {
            await FollowupAsync(embed: board.BuildPartyView(ev), ephemeral: true, allowedMentions: AllowedMentions.None);
            return;
        }
        await FollowupAsync("Posting the parties…", ephemeral: true);
        await FollowupAsync(embed: board.BuildPartyView(ev), allowedMentions: AllowedMentions.None);
    }

    /// <summary>Reply to the Lead and update the public event post.</summary>
    private async Task Done(SanctuaryEvent ev, string text)
    {
        var updated = await posts.RefreshAsync(ev);
        await FollowupAsync(text + Outdated(updated), embed: board.BuildPartyView(ev), ephemeral: true, allowedMentions: AllowedMentions.None);
    }
}
