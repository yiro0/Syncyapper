using Discord;
using Microsoft.Extensions.Options;
using Syncyapper.Data;

namespace Syncyapper.Services;

/// <summary>
/// The /reminders menus: pick a preset, add a reminder for a group or one person step by step, or remove one.
/// Event id 0 in a button means the whole server.
/// </summary>
public sealed class ReminderPanel(IOptionsSnapshot<ReminderOptions> options)
{
    public const string Home = "rem-home";
    public const string Preset = "rem-preset";
    public const string Group = "rem-g";
    public const string GroupWhen = "rem-gt";
    public const string GroupWhere = "rem-gx";
    public const string Person = "rem-p";
    public const string PersonKind = "rem-pk";
    public const string PersonWhen = "rem-pt";
    public const string PersonWhere = "rem-px";
    public const string Remove = "rem-rm";
    public const string ServerSetting = "server";
    public const string Once = "once";
    public const string UntilAnswered = "until";
    public const string Now = "now";

    private const int MenuMax = 25;

    private ReminderOptions Opt => options.Value;

    /// <summary>Everything in effect, plus the menus to change it.</summary>
    public MessageComponent Main(SanctuaryEvent? ev, string current, IReadOnlyList<ReminderRule> rules, IReadOnlyList<PersonalReminder> people, Func<ulong, string> name, string? notice = null)
    {
        var id = ev?.Id ?? 0;
        var scope = ev is null ? "whole server" : $"{ev.Sanctuary} {EventBoard.Jump(ev)}";
        var groups = rules.Count == 0 ? "No group reminders." : string.Join("\n", rules.Select((r, i) => $"`{i + 1}` {ReminderRules.Describe(r)}"));
        var single = people.Count == 0 ? "" : "\n\n**For one person**\n" + string.Join("\n", people.Select(p => $"<@{p.UserId}> · {ReminderSettingsService.Describe(p)}"));
        var card = new ContainerBuilder().WithTextDisplay(
            $"### Reminders · {scope}\n{current}\n\n**For groups**\n{groups}{single}"
            + (string.IsNullOrWhiteSpace(notice) ? "" : $"\n\n{notice}")
            + (ev is null ? "\n-# Reminders for one person set here are sent for every event. Open Manage on an event for that event only." : ""));

        var preset = new SelectMenuBuilder().WithCustomId($"{Preset}:{id}").WithPlaceholder("Use a preset…")
            .AddOption("Default", nameof(ReminderPreset.Default), Short(Opt.Default))
            .AddOption("None", nameof(ReminderPreset.None), "No automatic reminders for groups");
        if (ev is not null) preset.AddOption("Server setting", ServerSetting, "Whatever the whole server uses");
        card.WithActionRow(new ActionRowBuilder().WithSelectMenu(preset));

        var group = new SelectMenuBuilder().WithCustomId($"{Group}:{id}").WithPlaceholder("Add a reminder for a group…");
        foreach (var audience in Enum.GetValues<Audience>()) group.AddOption(ReminderRules.Who(audience), ReminderRules.Word(audience));
        card.WithActionRow(new ActionRowBuilder().WithSelectMenu(group));

        card.WithActionRow(new ActionRowBuilder().WithSelectMenu(new SelectMenuBuilder()
            .WithType(ComponentType.UserSelect).WithCustomId($"{Person}:{id}").WithMaxValues(MenuMax)
            .WithPlaceholder(ev is null ? "Add a reminder for people…" : "Ping or remind people…")));

        if (rules.Count + people.Count > 0)
        {
            var remove = new SelectMenuBuilder().WithCustomId($"{Remove}:{id}").WithPlaceholder("Remove a reminder…");
            foreach (var (r, i) in rules.Select((r, i) => (r, i)).Take(MenuMax))
                remove.AddOption($"{i + 1}. {ReminderRules.Who(r.Audience)}", $"g:{i}", Short(ReminderRules.Describe(r)));
            foreach (var p in people.Take(MenuMax - remove.Options.Count))
                remove.AddOption(Short($"{name(p.UserId)} (one person)"), $"p:{p.Id}", Short(ReminderSettingsService.Describe(p)));
            card.WithActionRow(new ActionRowBuilder().WithSelectMenu(remove));
        }
        if (ev is not null)
            card.WithActionRow(new ActionRowBuilder().WithButton("Back to Manage", $"{ManagePanel.Home}:{ev.Id}", ButtonStyle.Secondary));
        return new ComponentBuilderV2().WithContainer(card).Build();
    }

    /// <summary>Group reminder, step 2: how long before the start.</summary>
    public MessageComponent GroupTime(int eventId, string who) =>
        Step($"Reminder for **{Who(who)}**: how long before the start?",
            Times($"{GroupWhen}:{eventId}:{who}", Opt.MenuTimes, now: eventId != 0), eventId);

    /// <summary>Group reminder, step 3: where, and whether it repeats.</summary>
    public MessageComponent GroupPlace(int eventId, string who, string when)
    {
        var menu = new SelectMenuBuilder().WithCustomId($"{GroupWhere}:{eventId}:{who}:{when}").WithPlaceholder("Where?")
            .AddOption("Channel", "channel", "Once, in the event's channel");
        foreach (var repeat in Repeats)
            menu.AddOption($"Channel, repeating every {repeat}", $"every {repeat} channel", $"{when} before, then every {repeat} before that");
        menu.AddOption("Channel, not if already in voice", "channel unless-voice");
        if (who != ReminderRules.Word(Audience.NoReaction))
            menu.AddOption("DM", "dm", "A private message").AddOption("DM, not if already in voice", "dm unless-voice");
        return Step($"Reminder for **{Who(who)}** {when} before: where?", menu, eventId);
    }

    /// <summary>
    /// Picked people, step 2: now, once, or until they answer. "who" is what goes into the menu ids (see <see cref="PeoplePicks"/>),
    /// "users" are the people it stands for.
    /// </summary>
    public MessageComponent PersonType(int eventId, string who, IReadOnlyList<ulong> users)
    {
        var menu = new SelectMenuBuilder().WithCustomId($"{PersonKind}:{eventId}:{who}").WithPlaceholder("What kind?");
        if (eventId != 0) menu.AddOption("Now", Now, "A ping right away");
        menu.AddOption("Once", Once, "Sent once, unless they said No")
            .AddOption("Until they answer", UntilAnswered, "Stops as soon as they click Yes or No");
        return Step($"Reminder for {People(users)}: what kind?", menu, eventId);
    }

    /// <summary>Picked people, step 3: how long before the start.</summary>
    public MessageComponent PersonTime(int eventId, string who, IReadOnlyList<ulong> users, string kind) =>
        Step($"Reminder for {People(users)}: how long before the start?", Times($"{PersonWhen}:{eventId}:{who}:{kind}", Opt.MenuTimes), eventId);

    /// <summary>Picked people, step 4: where, and for reminders that wait for an answer, whether it repeats.</summary>
    public MessageComponent PersonPlace(int eventId, string who, IReadOnlyList<ulong> users, string kind, string when)
    {
        var several = users.Count > 1;
        var menu = new SelectMenuBuilder().WithCustomId($"{PersonWhere}:{eventId}:{who}:{kind}:{when}").WithPlaceholder("Where?")
            .AddOption("DM", "dm", several ? "A private message to each of them" : "A private message")
            .AddOption("Channel", "channel", several && kind == Now ? "One ping in the event's channel for all of them" : "A ping in the event's channel");
        if (kind == UntilAnswered)
            foreach (var repeat in Repeats)
                menu.AddOption($"DM, repeating every {repeat}", $"dm {repeat}").AddOption($"Channel, repeating every {repeat}", $"channel {repeat}");
        return Step($"Reminder for {People(users)} {(when == Now ? "right now" : $"{when} before")}: where?", menu, eventId);
    }

    /// <summary>Mentions, with how many people when there are several.</summary>
    public static string People(IReadOnlyList<ulong> users) =>
        (users.Count == 1 ? "" : $"{users.Count} people: ") + string.Join(", ", users.Select(u => $"<@{u}>"));

    private static MessageComponent Step(string text, SelectMenuBuilder menu, int eventId) =>
        new ComponentBuilderV2().WithContainer(new ContainerBuilder()
            .WithTextDisplay(text)
            .WithActionRow(new ActionRowBuilder().WithSelectMenu(menu))
            .WithActionRow(new ActionRowBuilder().WithButton("Back", $"{Home}:{eventId}", ButtonStyle.Secondary))).Build();

    private IEnumerable<string> Repeats => Opt.MenuRepeats.Where(t => ReminderRules.ParseTime(t) is not null).Distinct();

    private static SelectMenuBuilder Times(string customId, IEnumerable<string> times, bool now = false)
    {
        var menu = new SelectMenuBuilder().WithCustomId(customId).WithPlaceholder("How long before?");
        if (now) menu.AddOption("Now", Now, "A ping right away, in the event's channel");
        foreach (var time in times.Where(t => ReminderRules.ParseTime(t) is not null).Distinct().Take(now ? MenuMax - 1 : MenuMax)) menu.AddOption($"{time} before", time);
        return menu;
    }

    private static string Who(string word) => ReminderRules.Who(word switch
    {
        "noreaction" => Audience.NoReaction,
        "going" => Audience.Going,
        _ => Audience.Yes
    });

    private static string Short(string text) => text.Length <= 100 ? text : text[..97] + "...";
}
