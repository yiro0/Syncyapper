using Discord;
using Discord.Interactions;
using Syncyapper.Data;
using Syncyapper.Preconditions;
using Syncyapper.Services;

namespace Syncyapper.Modules;

[RequireContext(ContextType.Guild)]
[RequireLead]
public sealed class ReminderModule(ReminderSettingsService reminders, ReminderService pings, EventService events, ReminderPanel panel, TimeProvider clock) : BotModule
{
    [SlashCommand("reminders", "Show or change reminders, with menus (typing a preset or custom works too)")]
    public async Task Reminders(
        [Summary("preset", "Which reminders to send")] ReminderPreset? preset = null,
        [Summary("custom", "Your own times, e.g. yes 1d channel; going 10m dm unless-voice")] string? custom = null,
        [Summary("event", "Only this event (default: whole server)"), Autocomplete(typeof(ManagedEventAutocomplete))] int? eventId = null)
    {
        if (custom is not null) preset ??= ReminderPreset.Custom;
        string? notice = null;
        if (preset is not null)
        {
            var result = await reminders.SetAsync(GuildId, Context.User.Id, eventId, preset, custom);
            if (!result.Ok)
            {
                await FollowupAsync(result.Error, ephemeral: true);
                return;
            }
            notice = "Saved.";
        }
        var ev = eventId is { } id ? await events.GetAsync(GuildId, id) : null;
        if (eventId is not null && ev is null)
        {
            await FollowupAsync("Event not found.", ephemeral: true);
            return;
        }
        await FollowupAsync(components: await MainAsync(ev, notice), ephemeral: true, flags: MessageFlags.ComponentsV2, allowedMentions: AllowedMentions.None);
    }

    [ComponentInteraction(ReminderPanel.Home + ":*", ignoreGroupNames: true)]
    public Task Home(int eventId) => ShowAsync(eventId);

    [ComponentInteraction(ReminderPanel.Preset + ":*", ignoreGroupNames: true)]
    public async Task Preset(int eventId, string[] picked)
    {
        var preset = picked[0] == ReminderPanel.ServerSetting ? (ReminderPreset?)null : Enum.Parse<ReminderPreset>(picked[0]);
        var result = await reminders.SetAsync(GuildId, Context.User.Id, Scope(eventId), preset, null);
        await ShowAsync(eventId, result.Ok ? "Saved." : result.Error);
    }

    [ComponentInteraction(ReminderPanel.Group + ":*", ignoreGroupNames: true)]
    public Task Group(int eventId, string[] picked) => ReplaceAsync(panel.GroupTime(eventId, picked[0]));

    [ComponentInteraction(ReminderPanel.GroupWhen + ":*:*", ignoreGroupNames: true)]
    public async Task GroupWhen(int eventId, string who, string[] picked)
    {
        if (picked[0] != ReminderPanel.Now)
        {
            await ReplaceAsync(panel.GroupPlace(eventId, who, picked[0]));
            return;
        }
        var settled = (await events.GetAsync(GuildId, eventId))?.SettledAtUtc is not null;
        var group = who switch
        {
            "noreaction" => PingWho.NoReaction,
            "going" when settled => PingWho.InParty,
            _ => PingWho.Yes
        };
        var result = await pings.PingAsync(GuildId, eventId, Context.User.Id, group, null);
        await ShowAsync(eventId, result.Ok ? $"Pinged {result.Value} people." : result.Error);
    }

    [ComponentInteraction(ReminderPanel.GroupWhere + ":*:*:*", ignoreGroupNames: true)]
    public async Task GroupWhere(int eventId, string who, string when, string[] picked)
    {
        var result = await reminders.AddRuleAsync(GuildId, Context.User.Id, Scope(eventId), $"{who} {when} {picked[0]}");
        await ShowAsync(eventId, result.Ok ? "Reminder added." : result.Error);
    }

    [ComponentInteraction(ReminderPanel.Person + ":*", ignoreGroupNames: true)]
    public Task Person(int eventId, IUser[] picked) => ReplaceAsync(panel.PersonType(eventId, picked[0].Id));

    [ComponentInteraction(ReminderPanel.PersonKind + ":*:*", ignoreGroupNames: true)]
    public Task PersonKind(int eventId, ulong userId, string[] picked) => ReplaceAsync(picked[0] == ReminderPanel.Now
        ? panel.PersonPlace(eventId, userId, ReminderPanel.Now, ReminderPanel.Now)
        : panel.PersonTime(eventId, userId, picked[0]));

    [ComponentInteraction(ReminderPanel.PersonWhen + ":*:*:*", ignoreGroupNames: true)]
    public Task PersonWhen(int eventId, ulong userId, string kind, string[] picked) => ReplaceAsync(panel.PersonPlace(eventId, userId, kind, picked[0]));

    [ComponentInteraction(ReminderPanel.PersonWhere + ":*:*:*:*", ignoreGroupNames: true)]
    public async Task PersonWhere(int eventId, ulong userId, string kind, string when, string[] picked)
    {
        var parts = picked[0].Split(' ');
        if (kind == ReminderPanel.Now)
        {
            var sent = await pings.NudgeAsync(GuildId, eventId, Context.User.Id, userId, dm: parts[0] == "dm");
            await ShowAsync(eventId, sent.Ok ? $"Sent to <@{userId}>." : sent.Error);
            return;
        }
        var result = await reminders.AddPersonalAsync(GuildId, Context.User.Id, userId, Scope(eventId),
            ReminderRules.ParseTime(when) ?? TimeSpan.Zero, parts.Length > 1 ? ReminderRules.ParseTime(parts[1]) : null,
            dm: parts[0] == "dm", untilAnswered: kind == ReminderPanel.UntilAnswered);
        await ShowAsync(eventId, result.Ok ? $"Reminder for <@{userId}> added." + await TooLateAsync(eventId, result.Value!) : result.Error);
    }

    [ComponentInteraction(ReminderPanel.Remove + ":*", ignoreGroupNames: true)]
    public async Task Remove(int eventId, string[] picked)
    {
        var kind = picked[0][0];
        var number = int.Parse(picked[0][2..]);
        var result = kind == 'g'
            ? await reminders.RemoveRuleAsync(GuildId, Context.User.Id, Scope(eventId), number)
            : await reminders.RemovePersonalAsync(GuildId, Context.User.Id, number);
        await ShowAsync(eventId, result.Ok ? "Reminder removed." : result.Error);
    }

    /// <summary>A reminder for one event whose time has already passed would never be sent, so the Lead is told.</summary>
    private async Task<string> TooLateAsync(int eventId, PersonalReminder r)
    {
        if (Scope(eventId) is not { } id || await events.GetAsync(GuildId, id) is not { } ev) return "";
        return ev.StartsAtUtc.AddMinutes(-r.BeforeMinutes) < clock.GetUtcNow().UtcDateTime && r.EveryMinutes is null
            ? "\n⚠️ That time has already passed for this event, so it won't be sent."
            : "";
    }

    private static int? Scope(int eventId) => eventId == 0 ? null : eventId;

    private async Task ShowAsync(int eventId, string? notice = null)
    {
        var ev = Scope(eventId) is { } id ? await events.GetAsync(GuildId, id) : null;
        if (eventId != 0 && ev is null) await ReplaceAsync(new ComponentBuilderV2().WithTextDisplay("Event not found.").Build());
        else await ReplaceAsync(await MainAsync(ev, notice));
    }

    private async Task<MessageComponent> MainAsync(SanctuaryEvent? ev, string? notice) =>
        panel.Main(ev, await reminders.DescribeAsync(GuildId, ev?.Id), await reminders.RulesAsync(GuildId, ev?.Id), await reminders.PersonalAsync(GuildId, ev?.Id), Name, notice);

    private string Name(ulong userId) => Context.Guild.GetUser(userId)?.DisplayName ?? $"user {userId}";

    private Task ReplaceAsync(MessageComponent components) =>
        ModifyOriginalResponseAsync(m =>
        {
            m.Components = components;
            m.Flags = MessageFlags.ComponentsV2;
            m.AllowedMentions = AllowedMentions.None;
        });
}
