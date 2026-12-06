using Microsoft.EntityFrameworkCore;
using Syncyapper.Data;
using Syncyapper.Services;

namespace Syncyapper.Tests;

public sealed class MemberServiceTests : IDisposable
{
    private readonly TestDb _t = new();
    private const ulong User = 111;

    [Fact]
    public async Task Register_stores_profile_with_canonical_class_and_audits()
    {
        var r = await _t.Members().RegisterAsync(TestDb.Guild, User, new ProfileInput("  Yiro ", "cleric", 1200, 500));

        Assert.True(r.Ok, r.Error);
        var c = await _t.Db.Characters.Include(x => x.Member).SingleAsync();
        Assert.Equal(("Yiro", "Cleric", 1200, 500, true, true), (c.Name, c.Class, c.CombatPower, c.GearScore, c.IsDefault, c.Member.IsRegistered));
        Assert.Contains(_t.Db.AuditEntries, a => a.Action == "register" && a.ActorUserId == User);
    }

    [Theory]
    [InlineData("Yiro", "Wizard", 100, 100, "Unknown class")]
    [InlineData("WayTooLongName", "Cleric", 100, 100, "Character name")]
    [InlineData("Yiro", "Cleric", 99999, 100, "Combat power")]
    [InlineData("Yiro", "Cleric", 100, 99999, "Gear score")]
    public async Task Register_rejects_values_outside_config(string name, string cls, int cp, int gs, string expected)
    {
        var r = await _t.Members().RegisterAsync(TestDb.Guild, User, new ProfileInput(name, cls, cp, gs));

        Assert.False(r.Ok);
        Assert.Contains(expected, r.Error);
        Assert.Empty(_t.Db.Members);
    }

    [Fact]
    public async Task Registering_the_same_character_twice_fails()
    {
        var svc = _t.Members();
        await svc.RegisterAsync(TestDb.Guild, User, new ProfileInput("Yiro", "Cleric", 1, 1));
        var r = await svc.RegisterAsync(TestDb.Guild, User, new ProfileInput("Yiro", "Cleric", 1, 1));
        Assert.False(r.Ok);
    }

    [Fact]
    public async Task Update_changes_only_given_fields()
    {
        var svc = _t.Members();
        await svc.RegisterAsync(TestDb.Guild, User, new ProfileInput("Yiro", "Cleric", 1000, 400));

        var r = await svc.UpdateAsync(TestDb.Guild, User, new ProfileInput(null, null, 1500, null));

        Assert.True(r.Ok, r.Error);
        Assert.Equal(("Yiro", "Cleric", 1500, 400), (r.Value!.Name, r.Value.Class, r.Value.CombatPower, r.Value.GearScore));
    }

    [Fact]
    public async Task Update_requires_registration()
    {
        var r = await _t.Members().UpdateAsync(TestDb.Guild, User, new ProfileInput("X", null, null, null));
        Assert.False(r.Ok);
    }

    [Fact]
    public async Task Unregister_leaves_open_events_only_and_blocks_update_until_reregister()
    {
        var svc = _t.Members();
        await svc.RegisterAsync(TestDb.Guild, User, new ProfileInput("Yiro", "Cleric", 1, 1));
        var member = await _t.Db.Members.SingleAsync();
        var character = member.Characters.Single();
        var open = new SanctuaryEvent { Sanctuary = "A", Status = EventStatus.Open };
        var closed = new SanctuaryEvent { Sanctuary = "B", Status = EventStatus.Closed };
        _t.Db.Events.AddRange(open, closed);
        _t.Db.Signups.AddRange(
            new Signup { Event = open, Member = member, Character = character, Status = SignupStatus.SignedUp },
            new Signup { Event = closed, Member = member, Character = character, Status = SignupStatus.SignedUp });
        await _t.Db.SaveChangesAsync();

        var r = await svc.UnregisterAsync(TestDb.Guild, User);

        Assert.True(r.Ok, r.Error);
        Assert.Equal([open.Id], r.Value);
        Assert.Single(_t.Db.Signups, s => s.EventId == closed.Id);
        Assert.False((await svc.UpdateAsync(TestDb.Guild, User, new ProfileInput("Z", null, null, null))).Ok);

        var again = await svc.RegisterAsync(TestDb.Guild, User, new ProfileInput("Yiro", "Chanter", 2, 2));
        Assert.True(again.Ok, again.Error);
        Assert.Single(_t.Db.Members);
        Assert.Contains(_t.Db.AuditEntries, a => a.Action == "re-register");
    }

    [Fact]
    public async Task Verbose_entries_skipped_when_verbose_off()
    {
        _t.Audit.Verbose = false;
        var svc = _t.Members();
        await svc.RegisterAsync(TestDb.Guild, User, new ProfileInput("Yiro", "Cleric", 1, 1));
        await svc.UpdateAsync(TestDb.Guild, User, new ProfileInput(null, null, 2, null));

        Assert.DoesNotContain(_t.Db.AuditEntries, a => a.Action == "profile-update");
        Assert.Contains(_t.Db.AuditEntries, a => a.Action == "register");
    }

    public void Dispose() => _t.Dispose();
}
