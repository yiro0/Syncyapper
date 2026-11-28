using Discord;
using Discord.Interactions;
using Microsoft.Extensions.Options;
using Syncyapper.Data;
using Syncyapper.Preconditions;
using Syncyapper.Services;

namespace Syncyapper.Modules;

[RequireContext(ContextType.Guild)]
[RequireLead]
[Group("party", "Party setup for an event")]
public sealed class PartyModule(PartyService parties, IOptions<BotOptions> bot) : InteractionModuleBase<SocketInteractionContext>
{
    // Discord limits: 25 fields per embed, 1024 chars per field value.
    private const int DiscordMaxFields = 25;
    private const int DiscordFieldMax = 1024;

    [SlashCommand("assign", "Put a signed-up member into a party slot (swaps if the slot is taken)")]
    public async Task Assign(
        [Summary("event"), Autocomplete(typeof(OpenEventAutocomplete))] int eventId,
        [Summary("user", "Member to place")] IUser user,
        [Summary("party"), Autocomplete(typeof(PartyNameAutocomplete))] int party,
        [Summary("slot"), Autocomplete(typeof(PartySlotAutocomplete))] int slot)
    {
        var result = await parties.AssignAsync(eventId, Context.User.Id, user.Id, party, slot);
        if (!result.Ok)
        {
            await RespondAsync(result.Error, ephemeral: true);
            return;
        }

        var o = result.Value!;
        var text = $"{user.Mention} → **{parties.SlotName(party, slot)}**";
        if (o.Displaced is { } d)
            text += $"\n<@{d.DiscordUserId}> moved to **{parties.SlotName(o.Event.Signups.First(s => s.MemberId == d.Id).PartyIndex, o.Event.Signups.First(s => s.MemberId == d.Id).SlotIndex)}**";
        await RespondAsync(text, embed: BuildView(o.Event), ephemeral: true, allowedMentions: AllowedMentions.None);
    }

    [SlashCommand("unassign", "Remove a member from their party slot")]
    public async Task Unassign(
        [Summary("event"), Autocomplete(typeof(OpenEventAutocomplete))] int eventId,
        [Summary("user")] IUser user)
    {
        var result = await parties.UnassignAsync(eventId, Context.User.Id, user.Id);
        if (!result.Ok)
        {
            await RespondAsync(result.Error, ephemeral: true);
            return;
        }
        await RespondAsync($"{user.Mention} unassigned.", embed: BuildView(result.Value!), ephemeral: true, allowedMentions: AllowedMentions.None);
    }

    [SlashCommand("clear", "Unassign everyone in an event")]
    public async Task Clear([Summary("event"), Autocomplete(typeof(OpenEventAutocomplete))] int eventId)
    {
        var result = await parties.ClearAsync(eventId, Context.User.Id);
        await RespondAsync(result.Ok ? "All parties cleared." : result.Error, ephemeral: true);
    }

    [SlashCommand("view", "Show parties for an event")]
    public async Task View(
        [Summary("event"), Autocomplete(typeof(OpenEventAutocomplete))] int eventId,
        [Summary("public", "Post it in the channel instead of only to you")] bool isPublic = false)
    {
        var ev = await parties.GetEventAsync(eventId);
        if (ev is null)
        {
            await RespondAsync("Event not found.", ephemeral: true);
            return;
        }
        await RespondAsync(embed: BuildView(ev), ephemeral: !isPublic, allowedMentions: AllowedMentions.None);
    }

    private Embed BuildView(SanctuaryEvent ev)
    {
        var eb = new EmbedBuilder()
            .WithTitle($"Parties — {ev.Sanctuary}")
            .WithDescription($"Event {EventBoard.Jump(ev, bot.Value.GuildId)} • <t:{new DateTimeOffset(DateTime.SpecifyKind(ev.StartsAtUtc, DateTimeKind.Utc)).ToUnixTimeSeconds()}:F>");

        var active = ev.Signups.Where(s => s.Status != SignupStatus.Declined && s.Member.IsRegistered).ToList();

        // Reserve one field for the unassigned list.
        foreach (var (party, p) in parties.Layout.Select((x, i) => (x, i)).Take(DiscordMaxFields - 1))
        {
            var lines = party.Slots.Select((slot, i) =>
            {
                var s = active.FirstOrDefault(x => x.PartyIndex == p && x.SlotIndex == i);
                return s is null
                    ? $"`{i + 1}` {slot}: —"
                    : $"`{i + 1}` {slot}: <@{s.Member.DiscordUserId}> {s.Member.CharacterName} · {s.Member.Class} · CP {s.Member.CombatPower:N0}{Tentative(s)}";
            });
            var filled = active.Count(x => x.PartyIndex == p && x.SlotIndex < party.Slots.Count);
            eb.AddField($"{party.Name} ({filled}/{party.Slots.Count})", Truncate(string.Join("\n", lines)));
        }

        var unassigned = active.Where(s => !parties.IsPlaced(s)).OrderBy(s => s.SignedAtUtc).ToList();
        eb.AddField($"Unassigned ({unassigned.Count})", Truncate(unassigned.Count == 0
            ? "—"
            : string.Join("\n", unassigned.Select(s => $"<@{s.Member.DiscordUserId}> {s.Member.CharacterName} · {s.Member.Class} · CP {s.Member.CombatPower:N0}{Tentative(s)}"))));
        return eb.Build();
    }

    private static string Tentative(Signup s) => s.Status == SignupStatus.Tentative ? " *(tentative)*" : "";

    private static string Truncate(string s) => s.Length <= DiscordFieldMax ? s : s[..(DiscordFieldMax - 2)] + "\n…";
}
