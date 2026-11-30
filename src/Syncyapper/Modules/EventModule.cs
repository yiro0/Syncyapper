using Discord;
using Discord.Interactions;
using Syncyapper.Data;
using Syncyapper.Preconditions;
using Syncyapper.Services;

namespace Syncyapper.Modules;

[RequireContext(ContextType.Guild)]
[RequireLead]
[Group("event", "Manage sanctuary events")]
public sealed class EventModule(EventService events, EventBoard board, GuildSettingsService settings, ReminderService reminders, INotifier notifier)
    : InteractionModuleBase<SocketInteractionContext>
{
    private const int ListMax = 20;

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

    [SlashCommand("list", "List open and closed events")]
    public async Task List()
    {
        var open = (await events.ListManagedAsync(GuildId)).Take(ListMax).ToList();
        if (open.Count == 0)
        {
            await RespondAsync("No events.", ephemeral: true);
            return;
        }

        var lines = open.Select(e =>
        {
            var unix = new DateTimeOffset(DateTime.SpecifyKind(e.StartsAtUtc, DateTimeKind.Utc)).ToUnixTimeSeconds();
            var counts = e.Signups.GroupBy(s => s.Status).ToDictionary(g => g.Key, g => g.Count());
            return $"{EventBoard.Jump(e)} **{e.Sanctuary}** <t:{unix}:f>{(e.Status == EventStatus.Closed ? " (closed)" : "")} — "
                 + $"✅ {counts.GetValueOrDefault(SignupStatus.SignedUp)} · ❌ {counts.GetValueOrDefault(SignupStatus.Declined)}";
        });
        await RespondAsync(embed: new EmbedBuilder().WithTitle("Events").WithDescription(string.Join("\n", lines)).Build(), ephemeral: true);
    }

    [SlashCommand("close", "Close sign ups for an event")]
    public Task Close([Summary("event"), Autocomplete(typeof(OpenEventAutocomplete))] int eventId) =>
        Apply(events.CloseAsync(GuildId, eventId, Context.User.Id), "closed");

    [SlashCommand("cancel", "Cancel an event")]
    public Task Cancel([Summary("event"), Autocomplete(typeof(ManagedEventAutocomplete))] int eventId) =>
        Apply(events.CancelAsync(GuildId, eventId, Context.User.Id), "cancelled");

    [SlashCommand("reopen", "Reopen sign ups for a closed event")]
    public Task Reopen([Summary("event"), Autocomplete(typeof(ReopenableEventAutocomplete))] int eventId) =>
        Apply(events.ReopenAsync(GuildId, eventId, Context.User.Id), "reopened");

    [SlashCommand("add", "Sign someone up (works when sign-ups are closed too)")]
    public async Task Add(
        [Summary("event"), Autocomplete(typeof(ManagedEventAutocomplete))] int eventId,
        [Summary("user", "Registered member")] IUser user,
        [Summary("character", "Which character (default: their default one)"), Autocomplete(typeof(UserCharacterAutocomplete))] int? characterId = null,
        [Summary("even_if_no", "Also if they answered No")] bool evenIfNo = false,
        [Summary("tell", "Send them a message (default: yes)")] bool tell = true)
    {
        await DeferAsync(ephemeral: true);
        var result = await events.AddAsync(GuildId, eventId, Context.User.Id, user.Id, characterId, evenIfNo);
        var ev = result.Value;
        var note = ev is { Status: EventStatus.Open } ? "Can't make it? Click No on the event." : "Can't make it? Tell a Lead.";
        await Changed(result, user, tell, $"{Context.User.Mention} signed you up. {note}", "is signed up for");
    }

    [SlashCommand("remove", "Take someone off an event (counts as No)")]
    public async Task Remove(
        [Summary("event"), Autocomplete(typeof(ManagedEventAutocomplete))] int eventId,
        [Summary("user")] IUser user,
        [Summary("tell", "Send them a message (default: yes)")] bool tell = true)
    {
        await DeferAsync(ephemeral: true);
        var result = await events.RemoveAsync(GuildId, eventId, Context.User.Id, user.Id);
        await Changed(result, user, tell, $"{Context.User.Mention} took you off this event.", "was taken off");
    }

    private async Task Changed(Result<SanctuaryEvent> result, IUser user, bool tell, string message, string done)
    {
        if (!result.Ok)
        {
            await FollowupAsync(result.Error, ephemeral: true);
            return;
        }
        var ev = result.Value!;
        await board.RefreshAsync(ev);
        if (tell && user.Id != Context.User.Id) await reminders.TellAsync(ev, user.Id, message);
        await FollowupAsync($"{user.Mention} {done} {EventBoard.Jump(ev)}.", ephemeral: true, allowedMentions: AllowedMentions.None);
    }

    [SlashCommand("reschedule", "Move an event to a new time, keeping all answers")]
    public async Task Reschedule(
        [Summary("event"), Autocomplete(typeof(ManagedEventAutocomplete))] int eventId,
        [Summary("time", "Discord timestamp <t:unix:F>, unix seconds, or text like 2026-12-01 20:00")] string time,
        [Summary("ping", "Ping everyone who said Yes or hasn't answered (default: no)")] bool ping = false)
    {
        await DeferAsync(ephemeral: true);
        var before = (await events.GetAsync(GuildId, eventId))?.StartsAtUtc;
        var result = await events.RescheduleAsync(GuildId, eventId, Context.User.Id, time);
        if (!result.Ok)
        {
            await FollowupAsync(result.Error, ephemeral: true);
            return;
        }
        await board.RefreshAsync(result.Value!);
        if (ping) await reminders.AnnounceRescheduleAsync(result.Value!, before!.Value);
        await FollowupAsync($"Event {EventBoard.Jump(result.Value!)} moved.", ephemeral: true);
    }

    [SlashCommand("ping", "Ping a group of people about an event")]
    public async Task Ping(
        [Summary("event"), Autocomplete(typeof(ManagedEventAutocomplete))] int eventId,
        [Summary("who", "Who to ping")] PingWho who,
        [Summary("message", "Optional text")] string? message = null)
    {
        await DeferAsync(ephemeral: true);
        var result = await reminders.PingAsync(GuildId, eventId, Context.User.Id, who, message);
        await FollowupAsync(result.Ok ? $"Pinged {result.Value} people." : result.Error, ephemeral: true);
    }

    [SlashCommand("takeover", "Become the Lead of an event")]
    public Task TakeOver([Summary("event"), Autocomplete(typeof(ManagedEventAutocomplete))] int eventId) => TakeOverAsync(eventId);

    [ComponentInteraction(ReminderService.TakeOverButton + ":*", ignoreGroupNames: true)]
    public Task TakeOverButton(int eventId) => TakeOverAsync(eventId);

    private async Task TakeOverAsync(int eventId)
    {
        await DeferAsync(ephemeral: true);
        var before = (await events.GetAsync(GuildId, eventId))?.LeadUserId;
        var result = await events.TakeOverAsync(GuildId, eventId, Context.User.Id);
        if (!result.Ok)
        {
            await FollowupAsync(result.Error, ephemeral: true);
            return;
        }
        if (before is { } previous)
            await notifier.DmAsync(previous, $"{Context.User.Mention} took over **{result.Value!.Sanctuary}** {EventBoard.Jump(result.Value)}.");
        await FollowupAsync($"You now lead {EventBoard.Jump(result.Value!)}. Party reminders will come to you.", ephemeral: true);
    }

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
