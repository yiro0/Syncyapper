using Discord;
using Discord.Interactions;
using Microsoft.Extensions.Options;
using Syncyapper.Data;
using Syncyapper.Preconditions;
using Syncyapper.Services;

namespace Syncyapper.Modules;

[RequireContext(ContextType.Guild)]
[RequireLead]
[Group("event", "Manage sanctuary events")]
public sealed class EventModule(EventService events, EventBoard board, IOptions<BotOptions> bot, IOptionsSnapshot<EventOptions> eventOpt)
    : InteractionModuleBase<SocketInteractionContext>
{
    [SlashCommand("create", "Create a sanctuary event and post its sign-up message")]
    public async Task Create(
        [Summary("sanctuary", "Sanctuary name"), Autocomplete(typeof(SanctuaryAutocomplete))] string sanctuary,
        [Summary("time", "Start time, e.g. 2026-12-01 20:00 (see Events:DateTimeFormat / TimeZone)")] string time,
        [Summary("note", "Optional note shown on the post")] string? note = null,
        [Summary("channel", "Where to post (default: this channel)")] ITextChannel? channel = null)
    {
        var target = channel ?? Context.Channel as ITextChannel;
        if (target is null)
        {
            await RespondAsync("Run this in a text channel or pick one.", ephemeral: true);
            return;
        }

        var result = await events.CreateAsync(Context.User.Id, sanctuary, time, note, target.Id);
        if (!result.Ok)
        {
            await RespondAsync($"{result.Error}\nTime zone: `{eventOpt.Value.TimeZone}`, format: `{eventOpt.Value.DateTimeFormat}`.", ephemeral: true);
            return;
        }

        var ev = result.Value!;
        var msg = await target.SendMessageAsync(embed: board.BuildEmbed(ev), components: board.BuildButtons(ev));
        await events.SetMessageAsync(ev, msg.Id);
        await RespondAsync($"Event {EventBoard.Jump(ev, bot.Value.GuildId)} created in {target.Mention}.", ephemeral: true);
    }

    [SlashCommand("list", "List open events")]
    public async Task List()
    {
        var open = await events.ListOpenAsync();
        if (open.Count == 0)
        {
            await RespondAsync("No open events.", ephemeral: true);
            return;
        }

        var lines = open.Select(e =>
        {
            var unix = new DateTimeOffset(DateTime.SpecifyKind(e.StartsAtUtc, DateTimeKind.Utc)).ToUnixTimeSeconds();
            var counts = e.Signups.GroupBy(s => s.Status).ToDictionary(g => g.Key, g => g.Count());
            return $"{EventBoard.Jump(e, bot.Value.GuildId)} **{e.Sanctuary}** <t:{unix}:f> — "
                 + $"✅ {counts.GetValueOrDefault(SignupStatus.SignedUp)} · ❔ {counts.GetValueOrDefault(SignupStatus.Tentative)} · ❌ {counts.GetValueOrDefault(SignupStatus.Declined)}";
        });
        await RespondAsync(embed: new EmbedBuilder().WithTitle("Open events").WithDescription(string.Join("\n", lines)).Build(), ephemeral: true);
    }

    [SlashCommand("close", "Close sign ups for an event")]
    public Task Close([Summary("event"), Autocomplete(typeof(OpenEventAutocomplete))] int eventId) =>
        Apply(events.CloseAsync(eventId, Context.User.Id), "closed");

    [SlashCommand("cancel", "Cancel an event")]
    public Task Cancel([Summary("event"), Autocomplete(typeof(OpenEventAutocomplete))] int eventId) =>
        Apply(events.CancelAsync(eventId, Context.User.Id), "cancelled");

    [SlashCommand("reopen", "Reopen sign ups for a closed event")]
    public Task Reopen([Summary("event", "Event number")] int eventId) =>
        Apply(events.ReopenAsync(eventId, Context.User.Id), "reopened");

    private async Task Apply(Task<Result<SanctuaryEvent>> action, string verb)
    {
        var result = await action;
        if (!result.Ok)
        {
            await RespondAsync(result.Error, ephemeral: true);
            return;
        }
        await board.RefreshAsync(result.Value!);
        await RespondAsync($"Event {EventBoard.Jump(result.Value!, bot.Value.GuildId)} {verb}.", ephemeral: true);
    }
}
