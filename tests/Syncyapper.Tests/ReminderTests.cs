using Discord;
using Syncyapper.Data;
using Syncyapper.Services;

namespace Syncyapper.Tests;

public sealed class FakeNotifier : INotifier
{
    public List<(ulong User, string Text)> Dms { get; } = [];
    public List<(ulong Channel, Ping Ping, bool HasButton)> Posts { get; } = [];
    public List<ulong> Deleted { get; } = [];
    public HashSet<ulong> ClosedDms { get; } = [];
    public HashSet<ulong> Voice { get; } = [];
    public HashSet<ulong> LeftServer { get; } = [];
    public bool PostingFails { get; set; }
    public EditResult Edit { get; set; } = EditResult.Done;
    public List<(ulong Message, PostStyle Style, string Description)> Edits { get; } = [];
    private ulong _next = 1000;

    public Task<bool> DmAsync(ulong userId, string text)
    {
        if (ClosedDms.Contains(userId)) return Task.FromResult(false);
        Dms.Add((userId, text));
        return Task.FromResult(true);
    }

    public Task<IReadOnlyList<ulong>> PostAsync(ulong channelId, IReadOnlyList<Ping> pings, MessageComponent? components = null)
    {
        if (PostingFails) throw new InvalidOperationException("no access");
        Posts.AddRange(pings.Select(p => (channelId, p, components is not null)));
        return Task.FromResult<IReadOnlyList<ulong>>(pings.Select(_ => _next++).ToList());
    }

    /// <summary>Discord refuses V2 content.</summary>
    public bool NoV2 { get; set; }
    public List<(ulong Channel, ulong Message, PostStyle Style, string Text)> Sent { get; } = [];

    public Task<(EditResult Result, ulong MessageId)> SendPostAsync(ulong channelId, PostContent content)
    {
        var result = NoV2 && content.IsV2 ? EditResult.Invalid : Edit;
        if (result != EditResult.Done) return Task.FromResult((result, 0ul));
        Sent.Add((channelId, _next, content.IsV2 ? PostStyle.V2 : PostStyle.V1, TextOf(content)));
        return Task.FromResult((result, _next++));
    }

    public Task<EditResult> EditPostAsync(ulong channelId, ulong messageId, PostContent content)
    {
        var result = NoV2 && content.IsV2 ? EditResult.Invalid : Edit;
        if (result == EditResult.Done) Edits.Add((messageId, content.IsV2 ? PostStyle.V2 : PostStyle.V1, TextOf(content)));
        return Task.FromResult(result);
    }

    public static string TextOf(PostContent content) => content.Embed is { } e
        ? $"{e.Title}\n{e.Description}\n" + string.Join("\n", e.Fields.Select(f => $"{f.Name}\n{f.Value}"))
        : string.Join("\n", content.Components.Components.OfType<ContainerComponent>().SelectMany(c => c.Components).OfType<TextDisplayComponent>().Select(d => d.Content));

    public Task DeleteAsync(ulong channelId, ulong messageId)
    {
        Deleted.Add(messageId);
        return Task.CompletedTask;
    }

    public IReadOnlySet<ulong> InVoice(ulong guildId, ulong channelId) => Voice;
    public bool IsInServer(ulong guildId, ulong userId) => !LeftServer.Contains(userId);

    public HashSet<ulong> NotServed { get; } = [];
    public bool Serves(ulong guildId) => !NotServed.Contains(guildId);

    public void Clear()
    {
        Dms.Clear();
        Posts.Clear();
        Deleted.Clear();
    }
}

public sealed class ReminderTests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly FakeNotifier _n = new();
    private const ulong Lead = 1, Alice = 2, Bob = 3, Carl = 4, OtherLead = 5, LeadRole = 10, Channel = 9, LogChannel = 8, VoiceChannel = 7;
    private int _id;

    private DateTime Start { get; set; }

    private async Task Setup(double daysAhead = 5)
    {
        Start = _t.Clock.Now.UtcDateTime.AddDays(daysAhead);
        _id = await NewEvent(daysAhead);
        foreach (var (user, name) in new[] { (Alice, "Alice"), (Bob, "Bob"), (Carl, "Carl") })
            await _t.Members().RegisterAsync(TestDb.Guild, user, new ProfileInput(name, "Cleric", null, null));
    }

    private async Task<int> NewEvent(double daysAhead)
    {
        var unix = _t.Clock.Now.AddDays(daysAhead).ToUnixTimeSeconds();
        var ev = (await _t.EventsSvc().CreateAsync(TestDb.Guild, Lead, "Ludra", $"<t:{unix}>", null, Channel, VoiceChannel)).Value!;
        await _t.EventsSvc().SetPostAsync(ev.Id, ev.ChannelId, 55, PostStyle.V1);
        return ev.Id;
    }

    private Task Yes(ulong user) => _t.EventsSvc().RespondAsync(TestDb.Guild, _id, user, SignupStatus.SignedUp);
    private Task No(ulong user) => _t.EventsSvc().RespondAsync(TestDb.Guild, _id, user, SignupStatus.Declined);
    private Task Place(ulong user, int party, int slot) => _t.Parties().AssignAsync(TestDb.Guild, _id, Lead, user, party, slot);
    private Task Settle(bool settled = true) => _t.Parties().SettleAsync(TestDb.Guild, _id, Lead, settled);
    private void At(TimeSpan beforeStart) => _t.Clock.Now = new DateTimeOffset(Start - beforeStart, TimeSpan.Zero);
    private void Wait(double minutes) => _t.Clock.Now = _t.Clock.Now.AddMinutes(minutes);
    private Task Run() => _t.Reminders(_n).RunAsync();
    private static TimeSpan Days(double d) => TimeSpan.FromDays(d);
    private static TimeSpan Minutes(double m) => TimeSpan.FromMinutes(m);

    private async Task RunAt(TimeSpan beforeStart)
    {
        At(beforeStart);
        await Run();
    }

    private async Task NoLeadPings()
    {
        await Settle();
        await Run();
        _n.Clear();
    }

    private ulong[] Pinged => _n.Posts.SelectMany(p => p.Ping.Users).Order().ToArray();

    [Fact]
    public async Task Three_days_before_yes_and_no_reaction_share_one_message_and_no_is_left_alone()
    {
        await Setup();
        await Yes(Alice);
        await No(Bob);
        await NoLeadPings();

        await RunAt(Days(3));

        var post = Assert.Single(_n.Posts);
        Assert.Equal(Channel, post.Channel);
        Assert.Equal([Alice, Carl], Pinged);
        Assert.Empty(_n.Dms);
    }

    [Fact]
    public async Task A_reminder_is_sent_once()
    {
        await Setup();
        await Yes(Alice);
        await NoLeadPings();

        await RunAt(Days(3));
        Wait(1);
        await Run();

        Assert.Single(_n.Posts);
    }

    [Fact]
    public async Task A_sent_reminder_does_not_hold_back_the_next_one()
    {
        await Setup();
        await Yes(Alice);
        await NoLeadPings();
        await _t.ReminderSettings().SetAsync(TestDb.Guild, Lead, null, ReminderPreset.Custom, "yes 300m channel; yes 295m channel");

        await RunAt(Minutes(300));
        await RunAt(Minutes(295));

        Assert.Equal(2, _n.Posts.Count);
    }

    [Fact]
    public async Task A_failed_reminder_is_not_repeated_over_and_over()
    {
        await Setup();
        await Yes(Alice);
        await NoLeadPings();
        _n.PostingFails = true;
        await RunAt(Days(3));

        _n.PostingFails = false;
        Wait(1);
        await Run();

        Assert.Empty(_n.Posts);
    }

    [Fact]
    public async Task One_broken_event_does_not_stop_the_others()
    {
        await Setup();
        await Yes(Alice);
        await NoLeadPings();
        var second = await NewEvent(5);
        _n.PostingFails = true;
        At(Days(3));
        await Run();
        Assert.Equal(2, _t.Db.SentReminders.Select(s => s.EventId).Distinct().Count());
        Assert.Contains(_t.Db.SentReminders.ToList(), s => s.EventId == second);
    }

    [Fact]
    public async Task Reminders_missed_while_the_bot_was_off_are_skipped()
    {
        await Setup();
        await Yes(Alice);
        await NoLeadPings();

        await RunAt(Days(3) - Minutes(60));

        Assert.Empty(_n.Posts);
    }

    [Fact]
    public async Task Event_created_less_than_three_days_ahead_skips_that_reminder()
    {
        await Setup(daysAhead: 2.999);
        await Yes(Alice);
        await Settle();
        await Run();

        Assert.Empty(_n.Posts);
    }

    [Fact]
    public async Task Fresh_event_does_not_ping_the_channel_but_still_sends_the_last_dm()
    {
        await Setup(daysAhead: 5 + 0.5 / 24);
        await RunAt(Days(5));
        Assert.Empty(_n.Posts);

        await Setup(daysAhead: 0.5 / 24);
        await Yes(Alice);
        _t.Reminder.LeadPingAfterMinutes = 999999;
        await RunAt(Minutes(10));
        Assert.Contains(_n.Dms, d => d.User == Alice);
    }

    [Fact]
    public async Task New_reminder_replaces_the_previous_one()
    {
        await Setup();
        await Yes(Alice);
        await NoLeadPings();
        await RunAt(Days(3));
        Assert.Empty(_n.Deleted);

        await RunAt(Days(1));

        Assert.Equal([1000ul], _n.Deleted);
    }

    [Fact]
    public async Task People_who_unregistered_or_left_the_server_are_not_pinged()
    {
        await Setup();
        await _t.Members().UnregisterAsync(TestDb.Guild, Bob);
        _n.LeftServer.Add(Carl);

        await RunAt(Days(3));

        Assert.Equal([Alice], Pinged);
    }

    [Fact]
    public async Task Members_of_another_server_are_not_pinged()
    {
        await Setup();
        await _t.Members().RegisterAsync(TestDb.OtherGuild, 99, new ProfileInput("Other", "Cleric", null, null));

        await RunAt(Days(3));

        Assert.Equal([Alice, Bob, Carl], Pinged);
    }

    [Fact]
    public async Task Closed_sign_ups_stop_no_reaction_pings_but_not_reminders()
    {
        await Setup();
        await Yes(Alice);
        await NoLeadPings();
        await _t.EventsSvc().CloseAsync(TestDb.Guild, _id, Lead);

        await RunAt(Days(1));

        Assert.Equal([Alice], Pinged);
    }

    [Fact]
    public async Task Cancelled_event_pings_nobody()
    {
        await Setup();
        await Yes(Alice);
        await _t.EventsSvc().CancelAsync(TestDb.Guild, _id, Lead);

        await RunAt(Days(1));
        await RunAt(Minutes(10));

        Assert.Empty(_n.Posts);
        Assert.Empty(_n.Dms);
    }

    [Fact]
    public async Task Servers_the_bot_is_not_in_are_left_alone()
    {
        await Setup();
        await Yes(Alice);
        _n.NotServed.Add(TestDb.Guild);

        await RunAt(Days(1));
        await RunAt(Minutes(10));

        Assert.Empty(_n.Posts);
        Assert.Empty(_n.Dms);
    }

    [Fact]
    public async Task Event_without_a_post_pings_nobody()
    {
        await Setup();
        var ev = (await _t.EventsSvc().GetAsync(TestDb.Guild, _id))!;
        await _t.EventsSvc().SetPostAsync(ev.Id, ev.ChannelId, 0, PostStyle.V1);

        await RunAt(Days(1));

        Assert.Empty(_n.Posts);
    }

    [Fact]
    public async Task Ten_minutes_before_settled_parties_get_a_dm_unless_already_in_voice()
    {
        await Setup();
        await Yes(Alice);
        await Yes(Bob);
        await Yes(Carl);
        await Place(Alice, 0, 0);
        await Place(Bob, 0, 1);
        await NoLeadPings();
        _n.Voice.Add(Bob);

        await RunAt(Minutes(10));

        Assert.Equal([Alice], _n.Dms.Select(d => d.User));
    }

    [Fact]
    public async Task Ten_minutes_before_unsettled_everyone_who_said_yes_and_the_lead_get_a_dm()
    {
        await Setup();
        _t.Reminder.LeadPingAfterMinutes = 999999;
        await Yes(Alice);
        await Yes(Bob);
        await No(Carl);
        await Place(Alice, 0, 0);

        await RunAt(Minutes(10));

        Assert.Equal([Lead, Alice, Bob], _n.Dms.Select(d => d.User).Order());
    }

    [Fact]
    public async Task Someone_with_closed_dms_is_pinged_on_the_server_instead()
    {
        await Setup();
        await Yes(Alice);
        await Yes(Bob);
        await Place(Alice, 0, 0);
        await Place(Bob, 0, 1);
        await NoLeadPings();
        _n.ClosedDms.Add(Bob);

        await RunAt(Minutes(10));

        Assert.Equal([Alice], _n.Dms.Select(d => d.User));
        Assert.Equal([Bob], Pinged);
        Assert.Equal(Channel, _n.Posts.Single().Channel);
    }

    [Fact]
    public async Task Party_dm_waits_until_parties_are_settled()
    {
        await Setup();
        await Yes(Alice);
        await Yes(Bob);
        await Place(Alice, 0, 0);
        await Place(Bob, 0, 4);
        Wait(30);
        await Run();
        Assert.Empty(_n.Dms);

        await Settle();
        await Run();
        await Run();

        Assert.Equal([Alice, Bob], _n.Dms.Select(d => d.User).Order());
        var text = _n.Dms.Single(d => d.User == Alice).Text;
        Assert.Contains("P1", text);
        Assert.Contains("Tank", text);
        Assert.Contains("Bob", text);
    }

    [Fact]
    public async Task Moves_after_settling_are_sent_once_things_calm_down()
    {
        await Setup();
        await Yes(Alice);
        await Place(Alice, 0, 0);
        await NoLeadPings();

        await Place(Alice, 0, 1);
        await Run();
        Wait(1);
        await Place(Alice, 0, 2);
        Wait(1.5);
        await Run();
        Assert.Empty(_n.Dms);

        Wait(1);
        await Run();
        Assert.Contains("DPS", Assert.Single(_n.Dms).Text);
    }

    [Fact]
    public async Task Moving_back_to_the_same_slot_tells_nobody()
    {
        await Setup();
        await Yes(Alice);
        await Place(Alice, 0, 0);
        await NoLeadPings();

        await Place(Alice, 0, 1);
        await Place(Alice, 0, 0);
        Wait(5);
        await Run();

        Assert.Empty(_n.Dms);
    }

    [Fact]
    public async Task Person_taken_out_of_a_party_is_told_but_not_after_answering_no()
    {
        await Setup();
        await Yes(Alice);
        await Yes(Bob);
        await Place(Alice, 0, 0);
        await Place(Bob, 0, 1);
        await NoLeadPings();

        await _t.Parties().UnassignAsync(TestDb.Guild, _id, Lead, Alice);
        await No(Bob);
        Wait(5);
        await Run();

        Assert.Equal([Alice], _n.Dms.Select(d => d.User));
    }

    [Fact]
    public async Task Event_lead_is_asked_to_place_people_after_a_while()
    {
        await Setup(daysAhead: 20);
        await Yes(Alice);
        Wait(59);
        await Run();
        Assert.Empty(_n.Dms);

        Wait(2);
        await Run();
        await Run();

        Assert.Equal([Lead], _n.Dms.Select(d => d.User));
    }

    [Fact]
    public async Task Lead_is_not_asked_when_everyone_is_placed_or_parties_are_settled()
    {
        await Setup(daysAhead: 20);
        await Yes(Alice);
        await Place(Alice, 0, 0);
        Wait(120);
        await Run();
        await Yes(Bob);
        await Settle();
        Wait(120);
        await Run();

        Assert.DoesNotContain(_n.Dms, d => d.User == Lead);
    }

    [Fact]
    public async Task Someone_new_after_settling_makes_the_lead_asked_again()
    {
        await Setup(daysAhead: 20);
        await Settle();
        Wait(1);
        await Yes(Alice);
        Wait(61);
        await Run();

        Assert.Equal([Lead], _n.Dms.Select(d => d.User));
    }

    [Fact]
    public async Task By_default_only_the_events_own_lead_is_ever_pinged()
    {
        await Setup(daysAhead: 20);
        await _t.Settings().UpdateAsync(TestDb.Guild, Lead, new SetupInput(AddLeadRole: LeadRole, LogChannel: LogChannel));
        await Yes(Alice);
        Wait(61);
        for (var day = 0; day < 8; day++)
        {
            await Run();
            Wait(24 * 60 + 1);
        }

        Assert.Equal([Lead, Lead], _n.Dms.Select(d => d.User));
        Assert.DoesNotContain(_n.Posts, p => p.Ping.Roles.Length > 0);
    }

    [Fact]
    public async Task Silent_lead_is_followed_by_the_lead_role_with_a_take_over_button_and_then_it_stops()
    {
        _t.Reminder.LeadRolePings = 2;
        await Setup(daysAhead: 20);
        await _t.Settings().UpdateAsync(TestDb.Guild, Lead, new SetupInput(AddLeadRole: LeadRole, LogChannel: LogChannel));
        await Yes(Alice);
        Wait(61);
        for (var day = 0; day < 8; day++)
        {
            await Run();
            Wait(24 * 60 + 1);
        }

        Assert.Equal([Lead, Lead], _n.Dms.Select(d => d.User));
        var leadPosts = _n.Posts.Where(p => p.Ping.Roles.Length > 0).ToList();
        Assert.Equal(2, leadPosts.Count);
        Assert.All(leadPosts, p => Assert.Equal((LogChannel, true), (p.Channel, p.HasButton)));
        Assert.All(leadPosts, p => Assert.Equal([LeadRole], p.Ping.Roles));
    }

    [Fact]
    public async Task Lead_working_on_parties_starts_the_chain_over()
    {
        _t.Reminder.LeadRolePings = 2;
        await Setup(daysAhead: 20);
        await _t.Settings().UpdateAsync(TestDb.Guild, Lead, new SetupInput(AddLeadRole: LeadRole));
        await Yes(Alice);
        await Yes(Bob);
        Wait(61);
        await Run();
        Wait(24 * 60 + 1);
        await Run();
        Wait(1);
        await Place(Alice, 0, 0);
        _n.Clear();
        Wait(24 * 60 + 1);
        await Run();

        Assert.Equal([Lead], _n.Dms.Select(d => d.User));
        Assert.DoesNotContain(_n.Posts, p => p.Ping.Roles.Length > 0);
    }

    [Fact]
    public async Task Taking_over_moves_lead_pings_to_the_new_lead()
    {
        await Setup(daysAhead: 20);
        await Yes(Alice);
        Wait(61);
        await Run();
        _n.Clear();

        var r = await _t.EventsSvc().TakeOverAsync(TestDb.Guild, _id, OtherLead);
        Assert.True(r.Ok, r.Error);
        Assert.Equal(OtherLead, r.Value!.LeadUserId);
        Assert.False((await _t.EventsSvc().TakeOverAsync(TestDb.Guild, _id, OtherLead)).Ok);
        Assert.False((await _t.EventsSvc().TakeOverAsync(TestDb.OtherGuild, _id, Lead)).Ok);
        await Run();
        Assert.Empty(_n.Dms);

        Wait(24 * 60 + 1);
        await Run();
        Assert.Equal([OtherLead], _n.Dms.Select(d => d.User));
    }

    [Fact]
    public async Task None_preset_sends_nothing_automatic_and_an_event_can_override_the_server()
    {
        await Setup();
        await Yes(Alice);
        Assert.True((await _t.ReminderSettings().SetAsync(TestDb.Guild, Lead, null, ReminderPreset.None, null)).Ok);
        await RunAt(Days(3));
        Assert.Empty(_n.Posts);
        Assert.Empty(_n.Dms);

        Assert.True((await _t.ReminderSettings().SetAsync(TestDb.Guild, Lead, _id, ReminderPreset.Default, null)).Ok);
        await RunAt(Days(1));
        Assert.Equal([Alice, Bob, Carl], Pinged);
    }

    [Fact]
    public async Task Custom_preset_uses_the_leads_own_times()
    {
        await Setup();
        await Yes(Alice);
        await NoLeadPings();
        Assert.True((await _t.ReminderSettings().SetAsync(TestDb.Guild, Lead, null, ReminderPreset.Custom, "yes 5h channel")).Ok);

        await RunAt(Days(3));
        Assert.Empty(_n.Posts);
        await RunAt(TimeSpan.FromHours(5));
        Assert.Equal([Alice], Pinged);
    }

    [Fact]
    public async Task Bad_or_missing_custom_times_and_foreign_events_are_rejected()
    {
        await Setup();
        var s = _t.ReminderSettings();

        Assert.False((await s.SetAsync(TestDb.Guild, Lead, null, ReminderPreset.Custom, "whenever")).Ok);
        Assert.False((await s.SetAsync(TestDb.Guild, Lead, null, ReminderPreset.Custom, null)).Ok);
        Assert.False((await s.SetAsync(TestDb.OtherGuild, Lead, _id, ReminderPreset.None, null)).Ok);
    }

    [Theory]
    [InlineData(PingWho.Yes, new ulong[] { Alice, Bob })]
    [InlineData(PingWho.NoReaction, new ulong[] { Carl })]
    [InlineData(PingWho.InParty, new ulong[] { Alice })]
    [InlineData(PingWho.WithoutParty, new ulong[] { Bob })]
    public async Task Lead_can_ping_a_group_by_hand(PingWho who, ulong[] expected)
    {
        await Setup();
        await Yes(Alice);
        await Yes(Bob);
        await Place(Alice, 0, 0);

        var r = await _t.Reminders(_n).PingAsync(TestDb.Guild, _id, Lead, who, "Bring food");

        Assert.True(r.Ok, r.Error);
        Assert.Equal(expected, Pinged);
        Assert.Contains("Bring food", _n.Posts.Single().Ping.Text);
    }

    [Fact]
    public async Task Leads_can_ping_any_time_but_a_double_click_does_not_ping_the_same_group_twice()
    {
        await Setup();
        await Yes(Alice);
        Task<Result<int>> Ping(PingWho who) => _t.Reminders(_n).PingAsync(TestDb.Guild, _id, Lead, who, null);

        Assert.True((await Ping(PingWho.NoReaction)).Ok);
        Wait(29 / 60.0);
        var twice = await Ping(PingWho.NoReaction);
        Assert.False(twice.Ok);
        Assert.Contains("just pinged", twice.Error);
        Assert.True((await Ping(PingWho.Yes)).Ok);
        Assert.True((await Ping(PingWho.NoReaction)).Ok);
        Wait(0.5);
        Assert.True((await Ping(PingWho.NoReaction)).Ok);

        Assert.Equal(4, _n.Posts.Count);
        Assert.Equal([1000ul, 1002ul], _n.Deleted);
    }

    [Fact]
    public async Task Manual_ping_with_nobody_to_ping_or_wrong_server_fails()
    {
        await Setup();
        Assert.False((await _t.Reminders(_n).PingAsync(TestDb.Guild, _id, Lead, PingWho.InParty, null)).Ok);
        Assert.False((await _t.Reminders(_n).PingAsync(TestDb.OtherGuild, _id, Lead, PingWho.NoReaction, null)).Ok);
        Assert.Empty(_n.Posts);
    }

    [Fact]
    public async Task Big_groups_are_split_to_fit_discord_and_everyone_is_pinged()
    {
        await Setup();
        const ulong realistic = 1234567890123456000;
        for (ulong u = 0; u < 200; u++)
            await _t.Members().RegisterAsync(TestDb.Guild, realistic + u, new ProfileInput($"C{u}", "Cleric", null, null));

        await RunAt(Days(3));

        Assert.All(_n.Posts, p => Assert.True(p.Ping.Text.Length <= 2000 && p.Ping.Users.Length <= 100));
        Assert.Equal(203, Pinged.Distinct().Count());
        Assert.All(_n.Posts, p => Assert.All(p.Ping.Users, u => Assert.Contains($"<@{u}>", p.Ping.Text)));
    }

    public void Dispose() => _t.Dispose();
}
