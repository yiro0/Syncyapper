using Microsoft.EntityFrameworkCore;
using Syncyapper.Data;
using Syncyapper.Services;

namespace Syncyapper.Tests;

public sealed class CharacterTests : IDisposable
{
    private readonly TestDb _t = new();
    private const ulong Lead = 1, Alice = 2, Bob = 3;

    public CharacterTests()
    {
        _t.Profile.MaxCharacters = 3;
        _t.Servers.Add(new GameServer { Name = "Siel", Tag = "SIE" });
        _t.Servers.Add(new GameServer { Name = "Ludra", Tag = "LUD" });
    }

    private Task<Result<Character>> Register(string name, string? server = "Siel", string cls = "Cleric", ulong user = Alice) =>
        _t.Members().RegisterAsync(TestDb.Guild, user, new ProfileInput(name, cls, 100, 100, server));

    private async Task<SanctuaryEvent> Event() =>
        (await _t.EventsSvc().CreateAsync(TestDb.Guild, Lead, "A", "<t:1795871220>", null, 9)).Value!;

    private Task<Result<SanctuaryEvent>> Respond(SanctuaryEvent ev, SignupStatus status, int? character = null) =>
        _t.EventsSvc().RespondAsync(TestDb.Guild, ev.Id, Alice, status, character);

    private async Task<string[]> Names() =>
        (await _t.Members().CharactersAsync(TestDb.Guild, Alice)).Select(c => c.Name).ToArray();

    [Theory]
    [InlineData("Siel")]
    [InlineData("siel")]
    [InlineData("SIE")]
    [InlineData("[sie]")]
    public async Task Game_server_can_be_typed_as_name_or_tag(string typed)
    {
        var r = await Register("Yiro", typed);

        Assert.True(r.Ok, r.Error);
        Assert.Equal("Yiro [SIE]", r.Value!.FullName);
    }

    [Theory]
    [InlineData("Nowhere")]
    [InlineData("")]
    [InlineData(null)]
    public async Task Unknown_or_missing_game_server_is_rejected(string? typed)
    {
        Assert.False((await Register("Yiro", typed)).Ok);
        Assert.Empty(_t.Db.Characters);
    }

    [Fact]
    public async Task Cp_and_gs_are_optional_but_the_rest_is_required()
    {
        var svc = _t.Members();

        Assert.False((await svc.RegisterAsync(TestDb.Guild, Alice, new ProfileInput(null, "Cleric", null, null, "Siel"))).Ok);
        Assert.False((await svc.RegisterAsync(TestDb.Guild, Alice, new ProfileInput("One", null, null, null, "Siel"))).Ok);
        Assert.False((await svc.RegisterAsync(TestDb.Guild, Alice, new ProfileInput("One", "Cleric", null, null))).Ok);

        var r = await svc.RegisterAsync(TestDb.Guild, Alice, new ProfileInput("One", "Cleric", null, null, "Siel"));
        Assert.True(r.Ok, r.Error);
        Assert.Equal((null, null), (r.Value!.CombatPower, r.Value.GearScore));
    }

    [Fact]
    public async Task Private_stats_are_not_shown_on_the_post_or_in_the_log()
    {
        await _t.Members().RegisterAsync(TestDb.Guild, Alice, new ProfileInput("One", "Cleric", null, null, "Siel"));
        var ev = await Event();
        await Respond(ev, SignupStatus.SignedUp);

        Assert.DoesNotContain("CP", string.Join("\n", _t.Board().BuildEmbed(ev).Fields.Select(f => f.Value)));
        Assert.DoesNotContain(_t.Db.AuditEntries.ToList(), a => a.Details?.Contains("CP") == true || a.Details?.Contains("GS") == true);
    }

    [Fact]
    public async Task Hiding_stats_removes_them_without_logging_their_values()
    {
        var svc = _t.Members();
        await svc.RegisterAsync(TestDb.Guild, Alice, new ProfileInput("One", "Cleric", 1234, 567, "Siel"));
        _t.Db.AuditEntries.RemoveRange(_t.Db.AuditEntries);
        await _t.Db.SaveChangesAsync();

        var r = await svc.HideStatsAsync(TestDb.Guild, Alice, null);

        Assert.True(r.Ok, r.Error);
        Assert.Equal((null, null), (r.Value!.CombatPower, r.Value.GearScore));
        Assert.DoesNotContain(_t.Db.AuditEntries.ToList(), a => a.Details?.Contains("1.2k") == true || a.Details?.Contains("567") == true);
    }

    [Fact]
    public async Task Hiding_stats_only_works_on_own_characters()
    {
        await Register("One");
        var bobs = (await Register("Bobs", user: Bob)).Value!;

        Assert.False((await _t.Members().HideStatsAsync(TestDb.Guild, Alice, bobs.Id)).Ok);
        Assert.Equal(100, bobs.CombatPower);
    }

    [Fact]
    public async Task First_character_is_default_and_later_ones_are_not()
    {
        await Register("One");
        await Register("Two");

        var all = await _t.Members().CharactersAsync(TestDb.Guild, Alice);
        Assert.Equal([("One", true), ("Two", false)], all.Select(c => (c.Name, c.IsDefault)));
        Assert.Single(_t.Db.Members);
    }

    [Fact]
    public async Task Cannot_register_more_than_the_limit()
    {
        await Register("One");
        await Register("Two");
        await Register("Three");

        var r = await Register("Four");

        Assert.False(r.Ok);
        Assert.Contains("3", r.Error);
        Assert.Equal(3, (await Names()).Length);
    }

    [Fact]
    public async Task Same_name_is_allowed_on_another_game_server_only()
    {
        await Register("One");

        Assert.False((await Register("ONE")).Ok);
        Assert.True((await Register("One", "Ludra")).Ok);
    }

    [Fact]
    public async Task Update_changes_the_default_character_unless_one_is_picked()
    {
        await Register("One");
        var two = (await Register("Two")).Value!;

        await _t.Members().UpdateAsync(TestDb.Guild, Alice, new ProfileInput(null, null, 500, null));
        await _t.Members().UpdateAsync(TestDb.Guild, Alice, new ProfileInput(null, null, 700, null), two.Id);

        var all = await _t.Members().CharactersAsync(TestDb.Guild, Alice);
        Assert.Equal([500, 700], all.Select(c => c.CombatPower));
    }

    [Fact]
    public async Task Update_cannot_rename_into_another_own_character()
    {
        await Register("One");
        var two = (await Register("Two")).Value!;

        var r = await _t.Members().UpdateAsync(TestDb.Guild, Alice, new ProfileInput("one", null, null, null), two.Id);

        Assert.False(r.Ok);
        Assert.Equal(["One", "Two"], await Names());
    }

    [Fact]
    public async Task Another_users_character_cannot_be_used()
    {
        await Register("One");
        var bobs = (await Register("Bobs", user: Bob)).Value!;
        var ev = await Event();

        Assert.False((await _t.Members().UpdateAsync(TestDb.Guild, Alice, new ProfileInput("X", null, null, null), bobs.Id)).Ok);
        Assert.False((await _t.Members().SetDefaultAsync(TestDb.Guild, Alice, bobs.Id)).Ok);
        Assert.False((await _t.Members().RemoveCharacterAsync(TestDb.Guild, Alice, bobs.Id)).Ok);
        Assert.False((await Respond(ev, SignupStatus.SignedUp, bobs.Id)).Ok);
        Assert.Empty(_t.Db.Signups);
    }

    [Fact]
    public async Task Changing_the_default_leaves_exactly_one()
    {
        await Register("One");
        var two = (await Register("Two")).Value!;

        Assert.True((await _t.Members().SetDefaultAsync(TestDb.Guild, Alice, two.Id)).Ok);

        Assert.Equal("Two", (await _t.Db.Characters.SingleAsync(c => c.IsDefault)).Name);
    }

    [Fact]
    public async Task Removing_the_default_makes_the_next_one_default()
    {
        var one = (await Register("One")).Value!;
        await Register("Two");

        Assert.True((await _t.Members().RemoveCharacterAsync(TestDb.Guild, Alice, one.Id)).Ok);

        var left = Assert.Single(await _t.Members().CharactersAsync(TestDb.Guild, Alice));
        Assert.Equal(("Two", true), (left.Name, left.IsDefault));
    }

    [Fact]
    public async Task Only_character_cannot_be_removed()
    {
        var one = (await Register("One")).Value!;

        Assert.False((await _t.Members().RemoveCharacterAsync(TestDb.Guild, Alice, one.Id)).Ok);
    }

    [Fact]
    public async Task Character_in_an_open_event_cannot_be_removed_and_closed_events_keep_it()
    {
        var one = (await Register("One")).Value!;
        await Register("Two");
        var ev = await Event();
        await Respond(ev, SignupStatus.SignedUp);

        Assert.False((await _t.Members().RemoveCharacterAsync(TestDb.Guild, Alice, one.Id)).Ok);
        await _t.EventsSvc().CloseAsync(TestDb.Guild, ev.Id, Lead);
        Assert.True((await _t.Members().RemoveCharacterAsync(TestDb.Guild, Alice, one.Id)).Ok);

        _t.Db.ChangeTracker.Clear();
        Assert.Equal("One", (await _t.EventsSvc().GetAsync(TestDb.Guild, ev.Id))!.Signups.Single().Character.Name);
    }

    [Fact]
    public async Task Removed_character_can_be_registered_again()
    {
        var one = (await Register("One")).Value!;
        await Register("Two");
        await _t.Members().RemoveCharacterAsync(TestDb.Guild, Alice, one.Id);

        Assert.True((await Register("One")).Ok);

        Assert.Equal(["One", "Two"], (await Names()).Order());
        Assert.Equal("Two", (await _t.Db.Characters.SingleAsync(c => c.IsDefault)).Name);
    }

    [Fact]
    public async Task Removed_character_cannot_be_used_to_sign_up()
    {
        var one = (await Register("One")).Value!;
        await Register("Two");
        await _t.Members().RemoveCharacterAsync(TestDb.Guild, Alice, one.Id);

        Assert.False((await Respond(await Event(), SignupStatus.SignedUp, one.Id)).Ok);
    }

    [Fact]
    public async Task Signing_up_uses_the_default_character()
    {
        await Register("One");
        var two = (await Register("Two")).Value!;
        await _t.Members().SetDefaultAsync(TestDb.Guild, Alice, two.Id);
        var ev = await Event();

        await Respond(ev, SignupStatus.SignedUp);

        Assert.Equal("Two", ev.Signups.Single().Character.Name);
    }

    [Fact]
    public async Task Character_can_be_switched_after_signing_up()
    {
        await Register("One");
        var two = (await Register("Two")).Value!;
        var ev = await Event();
        await Respond(ev, SignupStatus.SignedUp);

        var r = await Respond(ev, SignupStatus.SignedUp, two.Id);

        Assert.True(r.Ok, r.Error);
        Assert.Equal("Two", ev.Signups.Single().Character.Name);
    }

    [Fact]
    public async Task Switching_never_signs_up_someone_who_declined_or_left()
    {
        await Register("One");
        var two = (await Register("Two")).Value!;
        var ev = await Event();
        Assert.False((await _t.EventsSvc().SwitchCharacterAsync(TestDb.Guild, ev.Id, Alice, two.Id)).Ok);
        await Respond(ev, SignupStatus.Declined);
        Assert.False((await _t.EventsSvc().SwitchCharacterAsync(TestDb.Guild, ev.Id, Alice, two.Id)).Ok);
        await Respond(ev, SignupStatus.SignedUp);
        Assert.True((await _t.EventsSvc().SwitchCharacterAsync(TestDb.Guild, ev.Id, Alice, two.Id)).Ok);

        var signup = ev.Signups.Single();
        Assert.Equal((SignupStatus.SignedUp, "Two"), (signup.Status, signup.Character.Name));
    }

    [Fact]
    public async Task Answering_again_without_a_character_keeps_the_chosen_one()
    {
        await Register("One");
        var two = (await Register("Two")).Value!;
        var ev = await Event();
        await Respond(ev, SignupStatus.SignedUp, two.Id);

        Assert.False((await Respond(ev, SignupStatus.SignedUp)).Ok);
        await Respond(ev, SignupStatus.Declined);
        await Respond(ev, SignupStatus.SignedUp);

        Assert.Equal("Two", ev.Signups.Single().Character.Name);
    }

    [Fact]
    public async Task Character_removed_after_declining_is_not_used_when_signing_up_again()
    {
        var one = (await Register("One")).Value!;
        await Register("Two");
        var ev = await Event();
        await Respond(ev, SignupStatus.Declined);
        Assert.True((await _t.Members().RemoveCharacterAsync(TestDb.Guild, Alice, one.Id)).Ok);

        await Respond(ev, SignupStatus.SignedUp);

        Assert.Equal("Two", ev.Signups.Single().Character.Name);
    }

    [Theory]
    [InlineData("Cleric", 0, 4)]
    [InlineData("Gladiator", null, null)]
    public async Task Switching_keeps_the_party_slot_only_for_the_same_class(string otherClass, int? party, int? slot)
    {
        await Register("One", cls: "Cleric");
        var two = (await Register("Two", cls: otherClass)).Value!;
        var ev = await Event();
        await Respond(ev, SignupStatus.SignedUp);
        await _t.Parties().AssignAsync(TestDb.Guild, ev.Id, Lead, Alice, 0, 4);

        await Respond(ev, SignupStatus.SignedUp, two.Id);

        var signup = ev.Signups.Single();
        Assert.Equal((party, slot), (signup.PartyIndex, signup.SlotIndex));
    }

    [Fact]
    public async Task Coming_back_at_the_limit_works_with_a_known_character_and_makes_it_default()
    {
        await Register("One");
        await Register("Two");
        await Register("Three");
        await _t.Members().UnregisterAsync(TestDb.Guild, Alice);

        Assert.False((await Register("Four")).Ok);
        Assert.True((await Register("Two")).Ok);

        Assert.Equal("Two", (await _t.Db.Characters.SingleAsync(c => c.IsDefault)).Name);
    }

    [Fact]
    public async Task Character_without_a_game_server_gets_one_when_registered_again()
    {
        var member = new Member { GuildId = TestDb.Guild, DiscordUserId = Alice };
        member.Characters.Add(new Character { Name = "Old", Class = "Cleric", IsDefault = true });
        _t.Db.Members.Add(member);
        await _t.Db.SaveChangesAsync();

        var r = await Register("Old");

        Assert.True(r.Ok, r.Error);
        Assert.Equal("Old [SIE]", Assert.Single(await _t.Members().CharactersAsync(TestDb.Guild, Alice)).FullName);
    }

    [Fact]
    public async Task Post_shows_the_chosen_character_with_its_server()
    {
        await Register("One");
        var two = (await Register("Two", "Ludra")).Value!;
        var ev = await Event();

        await Respond(ev, SignupStatus.SignedUp, two.Id);

        var post = string.Join("\n", _t.Board().BuildEmbed(ev).Fields.Select(f => f.Value));
        Assert.Contains("Two [LUD]", post);
        Assert.DoesNotContain("One", post);
    }

    public void Dispose() => _t.Dispose();
}
