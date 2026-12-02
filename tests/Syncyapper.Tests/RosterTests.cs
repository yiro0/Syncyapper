using Microsoft.Extensions.Configuration;
using Syncyapper.Data;
using Syncyapper.Services;

namespace Syncyapper.Tests;

public sealed class RosterTests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly FakeNotifier _n = new();
    private const ulong Lead = 1;
    private ulong _next = 100;
    private int _id;

    private static readonly SanctuaryOptions Real = new ConfigurationBuilder()
        .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"))
        .Build().GetSection("Sanctuary").Get<SanctuaryOptions>()!;

    public RosterTests()
    {
        _t.Sanctuary.Classes = Real.Classes;
        _t.Sanctuary.Parties = Real.Parties;
        _t.Sanctuary.SlotClasses = Real.SlotClasses;
    }

    private async Task Event(double hours = 240)
    {
        var time = $"<t:{_t.Clock.Now.AddHours(hours).ToUnixTimeSeconds()}>";
        _id = (await _t.EventsSvc().CreateAsync(TestDb.Guild, Lead, "Ludra", time, null, 9)).Value!.Id;
        await _t.EventsSvc().SetPostAsync(_id, 9, 55, PostStyle.V2);
    }

    private async Task<ulong> Register(string cls)
    {
        var user = _next++;
        var r = await _t.Members().RegisterAsync(TestDb.Guild, user, new ProfileInput($"C{user}", cls, null, null));
        Assert.True(r.Ok, r.Error);
        return user;
    }

    private async Task<ulong> Yes(string cls)
    {
        var user = await Register(cls);
        await _t.EventsSvc().RespondAsync(TestDb.Guild, _id, user, SignupStatus.SignedUp);
        _t.Clock.Now = _t.Clock.Now.AddSeconds(1);
        return user;
    }

    private async Task<ulong[]> Yes(string cls, int count)
    {
        var users = new List<ulong>();
        for (var i = 0; i < count; i++) users.Add(await Yes(cls));
        return [.. users];
    }

    /// <summary>Everyone except the second Cleric.</summary>
    private async Task AllButOneCleric()
    {
        await Yes("Templar", 2);
        await Yes("Chanter", 2);
        await Yes("Ranger", 4);
        await Yes("Cleric");
    }

    private async Task<SanctuaryEvent> Now() => (await _t.EventsSvc().GetFreshAsync(_id))!;
    private async Task<RosterPlan> Plan() => Roster.Plan(_t.Sanctuary, await Now());
    private async Task<ulong[]> Waitlist() => (await Plan()).Waitlist.Select(s => s.Member.DiscordUserId).ToArray();
    private async Task<string[]> Missing() => (await Plan()).Missing.Select(x => $"{Real.Parties[x.Party].Name} {Real.Parties[x.Party].Slots[x.Slot]}").ToArray();

    private async Task<string> PlaceOf(ulong user)
    {
        var place = (await Plan()).Suggested.Single(p => p.Key.Member.DiscordUserId == user).Value;
        return Real.Parties[place.Party].Slots[place.Slot];
    }

    private async Task RunBefore(double hours)
    {
        _t.Clock.Now = new DateTimeOffset((await Now()).StartsAtUtc, TimeSpan.Zero).AddHours(-hours);
        await _t.Reminders(_n).RunAsync();
    }

    private ulong[] Pinged => _n.Posts.SelectMany(p => p.Ping.Users).Distinct().Order().ToArray();

    [Fact]
    public async Task Extra_clerics_wait_in_the_order_they_answered()
    {
        await Event();
        var clerics = await Yes("Cleric", 4);

        Assert.Equal(clerics[2..], await Waitlist());
    }

    [Fact]
    public async Task Cleric_placed_by_a_lead_is_not_waiting_anymore()
    {
        await Event();
        var clerics = await Yes("Cleric", 3);
        await _t.Parties().AssignAsync(TestDb.Guild, _id, Lead, clerics[2], 0, 1);

        Assert.Empty(await Waitlist());
    }

    [Fact]
    public async Task Third_chanter_plays_as_dps_but_never_as_cleric()
    {
        await Event();
        var chanters = await Yes("Chanter", 7);

        var places = new List<string>();
        foreach (var c in chanters[..6]) places.Add(await PlaceOf(c));
        Assert.Equal(["DPS (Chanter)", "DPS (Chanter)", "DPS", "DPS", "DPS", "DPS"], places);
        Assert.Equal([chanters[6]], await Waitlist());
    }

    [Fact]
    public async Task Two_chanters_go_to_different_parties()
    {
        await Event();
        await Yes("Chanter", 2);

        Assert.Equal([0, 1], (await Plan()).Suggested.Values.Select(v => v.Party).Order());
    }

    [Fact]
    public async Task Gladiator_makes_room_for_a_later_templar()
    {
        await Event();
        var gladiators = await Yes("Gladiator", 2);
        await Yes("Templar", 2);

        Assert.Empty(await Waitlist());
        Assert.Equal("DPS", await PlaceOf(gladiators[0]));
    }

    [Fact]
    public async Task Other_dps_do_not_take_the_chanter_place()
    {
        await Event();
        var rangers = await Yes("Ranger", 5);

        Assert.Equal([rangers[4]], await Waitlist());
    }

    [Fact]
    public async Task Slots_without_a_class_list_take_anyone()
    {
        _t.Sanctuary.SlotClasses = [];
        await Event();
        var people = await Yes("Cleric", 11);

        Assert.Equal([people[10]], await Waitlist());
    }

    [Fact]
    public async Task Waitlist_is_shown_on_the_post_and_not_pinged()
    {
        await Event();
        var clerics = await Yes("Cleric", 3);
        Assert.Contains("**Waitlist (1)**", FakeNotifier.TextOf(_t.Board().Build(await Now(), PostStyle.V2)));
        Assert.Contains("Waitlist (1)", FakeNotifier.TextOf(_t.Board().Build(await Now(), PostStyle.V1)));

        await RunBefore(72);
        await RunBefore(24);
        await RunBefore(1.0 / 6);

        Assert.DoesNotContain(clerics[2], Pinged);
        Assert.DoesNotContain(clerics[2], _n.Dms.Select(d => d.User));
        Assert.Contains(clerics[0], Pinged);
    }

    [Fact]
    public async Task Lead_is_not_asked_to_place_people_on_the_waitlist()
    {
        await Event();
        var clerics = await Yes("Cleric", 3);
        await _t.Parties().AssignAsync(TestDb.Guild, _id, Lead, clerics[0], 0, 4);
        await _t.Parties().AssignAsync(TestDb.Guild, _id, Lead, clerics[1], 1, 4);

        await RunBefore(100);
        Assert.DoesNotContain(Lead, _n.Dms.Select(d => d.User));

        await _t.Parties().UnassignAsync(TestDb.Guild, _id, Lead, clerics[0]);
        _t.Clock.Now = _t.Clock.Now.AddHours(25);
        await _t.Reminders(_n).RunAsync();
        Assert.Contains(Lead, _n.Dms.Select(d => d.User));
    }

    [Fact]
    public async Task Only_people_whose_class_is_still_needed_are_asked_for_an_answer()
    {
        await Event();
        await AllButOneCleric();
        var cleric = await Register("Cleric");
        var ranger = await Register("Ranger");

        await RunBefore(72);

        Assert.Contains(cleric, Pinged);
        Assert.DoesNotContain(ranger, Pinged);
    }

    [Fact]
    public async Task Any_of_someones_characters_can_be_the_needed_one()
    {
        await Event();
        await AllButOneCleric();
        var user = await Register("Ranger");
        await _t.Members().RegisterAsync(TestDb.Guild, user, new ProfileInput("Alt", "Cleric", null, null));

        await RunBefore(72);

        Assert.Contains(user, Pinged);
    }

    [Fact]
    public async Task Nobody_is_asked_for_an_answer_when_the_event_is_full()
    {
        await Event();
        await AllButOneCleric();
        await Yes("Cleric");
        var late = await Register("Cleric");

        await RunBefore(72);
        await RunBefore(24);

        Assert.DoesNotContain(late, Pinged);
        Assert.Empty(await Missing());
    }

    [Fact]
    public async Task Lead_is_told_once_a_day_before_which_places_nobody_fits()
    {
        await Event();
        await AllButOneCleric();

        await RunBefore(30);
        Assert.DoesNotContain(_n.Dms, d => d.Text.Contains("Nobody who signed up fits"));
        await RunBefore(24);
        await RunBefore(23.9);

        var told = Assert.Single(_n.Dms, d => d.Text.Contains("Nobody who signed up fits"));
        Assert.Equal(Lead, told.User);
        Assert.EndsWith("P2: Cleric", told.Text);
    }

    [Theory]
    [InlineData("full")]
    [InlineData("settled")]
    [InlineData("off")]
    [InlineData("no reminders")]
    [InlineData("new")]
    public async Task Lead_is_not_told_about_missing_places_when(string why)
    {
        await Event(why == "new" ? 24.2 : 240);
        await AllButOneCleric();
        if (why == "full") await Yes("Cleric");
        if (why == "settled") await _t.Parties().SettleAsync(TestDb.Guild, _id, Lead, true);
        if (why == "off") _t.Reminder.MissingSlotsHours = 0;
        if (why == "no reminders") await _t.ReminderSettings().SetAsync(TestDb.Guild, Lead, _id, ReminderPreset.None, null);

        await RunBefore(24);

        Assert.DoesNotContain(_n.Dms, d => d.Text.Contains("Nobody who signed up fits"));
    }

    [Fact]
    public void Every_configured_slot_and_class_exists()
    {
        Assert.All(Real.Parties.SelectMany(p => p.Slots), s => Assert.Contains(s, Real.SlotClasses.Keys));
        Assert.All(Real.SlotClasses.Values.SelectMany(c => c), c => Assert.Contains(c, Real.Classes));
        Assert.All(Real.Classes, c => Assert.Contains(Real.SlotClasses.Values, v => v.Contains(c)));
    }

    public void Dispose() => _t.Dispose();
}
