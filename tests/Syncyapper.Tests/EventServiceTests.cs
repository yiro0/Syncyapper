using Microsoft.EntityFrameworkCore;
using Syncyapper.Data;
using Syncyapper.Services;

namespace Syncyapper.Tests;

public sealed class EventServiceTests : IDisposable
{
    private readonly TestDb _t = new();
    private const ulong Lead = 1, Alice = 2, Bob = 3;

    private async Task<SanctuaryEvent> NewEvent()
    {
        var r = await _t.EventsSvc().CreateAsync(TestDb.Guild, Lead, "Sanctuary A", "2026-12-01 20:00", null, 99);
        Assert.True(r.Ok, r.Error);
        return r.Value!;
    }

    [Fact]
    public async Task Create_converts_configured_local_time_to_utc()
    {
        var ev = await NewEvent();
        Assert.Equal(new DateTime(2026, 12, 1, 19, 0, 0), ev.StartsAtUtc);
        Assert.Contains(_t.Db.AuditEntries, a => a.Action == "event-create");
    }

    [Theory]
    [InlineData("<t:1795871220:d>")]
    [InlineData("<t:1795871220>")]
    [InlineData("November 28th, 2026 <t:1795871220:d>")]
    [InlineData("1795871220")]
    public async Task Create_accepts_discord_timestamps_regardless_of_time_zone(string time)
    {
        _t.Events.TimeZone = "America/New_York";
        var r = await _t.EventsSvc().CreateAsync(TestDb.Guild, Lead, "X", time, null, 99);
        Assert.True(r.Ok, r.Error);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1795871220).UtcDateTime, r.Value!.StartsAtUtc);
    }

    [Theory]
    [InlineData("01.12.2026 20:00", "timestamp")]
    [InlineData("<t:1700000000:F>", "past")]
    [InlineData("2026-11-01 20:00", "past")]
    public async Task Create_rejects_bad_time(string time, string expected)
    {
        var r = await _t.EventsSvc().CreateAsync(TestDb.Guild, Lead, "X", time, null, 99);
        Assert.False(r.Ok);
        Assert.Contains(expected, r.Error);
    }

    [Fact]
    public async Task Create_uses_known_name_casing_and_can_restrict()
    {
        _t.Events.Sanctuaries = ["Altar of Avarice"];
        var r = await _t.EventsSvc().CreateAsync(TestDb.Guild, Lead, "altar of avarice", "2026-12-01 20:00", null, 99);
        Assert.Equal("Altar of Avarice", r.Value!.Sanctuary);

        _t.Events.RestrictToKnownSanctuaries = true;
        Assert.False((await _t.EventsSvc().CreateAsync(TestDb.Guild, Lead, "Other", "2026-12-01 20:00", null, 99)).Ok);
    }

    [Fact]
    public async Task Respond_requires_registration()
    {
        var ev = await NewEvent();
        var r = await _t.EventsSvc().RespondAsync(TestDb.Guild, ev.Id, Alice, SignupStatus.SignedUp);
        Assert.False(r.Ok);
        Assert.Contains("register", r.Error);
    }

    [Fact]
    public async Task Answer_stays_until_the_other_one_is_given()
    {
        var ev = await NewEvent();
        await _t.Members().RegisterAsync(TestDb.Guild, Alice, new ProfileInput("Alice", "Cleric", 1, 1));
        var svc = _t.EventsSvc();

        Assert.True((await svc.RespondAsync(TestDb.Guild, ev.Id, Alice, SignupStatus.SignedUp)).Ok);
        Assert.False((await svc.RespondAsync(TestDb.Guild, ev.Id, Alice, SignupStatus.SignedUp)).Ok);
        Assert.Equal(SignupStatus.SignedUp, (await _t.Db.Signups.SingleAsync()).Status);

        Assert.True((await svc.RespondAsync(TestDb.Guild, ev.Id, Alice, SignupStatus.Declined)).Ok);
        Assert.False((await svc.RespondAsync(TestDb.Guild, ev.Id, Alice, SignupStatus.Declined)).Ok);
        Assert.Equal(SignupStatus.Declined, (await _t.Db.Signups.SingleAsync()).Status);
        Assert.Contains(_t.Db.AuditEntries, a => a.Action == "signup-signedup");
        Assert.Contains(_t.Db.AuditEntries, a => a.Action == "signup-declined");
    }

    [Fact]
    public async Task Checking_an_answer_changes_nothing()
    {
        var ev = await NewEvent();
        await _t.Members().RegisterAsync(TestDb.Guild, Alice, new ProfileInput("Alice", "Cleric", 1, 1));

        Assert.True((await _t.EventsSvc().CheckAnswerAsync(TestDb.Guild, ev.Id, Alice, SignupStatus.Declined)).Ok);

        Assert.Empty(_t.Db.Signups);
    }

    [Fact]
    public async Task Checking_an_answer_fails_when_answering_would_fail()
    {
        var ev = await NewEvent();
        var svc = _t.EventsSvc();
        Assert.False((await svc.CheckAnswerAsync(TestDb.Guild, ev.Id, Alice, SignupStatus.Declined)).Ok);
        await _t.Members().RegisterAsync(TestDb.Guild, Alice, new ProfileInput("Alice", "Cleric", 1, 1));
        Assert.False((await svc.CheckAnswerAsync(TestDb.OtherGuild, ev.Id, Alice, SignupStatus.Declined)).Ok);

        await svc.RespondAsync(TestDb.Guild, ev.Id, Alice, SignupStatus.Declined);
        Assert.False((await svc.CheckAnswerAsync(TestDb.Guild, ev.Id, Alice, SignupStatus.Declined)).Ok);
        Assert.True((await svc.CheckAnswerAsync(TestDb.Guild, ev.Id, Alice, SignupStatus.SignedUp)).Ok);

        await svc.CloseAsync(TestDb.Guild, ev.Id, Lead);
        Assert.False((await svc.CheckAnswerAsync(TestDb.Guild, ev.Id, Alice, SignupStatus.SignedUp)).Ok);
    }

    [Fact]
    public async Task Respond_blocked_when_closed_and_after_unregister()
    {
        var ev = await NewEvent();
        await _t.Members().RegisterAsync(TestDb.Guild, Alice, new ProfileInput("Alice", "Cleric", 1, 1));
        await _t.Members().RegisterAsync(TestDb.Guild, Bob, new ProfileInput("Bob", "Chanter", 1, 1));
        await _t.Members().UnregisterAsync(TestDb.Guild, Bob);

        Assert.False((await _t.EventsSvc().RespondAsync(TestDb.Guild, ev.Id, Bob, SignupStatus.SignedUp)).Ok);

        Assert.True((await _t.EventsSvc().CloseAsync(TestDb.Guild, ev.Id, Lead)).Ok);
        Assert.False((await _t.EventsSvc().RespondAsync(TestDb.Guild, ev.Id, Alice, SignupStatus.SignedUp)).Ok);
        Assert.Empty(await _t.EventsSvc().ListOpenAsync(TestDb.Guild));

        Assert.True((await _t.EventsSvc().ReopenAsync(TestDb.Guild, ev.Id, Lead)).Ok);
        Assert.True((await _t.EventsSvc().RespondAsync(TestDb.Guild, ev.Id, Alice, SignupStatus.SignedUp)).Ok);
    }

    public void Dispose() => _t.Dispose();
}
