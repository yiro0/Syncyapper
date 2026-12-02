using Syncyapper.Data;
using Syncyapper.Services;

namespace Syncyapper.Tests;

public sealed class LeadEventTests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly FakeNotifier _n = new();
    private const ulong Lead = 1, Alice = 2, Bob = 3, Bot = 77, Channel = 9;

    private async Task<SanctuaryEvent> NewEvent(double hoursAhead = 240)
    {
        var ev = (await _t.EventsSvc().CreateAsync(TestDb.Guild, Lead, "Ludra", In(hoursAhead), null, Channel)).Value!;
        await _t.EventsSvc().SetPostAsync(ev.Id, ev.ChannelId, 55, PostStyle.V1);
        return ev;
    }

    private string In(double hours) => $"<t:{_t.Clock.Now.AddHours(hours).ToUnixTimeSeconds()}>";
    private void Wait(double hours) => _t.Clock.Now = _t.Clock.Now.AddHours(hours);

    private Task<Result<Character>> Register(ulong user, string name, string cls = "Cleric") =>
        _t.Members().RegisterAsync(TestDb.Guild, user, new ProfileInput(name, cls, null, null));

    private Task<Result<SanctuaryEvent>> Add(SanctuaryEvent ev, ulong user, int? character = null, bool evenIfNo = false) =>
        _t.EventsSvc().AddAsync(TestDb.Guild, ev.Id, Lead, user, character, evenIfNo);

    private Task<Result<SanctuaryEvent>> Remove(SanctuaryEvent ev, ulong user) =>
        _t.EventsSvc().RemoveAsync(TestDb.Guild, ev.Id, Lead, user);

    private Task<List<SanctuaryEvent>> CloseDue() => _t.EventsSvc().CloseDueAsync(_ => true, Bot);

    private async Task<EventStatus> Status(SanctuaryEvent ev) => (await _t.EventsSvc().GetAsync(TestDb.Guild, ev.Id))!.Status;

    [Fact]
    public async Task Leads_are_offered_open_and_closed_events_but_not_cancelled_or_old_ones()
    {
        _t.Events.ManageDaysAfterStart = 7;
        var old = await NewEvent(1);
        Wait(24 * 9);
        var recent = await NewEvent(1);
        Wait(2);
        var later = await NewEvent(48);
        var soon = await NewEvent(24);
        var cancelled = await NewEvent(30);
        await _t.EventsSvc().CloseAsync(TestDb.Guild, soon.Id, Lead);
        await _t.EventsSvc().CancelAsync(TestDb.Guild, cancelled.Id, Lead);

        var offered = (await _t.EventsSvc().ListManagedAsync(TestDb.Guild)).Select(e => e.Id);

        Assert.Equal([soon.Id, later.Id, recent.Id], offered);
        Assert.DoesNotContain(old.Id, offered);
        Assert.Empty(await _t.EventsSvc().ListManagedAsync(TestDb.OtherGuild));
    }

    [Fact]
    public async Task Only_closed_and_cancelled_events_are_offered_for_reopening()
    {
        await NewEvent();
        var closed = await NewEvent(20);
        var cancelled = await NewEvent(30);
        await _t.EventsSvc().CloseAsync(TestDb.Guild, closed.Id, Lead);
        await _t.EventsSvc().CancelAsync(TestDb.Guild, cancelled.Id, Lead);

        Assert.Equal([closed.Id, cancelled.Id], (await _t.EventsSvc().ListReopenableAsync(TestDb.Guild)).Select(e => e.Id));
    }

    [Fact]
    public async Task Lead_can_add_someone_without_an_answer_even_when_sign_ups_are_closed()
    {
        await Register(Alice, "One");
        var ev = await NewEvent();
        await _t.EventsSvc().CloseAsync(TestDb.Guild, ev.Id, Lead);

        var r = await Add(ev, Alice);

        Assert.True(r.Ok, r.Error);
        var signup = r.Value!.Signups.Single();
        Assert.Equal((SignupStatus.SignedUp, "One"), (signup.Status, signup.Character.Name));
        Assert.Contains(_t.Db.AuditEntries.ToList(), a => a.Action == "event-add" && a.ActorUserId == Lead && a.TargetUserId == Alice);
        Assert.True((await _t.Parties().AssignAsync(TestDb.Guild, ev.Id, Lead, Alice, 0, 0)).Ok);
    }

    [Fact]
    public async Task Lead_can_add_someone_with_a_chosen_character_of_theirs_only()
    {
        await Register(Alice, "One");
        var two = (await Register(Alice, "Two")).Value!;
        var bobs = (await Register(Bob, "Bobs")).Value!;
        var ev = await NewEvent();

        Assert.False((await Add(ev, Alice, bobs.Id)).Ok);
        Assert.Equal("Two", (await Add(ev, Alice, two.Id)).Value!.Signups.Single().Character.Name);
    }

    [Fact]
    public async Task Someone_who_said_no_is_added_only_on_purpose()
    {
        await Register(Alice, "One");
        var ev = await NewEvent();
        await _t.EventsSvc().RespondAsync(TestDb.Guild, ev.Id, Alice, SignupStatus.Declined);

        Assert.False((await Add(ev, Alice)).Ok);
        Assert.True((await Add(ev, Alice, evenIfNo: true)).Ok);
        Assert.Equal(SignupStatus.SignedUp, ev.Signups.Single().Status);
    }

    [Fact]
    public async Task People_who_cannot_be_added()
    {
        var ev = await NewEvent();
        Assert.False((await Add(ev, Alice)).Ok);

        await Register(Alice, "One");
        Assert.True((await Add(ev, Alice)).Ok);
        Assert.False((await Add(ev, Alice)).Ok);
        Assert.False((await Add(ev, Alice, evenIfNo: true)).Ok);
        Assert.False((await _t.EventsSvc().AddAsync(TestDb.OtherGuild, ev.Id, Lead, Alice, null, false)).Ok);

        await Register(Bob, "Two");
        await _t.Members().UnregisterAsync(TestDb.Guild, Bob);
        Assert.False((await Add(ev, Bob)).Ok);

        await Register(Bob, "Two");
        await _t.EventsSvc().CancelAsync(TestDb.Guild, ev.Id, Lead);
        Assert.False((await Add(ev, Bob)).Ok);
    }

    [Fact]
    public async Task Removed_person_counts_as_no_loses_the_slot_and_is_not_reminded()
    {
        await Register(Alice, "One");
        var ev = await NewEvent(120);
        await Add(ev, Alice);
        await _t.Parties().AssignAsync(TestDb.Guild, ev.Id, Lead, Alice, 0, 0);
        await _t.EventsSvc().CloseAsync(TestDb.Guild, ev.Id, Lead);

        var r = await Remove(ev, Alice);

        Assert.True(r.Ok, r.Error);
        var signup = r.Value!.Signups.Single();
        Assert.Equal((SignupStatus.Declined, null), (signup.Status, signup.PartyIndex));
        Assert.Contains(_t.Db.AuditEntries.ToList(), a => a.Action == "event-remove" && a.ActorUserId == Lead && a.TargetUserId == Alice);
        await _t.EventsSvc().ReopenAsync(TestDb.Guild, ev.Id, Lead);
        Wait(48);
        await _t.Reminders(_n).RunAsync();
        Assert.Empty(_n.Posts);
        Assert.Empty(_n.Dms);
    }

    [Fact]
    public async Task Only_signed_up_people_can_be_removed()
    {
        await Register(Alice, "One");
        var ev = await NewEvent();
        Assert.False((await Remove(ev, Alice)).Ok);
        await _t.EventsSvc().RespondAsync(TestDb.Guild, ev.Id, Alice, SignupStatus.Declined);
        Assert.False((await Remove(ev, Alice)).Ok);
        Assert.False((await _t.EventsSvc().RemoveAsync(TestDb.OtherGuild, ev.Id, Lead, Alice)).Ok);
    }

    [Fact]
    public async Task Telling_people_with_closed_dms_never_deletes_someone_elses_ping()
    {
        var ev = await NewEvent();
        _n.ClosedDms.UnionWith([Alice, Bob]);

        await _t.Reminders(_n).TellAsync(ev, Alice, "You were added");
        await _t.Reminders(_n).TellAsync(ev, Bob, "You were added");

        Assert.Equal([Alice, Bob], _n.Posts.SelectMany(p => p.Ping.Users));
        Assert.Empty(_n.Deleted);
    }

    [Fact]
    public async Task Rescheduling_keeps_answers_and_parties()
    {
        await Register(Alice, "One");
        var ev = await NewEvent(48);
        await _t.EventsSvc().RespondAsync(TestDb.Guild, ev.Id, Alice, SignupStatus.SignedUp);
        await _t.Parties().AssignAsync(TestDb.Guild, ev.Id, Lead, Alice, 0, 0);
        var expected = _t.Clock.Now.AddHours(96).UtcDateTime;

        var r = await _t.EventsSvc().RescheduleAsync(TestDb.Guild, ev.Id, Lead, In(96));

        Assert.True(r.Ok, r.Error);
        Assert.Equal(expected, r.Value!.StartsAtUtc, TimeSpan.FromSeconds(1));
        Assert.Equal((SignupStatus.SignedUp, 0), (r.Value.Signups.Single().Status, r.Value.Signups.Single().PartyIndex));
    }

    [Fact]
    public async Task Reminders_follow_the_new_time()
    {
        await Register(Alice, "One");
        var ev = await NewEvent(24 * 5);
        Wait(24 * 2);
        await _t.Reminders(_n).RunAsync();
        Assert.Single(_n.Posts);
        _n.Clear();

        await _t.EventsSvc().RescheduleAsync(TestDb.Guild, ev.Id, Lead, In(24 * 5));
        Wait(24 * 2);
        await _t.Reminders(_n).RunAsync();

        Assert.Single(_n.Posts);
    }

    [Fact]
    public async Task Rescheduling_to_the_past_fails()
    {
        var ev = await NewEvent(48);
        Assert.False((await _t.EventsSvc().RescheduleAsync(TestDb.Guild, ev.Id, Lead, In(-1))).Ok);
    }

    [Fact]
    public async Task Rescheduling_to_the_same_time_changes_nothing_but_lets_the_post_be_updated()
    {
        var ev = await NewEvent(48);

        var r = await _t.EventsSvc().RescheduleAsync(TestDb.Guild, ev.Id, Lead, In(48));

        Assert.True(r.Ok, r.Error);
        Assert.Equal(ev.StartsAtUtc, r.Value!.StartsAtUtc);
        Assert.DoesNotContain(_t.Db.AuditEntries.ToList(), a => a.Action == "event-reschedule");
    }

    [Fact]
    public async Task Cancelled_or_foreign_events_cannot_be_rescheduled()
    {
        var ev = await NewEvent(48);
        Assert.False((await _t.EventsSvc().RescheduleAsync(TestDb.OtherGuild, ev.Id, Lead, In(96))).Ok);
        await _t.EventsSvc().CancelAsync(TestDb.Guild, ev.Id, Lead);
        Assert.False((await _t.EventsSvc().RescheduleAsync(TestDb.Guild, ev.Id, Lead, In(96))).Ok);
    }

    [Fact]
    public async Task Reschedule_ping_reaches_yes_and_no_reaction_but_not_no()
    {
        await Register(Alice, "One");
        await Register(Bob, "Two");
        await Register(4, "Three");
        var ev = await NewEvent(48);
        await _t.EventsSvc().RespondAsync(TestDb.Guild, ev.Id, Alice, SignupStatus.SignedUp);
        await _t.EventsSvc().RespondAsync(TestDb.Guild, ev.Id, Bob, SignupStatus.Declined);

        await _t.Reminders(_n).AnnounceRescheduleAsync(ev, ev.StartsAtUtc.AddDays(-1));

        Assert.Equal([Alice, 4ul], _n.Posts.SelectMany(p => p.Ping.Users).Order());
    }

    [Theory]
    [InlineData(null, 31, EventStatus.Open)]
    [InlineData(null, 30, EventStatus.Closed)]
    [InlineData(0, 1, EventStatus.Open)]
    [InlineData(0, 0, EventStatus.Closed)]
    [InlineData(120, 121, EventStatus.Open)]
    [InlineData(120, 120, EventStatus.Closed)]
    public async Task Sign_ups_close_by_themselves_at_the_servers_time(int? setting, int minutesBefore, EventStatus expected)
    {
        _t.Events.CloseMinutesBefore = 30;
        if (setting is not null) await _t.Settings().UpdateAsync(TestDb.Guild, Lead, new SetupInput(CloseMinutes: setting));
        var ev = await NewEvent(24);
        _t.Clock.Now = new DateTimeOffset(ev.StartsAtUtc, TimeSpan.Zero).AddMinutes(-minutesBefore);

        await CloseDue();

        Assert.Equal(expected, await Status(ev));
    }

    [Fact]
    public async Task Closing_is_reported_once_and_logged_as_the_bot()
    {
        var ev = await NewEvent(24);
        Wait(23.9);

        Assert.Equal([ev.Id], (await CloseDue()).Select(e => e.Id));
        Assert.Empty(await CloseDue());
        Assert.Contains(_t.Db.AuditEntries.ToList(), a => a.Action == "event-closed" && a.ActorUserId == Bot && a.EventId == ev.Id);
    }

    [Fact]
    public async Task Event_reopened_by_a_lead_after_closing_stays_open()
    {
        var ev = await NewEvent(24);
        Wait(23.9);
        await CloseDue();
        await _t.EventsSvc().ReopenAsync(TestDb.Guild, ev.Id, Lead);
        Wait(0.05);

        await CloseDue();

        Assert.Equal(EventStatus.Open, await Status(ev));
    }

    [Fact]
    public async Task Event_reopened_long_before_still_closes_on_time()
    {
        var ev = await NewEvent(24);
        await _t.EventsSvc().CloseAsync(TestDb.Guild, ev.Id, Lead);
        await _t.EventsSvc().ReopenAsync(TestDb.Guild, ev.Id, Lead);
        Wait(23.9);

        await CloseDue();

        Assert.Equal(EventStatus.Closed, await Status(ev));
    }

    [Fact]
    public async Task Rescheduling_reopens_what_closed_by_itself_but_not_what_a_lead_closed()
    {
        var auto = await NewEvent(24);
        var manual = await NewEvent(24);
        await _t.EventsSvc().CloseAsync(TestDb.Guild, manual.Id, Lead);
        Wait(23.9);
        await CloseDue();

        await _t.EventsSvc().RescheduleAsync(TestDb.Guild, auto.Id, Lead, In(48));
        await _t.EventsSvc().RescheduleAsync(TestDb.Guild, manual.Id, Lead, In(48));
        await CloseDue();

        Assert.Equal(EventStatus.Open, await Status(auto));
        Assert.Equal(EventStatus.Closed, await Status(manual));
    }

    [Fact]
    public async Task Manually_closing_again_after_an_automatic_close_counts_as_the_leads_choice()
    {
        var ev = await NewEvent(24);
        Wait(23.9);
        await CloseDue();
        await _t.EventsSvc().ReopenAsync(TestDb.Guild, ev.Id, Lead);
        await _t.EventsSvc().CloseAsync(TestDb.Guild, ev.Id, Lead);

        await _t.EventsSvc().RescheduleAsync(TestDb.Guild, ev.Id, Lead, In(48));

        Assert.Equal(EventStatus.Closed, await Status(ev));
    }

    [Fact]
    public async Task Cancelled_events_and_servers_the_bot_left_are_not_touched()
    {
        var cancelled = await NewEvent(24);
        await _t.EventsSvc().CancelAsync(TestDb.Guild, cancelled.Id, Lead);
        var elsewhere = await NewEvent(24);
        Wait(24);

        Assert.Empty(await _t.EventsSvc().CloseDueAsync(_ => false, Bot));
        Assert.Equal((EventStatus.Cancelled, EventStatus.Open), (await Status(cancelled), await Status(elsewhere)));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10081)]
    public async Task Closing_time_must_make_sense(int minutes)
    {
        Assert.False((await _t.Settings().UpdateAsync(TestDb.Guild, Lead, new SetupInput(CloseMinutes: minutes))).Ok);
    }

    public void Dispose() => _t.Dispose();
}
