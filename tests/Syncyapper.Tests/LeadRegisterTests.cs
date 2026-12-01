using Discord;
using Microsoft.Extensions.Configuration;
using Syncyapper.Data;
using Syncyapper.Services;

namespace Syncyapper.Tests;

public sealed class LeadRegisterTests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly FakeNotifier _n = new();
    private const ulong Lead = 1, Alice = 2, Bob = 3;

    private static ProfileInput Aly(string name = "Aly", string cls = "Cleric") => new(name, cls, null, null);

    private Task<Result<Character>> RegisterFor(ulong user, bool evenIfUnregistered = false, string name = "Aly") =>
        _t.Members().RegisterForAsync(TestDb.Guild, Lead, user, Aly(name), evenIfUnregistered);

    private async Task<Member> Member(ulong user) => (await _t.Members().FindAsync(TestDb.Guild, user))!;

    private async Task<int> NewEvent()
    {
        var time = $"<t:{_t.Clock.Now.AddHours(240).ToUnixTimeSeconds()}>";
        var ev = (await _t.EventsSvc().CreateAsync(TestDb.Guild, Lead, "Ludra", time, null, 9)).Value!;
        await _t.EventsSvc().SetPostAsync(ev.Id, 9, 55, PostStyle.V2);
        return ev.Id;
    }

    private async Task<bool> IsAsked(int id, ulong user)
    {
        _t.Clock.Now = new DateTimeOffset((await _t.EventsSvc().GetFreshAsync(id))!.StartsAtUtc, TimeSpan.Zero).AddDays(-3);
        await _t.Reminders(_n).RunAsync();
        return _n.Posts.SelectMany(p => p.Ping.Users).Contains(user);
    }

    [Fact]
    public async Task Lead_registers_someone_and_can_sign_them_up()
    {
        var id = await NewEvent();

        var r = await RegisterFor(Alice);
        var added = await _t.EventsSvc().AddAsync(TestDb.Guild, id, Lead, Alice, r.Value!.Id, false);

        Assert.True(added.Ok, added.Error);
        Assert.True((await Member(Alice)).IsRegistered);
        Assert.Contains(_t.Db.AuditEntries.ToList(), a => a is { Action: "register", ActorUserId: Lead, TargetUserId: Alice });
    }

    [Fact]
    public async Task Someone_registered_by_a_lead_is_not_asked_for_answers()
    {
        var id = await NewEvent();
        await RegisterFor(Alice);
        Assert.False(await IsAsked(id, Alice));
    }

    [Theory]
    [InlineData("answer")]
    [InlineData("register")]
    [InlineData("update")]
    public async Task Until_they_use_the_bot_themselves(string how)
    {
        var id = await NewEvent();
        var other = await NewEvent();
        await RegisterFor(Alice);
        if (how == "answer") await _t.EventsSvc().RespondAsync(TestDb.Guild, other, Alice, SignupStatus.Declined);
        if (how == "register") await _t.Members().RegisterAsync(TestDb.Guild, Alice, Aly("Alt"));
        if (how == "update") await _t.Members().UpdateAsync(TestDb.Guild, Alice, new ProfileInput(null, null, null, 300));

        Assert.True(await IsAsked(id, Alice));
    }

    [Fact]
    public async Task Being_signed_up_by_a_lead_does_not_count_as_using_the_bot()
    {
        var id = await NewEvent();
        var other = await NewEvent();
        var r = await RegisterFor(Alice);
        await _t.EventsSvc().AddAsync(TestDb.Guild, other, Lead, Alice, r.Value!.Id, false);
        await _t.ReminderSettings().SetAsync(TestDb.Guild, Lead, other, ReminderPreset.None, null);

        Assert.False(await IsAsked(id, Alice));
    }

    [Fact]
    public async Task Extra_character_for_a_registered_person_does_not_silence_them()
    {
        var id = await NewEvent();
        await _t.Members().RegisterAsync(TestDb.Guild, Alice, Aly());

        var r = await RegisterFor(Alice, name: "Alt");

        Assert.True(r.Ok, r.Error);
        Assert.Equal("Aly", (await Member(Alice)).Characters.Single(c => c.IsDefault).Name);
        Assert.True(await IsAsked(id, Alice));
    }

    [Fact]
    public async Task Someone_who_unregistered_needs_a_clear_yes_from_the_lead()
    {
        await _t.Members().RegisterAsync(TestDb.Guild, Alice, Aly());
        await _t.Members().UnregisterAsync(TestDb.Guild, Alice);

        var refused = await RegisterFor(Alice);
        Assert.Contains("/unregister", refused.Error);
        Assert.False((await Member(Alice)).IsRegistered);

        Assert.True((await RegisterFor(Alice, evenIfUnregistered: true)).Ok);
        Assert.True((await Member(Alice)).IsRegistered);
        Assert.Equal(Lead, (await Member(Alice)).RegisteredByUserId);
    }

    [Fact]
    public async Task People_can_always_come_back_themselves()
    {
        await _t.Members().RegisterAsync(TestDb.Guild, Alice, Aly());
        await _t.Members().UnregisterAsync(TestDb.Guild, Alice);
        Assert.True((await _t.Members().RegisterAsync(TestDb.Guild, Alice, Aly())).Ok);
    }

    [Fact]
    public async Task Server_time_zone_decides_what_a_typed_time_means()
    {
        async Task<DateTime> Typed() => (await _t.EventsSvc().CreateAsync(TestDb.Guild, Lead, "A", "2026-12-05 18:00", null, 9)).Value!.StartsAtUtc;

        Assert.Equal(17, (await Typed()).Hour);
        Assert.True((await _t.Settings().UpdateAsync(TestDb.Guild, Lead, new SetupInput(TimeZone: "America/New_York"))).Ok);
        Assert.Equal(23, (await Typed()).Hour);
        Assert.Equal("Europe/Warsaw", await _t.EventsSvc().TimeZoneAsync(TestDb.OtherGuild));
    }

    [Fact]
    public async Task Unknown_time_zone_is_refused()
    {
        Assert.False((await _t.Settings().UpdateAsync(TestDb.Guild, Lead, new SetupInput(TimeZone: "Moon/Base"))).Ok);
        Assert.Equal("Europe/Warsaw", await _t.EventsSvc().TimeZoneAsync(TestDb.Guild));
    }

    [Fact]
    public void Suggested_time_zones_exist()
    {
        var zones = new ConfigurationBuilder().AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"))
            .Build().GetSection("Events").Get<EventOptions>()!.TimeZones;
        Assert.NotEmpty(zones);
        Assert.All(zones, z => Assert.True(TimeZoneInfo.TryFindSystemTimeZoneById(z, out _), z));
    }

    private async Task<(Embed Embed, MessageComponent Buttons)> List(int page = 0, string? cls = null) =>
        new MemberList(_t.Icons, _n, TestDb.Monitor(_t.Profile)).Build(await _t.Members().ListAsync(TestDb.Guild), page, cls);

    [Fact]
    public async Task Member_list_shows_stats_only_when_given()
    {
        await _t.Members().RegisterAsync(TestDb.Guild, Alice, new ProfileInput("Aly", "Cleric", 2000, 300));
        await RegisterFor(Bob, name: "Bob");
        await _t.Members().RegisterAsync(TestDb.OtherGuild, 9, Aly("Else"));

        var lines = (await List()).Embed.Description.Split('\n');

        Assert.Equal(2, lines.Length);
        Assert.Contains("CP 2k", lines[0]);
        Assert.Contains("GS 300", lines[0]);
        Assert.DoesNotContain("CP", lines[1]);
        Assert.DoesNotContain("GS", lines[1]);
        Assert.Contains("by a Lead", lines[1]);
    }

    [Fact]
    public async Task Member_list_leaves_out_people_who_unregistered_or_left()
    {
        foreach (var u in new[] { Alice, Bob, 4ul }) await _t.Members().RegisterAsync(TestDb.Guild, u, Aly($"N{u}"));
        await _t.Members().UnregisterAsync(TestDb.Guild, Alice);
        _n.LeftServer.Add(Bob);

        Assert.Contains("<@4>", (await List()).Embed.Description);
        Assert.Contains("1 people", (await List()).Embed.Footer!.Value.Text);
    }

    [Fact]
    public async Task Member_list_has_pages_and_a_class_filter()
    {
        _t.Profile.MembersPageSize = 2;
        for (ulong u = 10; u < 15; u++) await _t.Members().RegisterAsync(TestDb.Guild, u, Aly($"N{u}", u == 14 ? "Chanter" : "Cleric"));

        Assert.Equal(2, (await List()).Embed.Description.Split('\n').Length);
        Assert.Contains("N14", (await List(2)).Embed.Description);
        Assert.Contains("page 3/3", (await List(99)).Embed.Footer!.Value.Text);
        Assert.Equal(new List<bool> { true, false }, Buttons(await List()));
        Assert.Equal(new List<bool> { false, true }, Buttons(await List(2)));
        Assert.Contains("N14", (await List(cls: "Chanter")).Embed.Description);
        Assert.Empty(Buttons(await List(cls: "Chanter")));
    }

    private static bool[] Buttons((Embed Embed, MessageComponent Buttons) list) =>
        list.Buttons.Components.OfType<ActionRowComponent>().SelectMany(r => r.Components).OfType<ButtonComponent>().Select(b => b.IsDisabled).ToArray();

    public void Dispose() => _t.Dispose();
}
