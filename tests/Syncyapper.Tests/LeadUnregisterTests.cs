using Syncyapper.Data;
using Syncyapper.Services;

namespace Syncyapper.Tests;

public sealed class LeadUnregisterTests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly FakeNotifier _n = new();
    private const ulong Lead = 1, Alice = 2, Bob = 3;

    private static ProfileInput Aly => new("Aly", "Cleric", null, null);

    private async Task<Member> Member(ulong user) => (await _t.Members().FindAsync(TestDb.Guild, user))!;

    private async Task<int> NewEvent()
    {
        var time = $"<t:{_t.Clock.Now.AddHours(240).ToUnixTimeSeconds()}>";
        var ev = (await _t.EventsSvc().CreateAsync(TestDb.Guild, Lead, "Ludra", time, null, 9)).Value!;
        await _t.EventsSvc().SetPostAsync(ev.Id, 9, 55, PostStyle.V2);
        return ev.Id;
    }

    private Task Yes(int id, ulong user) => _t.EventsSvc().RespondAsync(TestDb.Guild, id, user, SignupStatus.SignedUp);

    private bool SignedUp(int id, ulong user) => _t.Db.Signups.Any(s => s.EventId == id && s.Member.DiscordUserId == user);

    [Fact]
    public async Task A_lead_unregisters_someone_the_same_way_they_would_themselves()
    {
        await _t.Members().RegisterAsync(TestDb.Guild, Alice, Aly);
        var open = await NewEvent();
        var closed = await NewEvent();
        await Yes(open, Alice);
        await Yes(closed, Alice);
        await _t.EventsSvc().CloseAsync(TestDb.Guild, closed, Lead);

        var r = await _t.Members().UnregisterForAsync(TestDb.Guild, Lead, Alice);

        Assert.True(r.Ok, r.Error);
        Assert.Equal([open], r.Value);
        Assert.False(SignedUp(open, Alice));
        Assert.True(SignedUp(closed, Alice));
        Assert.False((await Member(Alice)).IsRegistered);
        Assert.Contains(_t.Db.AuditEntries.ToList(), a => a is { Action: "unregister", ActorUserId: Lead, TargetUserId: Alice });
    }

    [Fact]
    public async Task Unregistering_yourself_is_logged_without_a_target()
    {
        await _t.Members().RegisterAsync(TestDb.Guild, Alice, Aly);

        await _t.Members().UnregisterAsync(TestDb.Guild, Alice);

        Assert.Contains(_t.Db.AuditEntries.ToList(), a => a is { Action: "unregister", ActorUserId: Alice, TargetUserId: null });
    }

    [Fact]
    public async Task Only_registered_people_can_be_unregistered()
    {
        var nobody = await _t.Members().UnregisterForAsync(TestDb.Guild, Lead, Bob);
        await _t.Members().RegisterAsync(TestDb.Guild, Alice, Aly);
        await _t.Members().UnregisterForAsync(TestDb.Guild, Lead, Alice);
        var again = await _t.Members().UnregisterForAsync(TestDb.Guild, Lead, Alice);

        Assert.False(nobody.Ok);
        Assert.False(again.Ok);
        Assert.Contains("They're not registered", again.Error);
        Assert.Contains("You're not registered", (await _t.Members().UnregisterAsync(TestDb.Guild, Alice)).Error);
    }

    [Fact]
    public async Task They_come_back_by_registering_or_when_a_lead_confirms()
    {
        await _t.Members().RegisterAsync(TestDb.Guild, Alice, Aly);
        await _t.Members().RegisterAsync(TestDb.Guild, Bob, new ProfileInput("Bo", "Chanter", null, null));
        await _t.Members().UnregisterForAsync(TestDb.Guild, Lead, Alice);
        await _t.Members().UnregisterForAsync(TestDb.Guild, Lead, Bob);

        var warned = await _t.Members().RegisterForAsync(TestDb.Guild, Lead, Alice, Aly, evenIfUnregistered: false);
        var confirmed = await _t.Members().RegisterForAsync(TestDb.Guild, Lead, Alice, Aly, evenIfUnregistered: true);
        var themselves = await _t.Members().RegisterAsync(TestDb.Guild, Bob, new ProfileInput("Bo", "Chanter", null, null));

        Assert.False(warned.Ok);
        Assert.Contains("/lead unregister", warned.Error);
        Assert.True(confirmed.Ok, confirmed.Error);
        Assert.True(themselves.Ok, themselves.Error);
        Assert.True((await Member(Alice)).IsRegistered);
        Assert.True((await Member(Bob)).IsRegistered);
    }

    [Fact]
    public async Task The_posts_of_the_events_they_left_are_updated()
    {
        await _t.Members().RegisterAsync(TestDb.Guild, Alice, Aly);
        var a = await NewEvent();
        var b = await NewEvent();
        await Yes(a, Alice);
        await Yes(b, Alice);

        var r = await _t.Members().UnregisterForAsync(TestDb.Guild, Lead, Alice);
        Assert.True(await _t.Posts(_n).RefreshAllAsync(r.Value!));

        Assert.Equal(2, _n.Edits.Count);
        Assert.All(_n.Edits, e => Assert.DoesNotContain("Aly", e.Description));
        _n.Edit = EditResult.Failed;
        Assert.False(await _t.Posts(_n).RefreshAllAsync([a, b]));
    }

    public void Dispose() => _t.Dispose();
}
