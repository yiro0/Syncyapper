using Discord;
using Discord.Interactions;
using Syncyapper.Data;
using Syncyapper.Preconditions;
using Syncyapper.Services;

namespace Syncyapper.Modules;

public sealed class PingForm : IModal
{
    public string Title => "Ping";

    [InputLabel("Message (optional)")]
    [ModalTextInput("message", TextInputStyle.Paragraph)]
    [RequiredInput(false)]
    public string? Message { get; set; }
}

public sealed class RescheduleForm : IModal
{
    public string Title => "Reschedule";

    [InputLabel("New time", "Discord timestamp, unix seconds, or text like 2026-12-01 20:00")]
    [ModalTextInput("time")]
    public string Time { get; set; } = "";
}

/// <summary>The Manage button on an event post and the private panels behind it.</summary>
[RequireContext(ContextType.Guild)]
[RequireMember]
public sealed class ManageModule(EventService events, PartyService parties, MemberService members, ReminderService reminders,
    GuildSettingsService settings, EventBoard board, EventPosts posts, ManagePanel panel) : BotModule
{
    [ComponentInteraction(ManagePanel.Open + ":*", ignoreGroupNames: true)]
    public async Task Open(int eventId)
    {
        if (await parties.GetEventAsync(GuildId, eventId) is not { } ev)
        {
            await FollowupAsync("Event not found.", ephemeral: true);
            return;
        }
        var lead = Context.User is IGuildUser user && await settings.HasAccessAsync(GuildId, user.RoleIds, RoleKind.Lead);
        await FollowupAsync(components: lead ? panel.Lead(ev) : await MemberPanelAsync(ev), ephemeral: true, flags: MessageFlags.ComponentsV2);
    }

    [ComponentInteraction(ManagePanel.Home + ":*", ignoreGroupNames: true)]
    [RequireLead]
    public Task Home(int eventId) => ShowLeadAsync(eventId);

    [ComponentInteraction(ManagePanel.PartyView + ":*:*", ignoreGroupNames: true)]
    [RequireLead]
    public Task Party(int eventId, int party) => ShowPartyAsync(eventId, party);

    [ComponentInteraction(ManagePanel.Slot + ":*:*:*", ignoreGroupNames: true)]
    [RequireLead]
    public async Task Slot(int eventId, int party, int slot, string[] picked)
    {
        string notice;
        if (picked[0] == ManagePanel.Empty)
        {
            var ev = await parties.GetEventAsync(GuildId, eventId);
            var occupant = ev?.Signups.FirstOrDefault(s => s.PartyIndex == party && s.SlotIndex == slot);
            if (occupant is null)
            {
                await ShowPartyAsync(eventId, party, "That slot is already empty.");
                return;
            }
            var result = await parties.UnassignAsync(GuildId, eventId, Context.User.Id, occupant.Member.DiscordUserId);
            notice = result.Ok ? $"<@{occupant.Member.DiscordUserId}> taken out of {parties.SlotName(party, slot)}." + Outdated(await posts.RefreshAsync(result.Value!)) : result.Error!;
        }
        else
        {
            var result = await parties.AssignAsync(GuildId, eventId, Context.User.Id, ulong.Parse(picked[0]), party, slot);
            notice = result.Ok ? $"<@{picked[0]}> → **{parties.SlotName(party, slot)}**" + Outdated(await posts.RefreshAsync(result.Value!.Event)) : result.Error!;
        }
        await ShowPartyAsync(eventId, party, notice);
    }

    [ComponentInteraction(ManagePanel.ClearParty + ":*:*", ignoreGroupNames: true)]
    [RequireLead]
    public async Task ClearParty(int eventId, int party)
    {
        var result = await parties.ClearAsync(GuildId, eventId, Context.User.Id, party);
        await ShowPartyAsync(eventId, party, result.Ok ? "Party cleared." + Outdated(await posts.RefreshAsync(result.Value!)) : result.Error);
    }

    [ComponentInteraction(ManagePanel.Toggle + ":*:*", ignoreGroupNames: true)]
    [RequireLead]
    public Task Toggle(int eventId, int options) => ShowLeadAsync(eventId, null, options);

    [ComponentInteraction(ManagePanel.TakeOut + ":*:*", ignoreGroupNames: true)]
    [RequireLead]
    public async Task TakeOut(int eventId, int options, string[] picked)
    {
        var lines = new List<string>();
        SanctuaryEvent? ev = null;
        foreach (var id in picked.Select(ulong.Parse))
        {
            var result = await parties.UnassignAsync(GuildId, eventId, Context.User.Id, id);
            if (!result.Ok)
            {
                lines.Add($"<@{id}>: {result.Error}");
                continue;
            }
            ev = result.Value!;
            lines.Add($"<@{id}> is out of their party and still signed up.");
        }
        await ShowLeadAsync(eventId, string.Join("\n", lines) + (ev is null ? "" : Outdated(await posts.RefreshAsync(ev))), options);
    }

    [ComponentInteraction(ManagePanel.Who + ":*:*", ignoreGroupNames: true)]
    [RequireLead]
    public async Task Who(int eventId, int options, string[] picked)
    {
        var userId = ulong.Parse(picked[0]);
        var characters = await members.CharactersAsync(GuildId, userId);
        if (characters.Count < 2) await ShowLeadAsync(eventId, $"<@{userId}> has only one character.", options);
        else await ShowLeadAsync(eventId, null, options, [(userId, characters)]);
    }

    [ComponentInteraction(ManagePanel.CharacterFor + ":*:*:*", ignoreGroupNames: true)]
    [RequireLead]
    public async Task CharacterFor(int eventId, ulong userId, int options, string[] picked)
    {
        var result = await events.SetCharacterAsync(GuildId, eventId, Context.User.Id, userId, int.Parse(picked[0]));
        await ShowLeadAsync(eventId, result.Ok
            ? $"<@{userId}> brings **{result.Value!.Signups.First(s => s.Member.DiscordUserId == userId).Character.FullName}**." + Outdated(await posts.RefreshAsync(result.Value!))
            : result.Error, options);
    }

    [ComponentInteraction(ManagePanel.Add + ":*:*", ignoreGroupNames: true)]
    [RequireLead]
    public async Task Add(int eventId, int options, IUser[] picked)
    {
        var lines = new List<string>();
        var pick = new List<(ulong, IReadOnlyList<Character>)>();
        SanctuaryEvent? ev = null;
        foreach (var user in picked)
        {
            var result = await events.AddAsync(GuildId, eventId, Context.User.Id, user.Id, null, ManagePanel.Has(options, ManagePanel.EvenIfNo));
            if (!result.Ok)
            {
                lines.Add($"{user.Mention}: {result.Error}");
                continue;
            }
            ev = result.Value!;
            var note = ev.Status == EventStatus.Open ? "Can't make it? Click No on the event." : "Can't make it? Tell a Lead.";
            if (ManagePanel.Has(options, ManagePanel.TellThem) && user.Id != Context.User.Id) await reminders.TellAsync(ev, user.Id, $"{Context.User.Mention} signed you up. {note}");
            lines.Add($"{user.Mention} signed up.");
            var characters = await members.CharactersAsync(GuildId, user.Id);
            if (characters.Count > 1) pick.Add((user.Id, characters));
        }
        if (pick.Count > 0)
            lines.Add(pick.Count > ManagePanel.CharacterMenusMax
                ? $"-# They're signed up with their default characters. Pick others below, or with **Change someone's character** for the rest."
                : "-# They're signed up with their default characters. Pick another one below if needed.");
        if (lines.Any(l => l.Contains("answered **No**")) && !ManagePanel.Has(options, ManagePanel.EvenIfNo))
            lines.Add("-# Someone who answered No can be signed up with **Also if they said No** turned on.");
        await ShowLeadAsync(eventId, string.Join("\n", lines) + (ev is null ? "" : Outdated(await posts.RefreshAsync(ev))), options, pick);
    }

    [ComponentInteraction(ManagePanel.Remove + ":*:*", ignoreGroupNames: true)]
    [RequireLead]
    public async Task Remove(int eventId, int options, string[] picked)
    {
        var lines = new List<string>();
        SanctuaryEvent? ev = null;
        foreach (var id in picked.Select(ulong.Parse))
        {
            var result = await events.RemoveAsync(GuildId, eventId, Context.User.Id, id);
            if (!result.Ok)
            {
                lines.Add($"<@{id}>: {result.Error}");
                continue;
            }
            ev = result.Value!;
            if (ManagePanel.Has(options, ManagePanel.TellThem) && id != Context.User.Id) await reminders.TellAsync(ev, id, $"{Context.User.Mention} took you off this event.");
            lines.Add($"<@{id}> taken off.");
        }
        await ShowLeadAsync(eventId, string.Join("\n", lines) + (ev is null ? "" : Outdated(await posts.RefreshAsync(ev))), options);
    }

    [ComponentInteraction(ManagePanel.Ping + ":*", ignoreGroupNames: true)]
    [RequireLead]
    [NoDefer]
    public Task Ping(int eventId, string[] picked) => RespondWithModalAsync<PingForm>($"{ManagePanel.PingForm}:{eventId}:{picked[0]}",
        modifyModal: m => m.WithTitle($"Ping: {ManagePanel.PingGroups.First(g => g.Who.ToString() == picked[0]).Label}"));

    [ModalInteraction(ManagePanel.PingForm + ":*:*", ignoreGroupNames: true)]
    [RequireLead]
    public async Task PingSent(int eventId, string who, PingForm form)
    {
        var result = await reminders.PingAsync(GuildId, eventId, Context.User.Id, Enum.Parse<PingWho>(who), string.IsNullOrWhiteSpace(form.Message) ? null : form.Message);
        await FollowupAsync(result.Ok ? $"Pinged {result.Value} people." : result.Error, ephemeral: true);
    }

    [ComponentInteraction(ManagePanel.Reschedule + ":*:*", ignoreGroupNames: true)]
    [RequireLead]
    [NoDefer]
    public async Task Reschedule(int eventId, int ping)
    {
        var ev = await events.GetAsync(GuildId, eventId);
        var form = new RescheduleForm { Time = ev is null ? "" : await events.LocalTimeAsync(GuildId, ev.StartsAtUtc) };
        await RespondWithModalAsync($"{ManagePanel.RescheduleForm}:{eventId}:{ping}", form,
            modifyModal: m => m.WithTitle(ping == 1 ? "Reschedule and ping" : "Reschedule"));
    }

    [ModalInteraction(ManagePanel.RescheduleForm + ":*:*", ignoreGroupNames: true)]
    [RequireLead]
    public async Task Rescheduled(int eventId, int ping, RescheduleForm form)
    {
        var before = (await events.GetAsync(GuildId, eventId))?.StartsAtUtc;
        var result = await events.RescheduleAsync(GuildId, eventId, Context.User.Id, form.Time);
        if (!result.Ok)
        {
            await FollowupAsync(result.Error, ephemeral: true);
            return;
        }
        var ev = result.Value!;
        var moved = ev.StartsAtUtc != before;
        var updated = await posts.RefreshAsync(ev);
        if (ping == 1 && moved) await reminders.AnnounceRescheduleAsync(ev, before!.Value);
        var text = moved ? $"Event {EventBoard.Jump(ev)} moved{(ping == 1 ? " and people were pinged" : "")}." : $"Event {EventBoard.Jump(ev)} is already at that time, nothing was moved.";
        await FollowupAsync(text + Outdated(updated), ephemeral: true);
    }

    [ComponentInteraction(ManagePanel.Status + ":*", ignoreGroupNames: true)]
    [RequireLead]
    public async Task Status(int eventId)
    {
        var ev = await events.GetAsync(GuildId, eventId);
        var close = ev?.Status == EventStatus.Open;
        var result = close ? await events.CloseAsync(GuildId, eventId, Context.User.Id) : await events.ReopenAsync(GuildId, eventId, Context.User.Id);
        await ShowLeadAsync(eventId, result.Ok ? (close ? "Sign-ups closed." : "Sign-ups reopened.") + Outdated(await posts.RefreshAsync(result.Value!)) : result.Error);
    }

    [ComponentInteraction(ManagePanel.Settle + ":*", ignoreGroupNames: true)]
    [RequireLead]
    public async Task Settle(int eventId)
    {
        var ev = await parties.GetEventAsync(GuildId, eventId);
        var settle = ev?.SettledAtUtc is null;
        var result = await parties.SettleAsync(GuildId, eventId, Context.User.Id, settle);
        await ShowLeadAsync(eventId, result.Ok
            ? (settle ? "Parties settled. People will be told their spot shortly." : "Parties are open for changes again.") + Outdated(await posts.RefreshAsync(result.Value!))
            : result.Error);
    }

    [ComponentInteraction(ManagePanel.Character + ":*", ignoreGroupNames: true)]
    public async Task Character(int eventId, string[] picked)
    {
        var result = await events.SwitchCharacterAsync(GuildId, eventId, Context.User.Id, int.Parse(picked[0]));
        var notice = result.Ok ? "Character changed." + Outdated(await posts.RefreshAsync(result.Value!)) : result.Error;
        if (await parties.GetEventAsync(GuildId, eventId) is { } ev) await ReplaceAsync(await MemberPanelAsync(ev, notice));
    }

    private async Task<MessageComponent> MemberPanelAsync(SanctuaryEvent ev, string? notice = null)
    {
        var mine = ev.Signups.FirstOrDefault(s => s.Member.DiscordUserId == Context.User.Id && s.Member.IsRegistered);
        var characters = await members.CharactersAsync(GuildId, Context.User.Id);
        return panel.Member(ev, mine, characters, mine is not null && board.Waitlist(ev).Contains(mine), notice);
    }

    private async Task ShowLeadAsync(int eventId, string? notice = null, int options = 0, IReadOnlyList<(ulong, IReadOnlyList<Character>)>? pick = null)
    {
        if (await parties.GetEventAsync(GuildId, eventId) is not { } ev) await ReplaceTextAsync("Event not found.");
        else await ReplaceAsync(panel.Lead(ev, notice, options, pick));
    }

    private async Task ShowPartyAsync(int eventId, int party, string? notice = null)
    {
        var ev = await parties.GetEventAsync(GuildId, eventId);
        if (ev is null || party < 0 || party >= parties.Layout.Count) await ReplaceTextAsync("Event or party not found.");
        else await ReplaceAsync(panel.Party(ev, party, notice));
    }

    private Task ReplaceAsync(MessageComponent components) =>
        ModifyOriginalResponseAsync(m =>
        {
            m.Components = components;
            m.Flags = MessageFlags.ComponentsV2;
            m.AllowedMentions = AllowedMentions.None;
        });

    private Task ReplaceTextAsync(string text) =>
        ReplaceAsync(new ComponentBuilderV2().WithTextDisplay(text).Build());
}
