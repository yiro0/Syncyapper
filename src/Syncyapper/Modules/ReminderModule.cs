using Discord;
using Discord.Interactions;
using Syncyapper.Data;
using Syncyapper.Preconditions;
using Syncyapper.Services;

namespace Syncyapper.Modules;

[RequireContext(ContextType.Guild)]
[RequireLead]
public sealed class ReminderModule(ReminderSettingsService reminders, ReminderService pings, EventService events, ReminderPanel panel, PeoplePicks picks, TimeProvider clock) : BotModule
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
    public Task Person(int eventId, IUser[] picked)
    {
        var users = picked.Where(u => !u.IsBot).Select(u => u.Id).Distinct().ToList();
        return users.Count == 0 ? ShowAsync(eventId, "Pick people, not bots.") : ReplaceAsync(panel.PersonType(eventId, picks.Save(users), users));
    }

    [ComponentInteraction(ReminderPanel.PersonKind + ":*:*", ignoreGroupNames: true)]
    public Task PersonKind(int eventId, string who, string[] picked) => WithPeopleAsync(eventId, who, users => picked[0] == ReminderPanel.Now
        ? panel.PersonPlace(eventId, who, users, ReminderPanel.Now, ReminderPanel.Now)
        : panel.PersonTime(eventId, who, users, picked[0]));

    [ComponentInteraction(ReminderPanel.PersonWhen + ":*:*:*", ignoreGroupNames: true)]
    public Task PersonWhen(int eventId, string who, string kind, string[] picked) =>
        WithPeopleAsync(eventId, who, users => panel.PersonPlace(eventId, who, users, kind, picked[0]));

    [ComponentInteraction(ReminderPanel.PersonWhere + ":*:*:*:*", ignoreGroupNames: true)]
    public async Task PersonWhere(int eventId, string who, string kind, string when, string[] picked)
    {
        if (picks.Find(who) is not { } users)
        {
            await ShowAsync(eventId, Expired);
            return;
        }
        var parts = picked[0].Split(' ');
        if (kind == ReminderPanel.Now)
        {
            var sent = await pings.NudgeAsync(GuildId, eventId, Context.User.Id, users, dm: parts[0] == "dm");
            await ShowAsync(eventId, sent.Ok ? $"Sent to {ReminderPanel.People(sent.Value!)}." + Skipped(users, sent.Value!) : sent.Error);
            return;
        }
        var added = new List<PersonalReminder>();
        var errors = new List<string>();
        foreach (var userId in users)
        {
            var result = await reminders.AddPersonalAsync(GuildId, Context.User.Id, userId, Scope(eventId),
                ReminderRules.ParseTime(when) ?? TimeSpan.Zero, parts.Length > 1 ? ReminderRules.ParseTime(parts[1]) : null,
                dm: parts[0] == "dm", untilAnswered: kind == ReminderPanel.UntilAnswered);
            if (result.Ok) added.Add(result.Value!);
            else errors.Add(users.Count == 1 ? result.Error! : $"<@{userId}>: {result.Error}");
        }
        var text = added.Count == 0 ? "" : $"Reminder for {ReminderPanel.People(added.Select(r => r.UserId).ToList())} added." + await TooLateAsync(eventId, added[0]);
        await ShowAsync(eventId, string.Join("\n", errors.Prepend(text).Where(t => t.Length > 0)));
    }

    private const string Expired = "That menu is too old, pick the people again.";

    private static string Skipped(IReadOnlyList<ulong> picked, IReadOnlyList<ulong> sent) =>
        picked.Except(sent).ToList() is { Count: > 0 } skipped ? $"\nNot registered, so skipped: {ReminderPanel.People(skipped)}." : "";

    private Task WithPeopleAsync(int eventId, string who, Func<IReadOnlyList<ulong>, MessageComponent> step) =>
        picks.Find(who) is { } users ? ReplaceAsync(step(users)) : ShowAsync(eventId, Expired);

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
