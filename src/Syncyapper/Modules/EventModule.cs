using Discord;
using Discord.Interactions;
using Syncyapper.Data;
using Syncyapper.Preconditions;
using Syncyapper.Services;

namespace Syncyapper.Modules;

[RequireContext(ContextType.Guild)]
[RequireLead]
[Group("event", "Manage sanctuary events")]
public sealed class EventModule(EventService events, EventBoard board, GuildSettingsService settings)
    : InteractionModuleBase<SocketInteractionContext>
{
    private ulong GuildId => Context.Interaction.GuildId!.Value;

    [SlashCommand("create", "Create a sanctuary event and post its sign-up message")]
    public async Task Create(
        [Summary("sanctuary", "Sanctuary name"), Autocomplete(typeof(SanctuaryAutocomplete))] string sanctuary,
        [Summary("time", "Discord timestamp <t:unix:F>, unix seconds, or text like 2026-12-01 20:00")] string time,
        [Summary("note", "Optional note shown on the post")] string? note = null,
        [Summary("channel", "Where to post (default: the sign-up channel from /setup)")] ITextChannel? channel = null,
        [Summary("voice", "Where people meet (default: the voice channel from /setup)")] IVoiceChannel? voice = null)
    {
        var defaults = await settings.GetAsync(GuildId);
        var target = channel
            ?? (defaults?.SignupChannelId is { } id ? Context.Guild.GetTextChannel(id) : null)
            ?? Context.Channel as ITextChannel;
        if (target is null)
        {
            await RespondAsync("Run this in a text channel or pick one.", ephemeral: true);
            return;
        }

        var result = await events.CreateAsync(GuildId, Context.User.Id, sanctuary, time, note, target.Id, voice?.Id ?? defaults?.VoiceChannelId);
        if (!result.Ok)
        {
            await RespondAsync(result.Error, ephemeral: true);
            return;
        }

        var ev = result.Value!;
        var msg = await target.SendMessageAsync(embed: board.BuildEmbed(ev), components: board.BuildButtons(ev));
        await events.SetMessageAsync(ev, msg.Id);
        await RespondAsync($"Event {EventBoard.Jump(ev)} created in {target.Mention}.", ephemeral: true);
    }

    [SlashCommand("list", "List open events")]
    public async Task List()
    {
        var open = await events.ListOpenAsync(GuildId);
        if (open.Count == 0)
        {
            await RespondAsync("No open events.", ephemeral: true);
            return;
        }

        var lines = open.Select(e =>
        {
            var unix = new DateTimeOffset(DateTime.SpecifyKind(e.StartsAtUtc, DateTimeKind.Utc)).ToUnixTimeSeconds();
            var counts = e.Signups.GroupBy(s => s.Status).ToDictionary(g => g.Key, g => g.Count());
            return $"{EventBoard.Jump(e)} **{e.Sanctuary}** <t:{unix}:f> — "
                 + $"✅ {counts.GetValueOrDefault(SignupStatus.SignedUp)} · ❔ {counts.GetValueOrDefault(SignupStatus.Tentative)} · ❌ {counts.GetValueOrDefault(SignupStatus.Declined)}";
        });
        await RespondAsync(embed: new EmbedBuilder().WithTitle("Open events").WithDescription(string.Join("\n", lines)).Build(), ephemeral: true);
    }

    [SlashCommand("close", "Close sign ups for an event")]
    public Task Close([Summary("event"), Autocomplete(typeof(OpenEventAutocomplete))] int eventId) =>
        Apply(events.CloseAsync(GuildId, eventId, Context.User.Id), "closed");

    [SlashCommand("cancel", "Cancel an event")]
    public Task Cancel([Summary("event"), Autocomplete(typeof(OpenEventAutocomplete))] int eventId) =>
        Apply(events.CancelAsync(GuildId, eventId, Context.User.Id), "cancelled");

    [SlashCommand("reopen", "Reopen sign ups for a closed event")]
    public Task Reopen([Summary("event", "Event number")] int eventId) =>
        Apply(events.ReopenAsync(GuildId, eventId, Context.User.Id), "reopened");

    private async Task Apply(Task<Result<SanctuaryEvent>> action, string verb)
    {
        var result = await action;
        if (!result.Ok)
        {
            await RespondAsync(result.Error, ephemeral: true);
            return;
        }
        await board.RefreshAsync(result.Value!);
        await RespondAsync($"Event {EventBoard.Jump(result.Value!)} {verb}.", ephemeral: true);
    }
}
