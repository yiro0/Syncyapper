using Discord;
using Microsoft.Extensions.Configuration;
using Syncyapper.Data;
using Syncyapper.Services;

namespace Syncyapper.Tests;

public sealed class PersonalReminderTests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly FakeNotifier _n = new();
    private const ulong Lead = 1, Alice = 2, Bob = 3, Stranger = 4, Channel = 9;
    private int _id;
    private DateTime Start { get; set; }

    public PersonalReminderTests() => new ConfigurationBuilder()
        .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"))
        .Build().GetSection("Reminders").Bind(_t.Reminder);

    private async Task Setup(double daysAhead = 5)
    {
        Start = _t.Clock.Now.UtcDateTime.AddDays(daysAhead);
        _id = await NewEvent(daysAhead);
        foreach (var (user, name) in new[] { (Alice, "Alice"), (Bob, "Bob") })
            await _t.Members().RegisterAsync(TestDb.Guild, user, new ProfileInput(name, "Cleric", null, null));
        await _t.ReminderSettings().SetAsync(TestDb.Guild, Lead, null, ReminderPreset.None, null);
    }

    private async Task<int> NewEvent(double daysAhead)
    {
        var unix = _t.Clock.Now.AddDays(daysAhead).ToUnixTimeSeconds();
        var ev = (await _t.EventsSvc().CreateAsync(TestDb.Guild, Lead, "Ludra", $"<t:{unix}>", null, Channel)).Value!;
        await _t.EventsSvc().SetPostAsync(ev.Id, ev.ChannelId, 55, PostStyle.V1);
        await _t.Parties().SettleAsync(TestDb.Guild, ev.Id, Lead, true);
        return ev.Id;
    }

    private Task<Result<PersonalReminder>> Add(ulong user, double beforeHours, bool dm = true, bool until = false, double? everyHours = null, bool everyEvent = false) =>
        _t.ReminderSettings().AddPersonalAsync(TestDb.Guild, Lead, user, everyEvent ? null : _id, TimeSpan.FromHours(beforeHours),
            everyHours is { } e ? TimeSpan.FromHours(e) : null, dm, until);

    private async Task RunAt(TimeSpan beforeStart)
    {
        _t.Clock.Now = new DateTimeOffset(Start - beforeStart, TimeSpan.Zero);
        await _t.Reminders(_n).RunAsync();
    }

    private static TimeSpan Hours(double h) => TimeSpan.FromHours(h);

    [Fact]
    public async Task A_one_time_reminder_goes_to_that_person_once()
    {
        await Setup();
        await _t.EventsSvc().RespondAsync(TestDb.Guild, _id, Alice, SignupStatus.SignedUp);
        Assert.True((await Add(Alice, 2)).Ok);

        await RunAt(Hours(3));
        Assert.Empty(_n.Dms);
        await RunAt(Hours(2));
        await RunAt(Hours(1.9));

        var dm = Assert.Single(_n.Dms);
        Assert.Equal(Alice, dm.User);
        Assert.Contains("Ludra", dm.Text);
        Assert.Empty(_n.Posts);
    }

    [Fact]
    public async Task A_one_time_reminder_skips_someone_who_said_no()
    {
        await Setup();
        await _t.EventsSvc().RespondAsync(TestDb.Guild, _id, Alice, SignupStatus.Declined);
        await Add(Alice, 2);

        await RunAt(Hours(2));

        Assert.Empty(_n.Dms);
    }

    [Fact]
    public async Task A_one_time_reminder_also_reaches_someone_who_has_not_answered()
    {
        await Setup();
        await Add(Bob, 2);

        await RunAt(Hours(2));

        Assert.Equal(Bob, Assert.Single(_n.Dms).User);
    }

    [Fact]
    public async Task A_reminder_until_they_answer_repeats_and_stops_once_they_do()
    {
        await Setup();
        await Add(Bob, 24, until: true, everyHours: 24);

        await RunAt(Hours(72));
        await RunAt(Hours(48));
        await _t.EventsSvc().RespondAsync(TestDb.Guild, _id, Bob, SignupStatus.Declined);
        await RunAt(Hours(24));

        Assert.Equal(2, _n.Dms.Count);
        Assert.All(_n.Dms, d => Assert.Contains("Yes or No", d.Text));
    }

    [Fact]
    public async Task A_reminder_until_they_answer_stops_when_sign_ups_close()
    {
        await Setup();
        await Add(Bob, 24, until: true);
        await _t.EventsSvc().CloseAsync(TestDb.Guild, _id, Lead);

        await RunAt(Hours(24));

        Assert.Empty(_n.Dms);
    }

    [Fact]
    public async Task A_channel_reminder_pings_only_that_person()
    {
        await Setup();
        await Add(Alice, 2, dm: false);

        await RunAt(Hours(2));

        var post = Assert.Single(_n.Posts);
        Assert.Equal(Channel, post.Channel);
        Assert.Equal([Alice], post.Ping.Users);
        Assert.Empty(_n.Dms);
    }

    [Fact]
    public async Task A_reminder_for_every_event_reaches_each_event_and_one_for_an_event_only_that_one()
    {
        await Setup();
        await Add(Alice, 2, everyEvent: true);
        await Add(Bob, 2);
        var other = await NewEvent(5);

        await RunAt(Hours(2));

        Assert.Equal(2, _n.Dms.Count(d => d.User == Alice));
        Assert.Single(_n.Dms, d => d.User == Bob);
        Assert.Contains(_n.Dms, d => d.User == Alice && d.Text.Contains($"#{other}"));
    }

    [Fact]
    public async Task Nobody_gets_a_reminder_after_leaving_the_server_or_unregistering()
    {
        await Setup();
        await Add(Alice, 2);
        await Add(Bob, 2);
        _n.LeftServer.Add(Alice);
        await _t.Members().UnregisterAsync(TestDb.Guild, Bob);

        await RunAt(Hours(2));

        Assert.Empty(_n.Dms);
    }

    [Fact]
    public async Task Leads_get_a_clear_answer_for_reminders_that_cannot_work()
    {
        await Setup();

        Assert.False((await Add(Stranger, 2)).Ok);
        Assert.True((await Add(Alice, 2)).Ok);
        Assert.False((await Add(Alice, 2)).Ok);
        Assert.True((await Add(Alice, 2, dm: false)).Ok);
        Assert.True((await Add(Alice, 2, until: true)).Ok);
        Assert.False((await Add(Alice, 24, until: true, everyHours: 1)).Ok);
        for (var i = 3; i < 3 + _t.Reminder.MaxPersonal - 3; i++) Assert.True((await Add(Alice, i)).Ok);
        Assert.False((await Add(Alice, 99)).Ok);
    }

    [Fact]
    public async Task A_one_time_reminder_never_repeats()
    {
        await Setup();

        var r = await Add(Alice, 2, everyHours: 24);

        Assert.Null(r.Value!.EveryMinutes);
    }

    [Fact]
    public async Task Removing_a_reminder_stops_it()
    {
        await Setup();
        var r = await Add(Alice, 2);

        Assert.True((await _t.ReminderSettings().RemovePersonalAsync(TestDb.Guild, Lead, r.Value!.Id)).Ok);
        await RunAt(Hours(2));

        Assert.Empty(_n.Dms);
        Assert.False((await _t.ReminderSettings().RemovePersonalAsync(TestDb.Guild, Lead, r.Value!.Id)).Ok);
    }

    [Fact]
    public async Task An_event_lists_its_own_reminders_and_the_every_event_ones()
    {
        await Setup();
        await Add(Alice, 2, everyEvent: true);
        await Add(Bob, 2);
        var other = await NewEvent(5);

        Assert.Equal(2, (await _t.ReminderSettings().PersonalAsync(TestDb.Guild, _id)).Count);
        Assert.Single(await _t.ReminderSettings().PersonalAsync(TestDb.Guild, other));
        Assert.Single(await _t.ReminderSettings().PersonalAsync(TestDb.Guild, null));
    }

    [Fact]
    public async Task Adding_a_group_reminder_keeps_the_ones_in_effect()
    {
        await _t.Members().RegisterAsync(TestDb.Guild, Alice, new ProfileInput("Alice", "Cleric", null, null));
        var s = _t.ReminderSettings();
        var defaults = (await s.RulesAsync(TestDb.Guild, null)).Count;

        Assert.True((await s.AddRuleAsync(TestDb.Guild, Lead, null, "going 30m dm")).Ok);

        var rules = await s.RulesAsync(TestDb.Guild, null);
        Assert.Equal(defaults + 1, rules.Count);
        Assert.Equal("going 30m dm", ReminderRules.Format(rules[^1]));
        Assert.False((await s.AddRuleAsync(TestDb.Guild, Lead, null, "going 30m dm")).Ok);
        Assert.False((await s.AddRuleAsync(TestDb.Guild, Lead, null, "yes 5h channel; yes 6h channel")).Ok);
    }

    [Fact]
    public async Task An_event_starts_from_the_server_reminders_and_removing_the_last_turns_them_off()
    {
        Start = _t.Clock.Now.UtcDateTime.AddDays(5);
        _id = await NewEvent(5);
        var s = _t.ReminderSettings();
        await s.SetAsync(TestDb.Guild, Lead, null, ReminderPreset.Custom, "yes 1d channel");

        await s.AddRuleAsync(TestDb.Guild, Lead, _id, "yes 2h channel");
        Assert.Equal(["yes 1d channel", "yes 2h channel"], (await s.RulesAsync(TestDb.Guild, _id)).Select(ReminderRules.Format));
        Assert.Single(await s.RulesAsync(TestDb.Guild, null));

        await s.RemoveRuleAsync(TestDb.Guild, Lead, _id, 0);
        await s.RemoveRuleAsync(TestDb.Guild, Lead, _id, 0);
        Assert.Empty(await s.RulesAsync(TestDb.Guild, _id));
        Assert.Contains("None", await s.DescribeAsync(TestDb.Guild, _id));
        Assert.False((await s.RemoveRuleAsync(TestDb.Guild, Lead, _id, 0)).Ok);
    }

    [Fact]
    public void Rules_read_back_the_same_after_being_written_out()
    {
        var rules = ReminderRules.Parse(_t.Reminder.Default + "; noreaction 90m every 12h channel unless-voice", _t.Reminder).Value!;

        Assert.Equal(rules, ReminderRules.Parse(string.Join("; ", rules.Select(ReminderRules.Format)), _t.Reminder).Value!);
        Assert.Equal("noreaction 90m every 12h channel unless-voice", ReminderRules.Format(rules[^1]));
    }

    [Fact]
    public async Task Reminder_menus_offer_what_fits_each_group()
    {
        await Setup();
        var panel = _t.ReminderMenus();

        var noAnswer = Menus(panel.GroupPlace(_id, "noreaction", "1d")).Single();
        var going = Menus(panel.GroupPlace(_id, "going", "10m")).Single();
        var once = Menus(panel.PersonPlace(_id, $"{Alice}", [Alice], ReminderPanel.Once, "2h")).Single();
        var until = Menus(panel.PersonPlace(_id, $"{Alice}", [Alice], ReminderPanel.UntilAnswered, "1d")).Single();
        var times = Menus(panel.GroupTime(_id, "yes")).Single();

        Assert.DoesNotContain(noAnswer.Options, o => o.Value.StartsWith("dm"));
        Assert.Contains(going.Options, o => o.Value == "dm unless-voice");
        Assert.Equal(["dm", "channel"], once.Options.Select(o => o.Value));
        Assert.Contains(until.Options, o => o.Value == "dm 1d");
        Assert.Equal([ReminderPanel.Now, .. _t.Reminder.MenuTimes], times.Options.Select(o => o.Value));
        Assert.All(noAnswer.Options.Select(o => ReminderRules.Parse($"noreaction 1d {o.Value}", _t.Reminder)), r => Assert.True(r.Ok, r.Error));
        Assert.All(going.Options.Select(o => ReminderRules.Parse($"going 10m {o.Value}", _t.Reminder)), r => Assert.True(r.Ok, r.Error));
    }

    [Fact]
    public async Task Reminder_panel_only_offers_removing_when_there_is_something_to_remove()
    {
        await Setup();
        var panel = _t.ReminderMenus();
        var s = _t.ReminderSettings();
        var ev = (await _t.EventsSvc().GetAsync(TestDb.Guild, _id))!;

        var empty = panel.Main(ev, "", [], [], _ => "x");
        await Add(Alice, 2);
        var full = panel.Main(ev, "", await s.RulesAsync(TestDb.Guild, _id), await s.PersonalAsync(TestDb.Guild, _id), _ => "Alice");

        Assert.DoesNotContain(Menus(empty), m => m.CustomId.StartsWith(ReminderPanel.Remove + ":"));
        var remove = Menus(full).Single(m => m.CustomId.StartsWith(ReminderPanel.Remove + ":"));
        Assert.Equal("Alice (one person)", Assert.Single(remove.Options).Label);
        Assert.Contains(Menus(full), m => m.Options.Any(o => o.Value == ReminderPanel.ServerSetting));
    }

    [Fact]
    public async Task No_menu_offers_the_same_choice_twice_with_the_real_settings()
    {
        await Setup();
        var panel = _t.ReminderMenus();
        var steps = new List<MessageComponent>();
        foreach (var id in new[] { 0, _id })
        {
            steps.Add(panel.PersonType(id, $"{Alice}", [Alice]));
            foreach (var who in new[] { "yes", "noreaction", "going" })
            {
                steps.Add(panel.GroupTime(id, who));
                steps.Add(panel.GroupPlace(id, who, "1d"));
            }
            foreach (var kind in new[] { ReminderPanel.Now, ReminderPanel.Once, ReminderPanel.UntilAnswered })
            {
                steps.Add(panel.PersonTime(id, $"{Alice}", [Alice], kind));
                steps.Add(panel.PersonPlace(id, $"{Alice}", [Alice], kind, "1d"));
            }
        }

        Assert.Equal(_t.Reminder.MenuRepeats.Distinct(), _t.Reminder.MenuRepeats);
        Assert.Equal(_t.Reminder.MenuTimes.Distinct(), _t.Reminder.MenuTimes);
        Assert.All(steps.SelectMany(Menus), m => Assert.Equal(m.Options.Select(o => o.Value).Distinct(), m.Options.Select(o => o.Value)));
        Assert.All(steps.SelectMany(Menus), m => Assert.InRange(m.Options.Count, 1, 25));
    }

    [Fact]
    public async Task Repeated_times_in_the_settings_are_offered_once()
    {
        await Setup();
        _t.Reminder.MenuRepeats = ["1d", "1d", "2d"];

        var menu = Menus(_t.ReminderMenus().PersonPlace(_id, $"{Alice}", [Alice], ReminderPanel.UntilAnswered, "1d")).Single();

        Assert.Equal(["dm", "channel", "dm 1d", "channel 1d", "dm 2d", "channel 2d"], menu.Options.Select(o => o.Value));
    }

    [Fact]
    public async Task Now_is_offered_only_for_an_event()
    {
        await Setup();
        var panel = _t.ReminderMenus();

        Assert.Contains(Menus(panel.GroupTime(_id, "yes")).Single().Options, o => o.Value == ReminderPanel.Now);
        Assert.Contains(Menus(panel.PersonType(_id, $"{Alice}", [Alice])).Single().Options, o => o.Value == ReminderPanel.Now);
        Assert.DoesNotContain(Menus(panel.GroupTime(0, "yes")).Single().Options, o => o.Value == ReminderPanel.Now);
        Assert.DoesNotContain(Menus(panel.PersonType(0, $"{Alice}", [Alice])).Single().Options, o => o.Value == ReminderPanel.Now);
        Assert.Equal(["dm", "channel"], Menus(panel.PersonPlace(_id, $"{Alice}", [Alice], ReminderPanel.Now, ReminderPanel.Now)).Single().Options.Select(o => o.Value));
    }

    [Fact]
    public async Task A_lead_can_remind_one_person_right_away_without_waiting_between_pings()
    {
        await Setup();
        await _t.EventsSvc().RespondAsync(TestDb.Guild, _id, Alice, SignupStatus.SignedUp);
        var pings = _t.Reminders(_n);

        Assert.True((await pings.PingAsync(TestDb.Guild, _id, Lead, PingWho.Yes, null)).Ok);
        Assert.True((await pings.NudgeAsync(TestDb.Guild, _id, Lead, Bob, dm: true)).Ok);
        Assert.True((await pings.NudgeAsync(TestDb.Guild, _id, Lead, Bob, dm: true)).Ok);
        Assert.True((await pings.NudgeAsync(TestDb.Guild, _id, Lead, Alice, dm: false)).Ok);

        Assert.Equal(2, _n.Dms.Count(d => d.User == Bob && d.Text.Contains("Yes or No")));
        Assert.Contains(_n.Posts, p => p.Ping.Users.SequenceEqual([Alice]) && !p.Ping.Text.Contains("Yes or No"));
        Assert.False((await pings.NudgeAsync(TestDb.Guild, _id, Lead, Stranger, dm: true)).Ok);
        await _t.EventsSvc().CancelAsync(TestDb.Guild, _id, Lead);
        Assert.False((await pings.NudgeAsync(TestDb.Guild, _id, Lead, Bob, dm: true)).Ok);
    }

    [Fact]
    public async Task A_lead_can_ping_several_people_at_once_in_one_channel_message()
    {
        await Setup();
        await _t.EventsSvc().RespondAsync(TestDb.Guild, _id, Alice, SignupStatus.SignedUp);

        var r = await _t.Reminders(_n).NudgeAsync(TestDb.Guild, _id, Lead, [Alice, Bob, Stranger, Bob], dm: false);

        Assert.True(r.Ok, r.Error);
        Assert.Equal([Alice, Bob], r.Value);
        var post = Assert.Single(_n.Posts).Ping;
        Assert.Equal([Alice, Bob], post.Users);
        Assert.Contains($"Yes or No on the event: <@{Bob}>", post.Text);
        Assert.DoesNotContain($"Yes or No on the event: <@{Alice}>", post.Text);
        Assert.Equal(2, _t.Db.AuditEntries.Count(a => a.Action == "ping-person"));
    }

    [Fact]
    public async Task Several_people_get_their_own_dm_and_nobody_registered_means_nothing_is_sent()
    {
        await Setup();
        await _t.EventsSvc().RespondAsync(TestDb.Guild, _id, Alice, SignupStatus.SignedUp);
        var pings = _t.Reminders(_n);

        Assert.True((await pings.NudgeAsync(TestDb.Guild, _id, Lead, [Alice, Bob], dm: true)).Ok);
        var nobody = await pings.NudgeAsync(TestDb.Guild, _id, Lead, [Stranger, Lead], dm: true);

        Assert.Equal([Alice, Bob], _n.Dms.Select(d => d.User));
        Assert.DoesNotContain("Yes or No", _n.Dms[0].Text);
        Assert.Contains("Yes or No", _n.Dms[1].Text);
        Assert.False(nobody.Ok);
        Assert.Contains("None of them", nobody.Error);
        Assert.Empty(_n.Posts);
    }

    [Fact]
    public async Task The_menus_say_who_was_picked_and_the_person_menu_takes_several()
    {
        await Setup();
        var panel = _t.ReminderMenus();
        var s = _t.ReminderSettings();
        var ev = await _t.EventsSvc().GetAsync(TestDb.Guild, _id);

        var main = panel.Main(ev, "", await s.RulesAsync(TestDb.Guild, _id), await s.PersonalAsync(TestDb.Guild, _id), _ => "x");
        var place = panel.PersonPlace(_id, "mkey", [Alice, Bob], ReminderPanel.Now, ReminderPanel.Now);

        Assert.Contains(Menus(main), m => m.CustomId == $"{ReminderPanel.Person}:{_id}" && m.MaxValues == 25);
        Assert.Equal($"{ReminderPanel.PersonWhere}:{_id}:mkey:{ReminderPanel.Now}:{ReminderPanel.Now}", Menus(place).Single().CustomId);
        Assert.Equal($"2 people: <@{Alice}>, <@{Bob}>", ReminderPanel.People([Alice, Bob]));
        Assert.Equal($"<@{Alice}>", ReminderPanel.People([Alice]));
    }

    private static List<SelectMenuComponent> Menus(MessageComponent c) =>
        c.Components.OfType<ContainerComponent>().SelectMany(x => x.Components).OfType<ActionRowComponent>()
            .SelectMany(r => r.Components).OfType<SelectMenuComponent>().ToList();

    public void Dispose() => _t.Dispose();
}
