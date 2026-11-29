using Syncyapper.Data;
using Syncyapper.Services;

namespace Syncyapper.Tests;

public sealed class PartyServiceTests : IDisposable
{
    private readonly TestDb _t = new();
    private const ulong Lead = 1, Alice = 2, Bob = 3, Carl = 4;
    private int _eventId;

    private async Task Setup(params (ulong user, SignupStatus status)[] people)
    {
        var ev = await _t.EventsSvc().CreateAsync(TestDb.Guild, Lead, "A", "<t:1795871220>", null, 9);
        _eventId = ev.Value!.Id;
        foreach (var (user, status) in people)
        {
            await _t.Members().RegisterAsync(TestDb.Guild, user, new ProfileInput($"U{user}", "Cleric", 1, 1));
            await _t.EventsSvc().RespondAsync(TestDb.Guild, _eventId, user, status);
        }
    }

    private async Task<Signup> SignupOf(ulong user) =>
        (await _t.Parties().GetEventAsync(TestDb.Guild, _eventId))!.Signups.Single(s => s.Member.DiscordUserId == user);

    [Fact]
    public async Task Assign_places_signed_up_and_tentative_but_not_declined()
    {
        await Setup((Alice, SignupStatus.SignedUp), (Bob, SignupStatus.Tentative), (Carl, SignupStatus.Declined));
        var p = _t.Parties();

        Assert.True((await p.AssignAsync(TestDb.Guild, _eventId, Lead, Alice, 0, 0)).Ok);
        Assert.True((await p.AssignAsync(TestDb.Guild, _eventId, Lead, Bob, 1, 4)).Ok);
        Assert.False((await p.AssignAsync(TestDb.Guild, _eventId, Lead, Carl, 0, 1)).Ok);
        Assert.Equal((0, 0), ((await SignupOf(Alice)).PartyIndex, (await SignupOf(Alice)).SlotIndex));
        Assert.Equal("P2 Cleric (#5)", p.SlotName(1, 4));
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(0, 5)]
    [InlineData(-1, 0)]
    public async Task Assign_rejects_positions_outside_layout(int party, int slot)
    {
        await Setup((Alice, SignupStatus.SignedUp));
        Assert.False((await _t.Parties().AssignAsync(TestDb.Guild, _eventId, Lead, Alice, party, slot)).Ok);
    }

    [Fact]
    public async Task Assign_into_taken_slot_swaps()
    {
        await Setup((Alice, SignupStatus.SignedUp), (Bob, SignupStatus.SignedUp));
        var p = _t.Parties();
        await p.AssignAsync(TestDb.Guild, _eventId, Lead, Alice, 0, 0);
        await p.AssignAsync(TestDb.Guild, _eventId, Lead, Bob, 0, 1);

        var r = await p.AssignAsync(TestDb.Guild, _eventId, Lead, Bob, 0, 0);

        Assert.True(r.Ok, r.Error);
        Assert.Equal(Alice, r.Value!.Displaced!.DiscordUserId);
        Assert.Equal(0, (await SignupOf(Bob)).SlotIndex);
        Assert.Equal(1, (await SignupOf(Alice)).SlotIndex);
    }

    [Fact]
    public async Task Assign_into_taken_slot_from_unassigned_bumps_occupant_out()
    {
        await Setup((Alice, SignupStatus.SignedUp), (Bob, SignupStatus.SignedUp));
        var p = _t.Parties();
        await p.AssignAsync(TestDb.Guild, _eventId, Lead, Alice, 0, 0);

        await p.AssignAsync(TestDb.Guild, _eventId, Lead, Bob, 0, 0);

        Assert.Null((await SignupOf(Alice)).PartyIndex);
    }

    [Fact]
    public async Task Declining_removes_party_slot_tentative_keeps_it()
    {
        await Setup((Alice, SignupStatus.SignedUp));
        await _t.Parties().AssignAsync(TestDb.Guild, _eventId, Lead, Alice, 0, 2);

        await _t.EventsSvc().RespondAsync(TestDb.Guild, _eventId, Alice, SignupStatus.Tentative);
        Assert.Equal(2, (await SignupOf(Alice)).SlotIndex);

        await _t.EventsSvc().RespondAsync(TestDb.Guild, _eventId, Alice, SignupStatus.Declined);
        Assert.Null((await SignupOf(Alice)).SlotIndex);
    }

    [Fact]
    public async Task Unassign_and_clear()
    {
        await Setup((Alice, SignupStatus.SignedUp), (Bob, SignupStatus.SignedUp));
        var p = _t.Parties();
        await p.AssignAsync(TestDb.Guild, _eventId, Lead, Alice, 0, 0);
        await p.AssignAsync(TestDb.Guild, _eventId, Lead, Bob, 0, 1);

        Assert.True((await p.UnassignAsync(TestDb.Guild, _eventId, Lead, Alice)).Ok);
        Assert.False((await p.UnassignAsync(TestDb.Guild, _eventId, Lead, Alice)).Ok);
        Assert.True((await p.ClearAsync(TestDb.Guild, _eventId, Lead)).Ok);
        Assert.Null((await SignupOf(Bob)).PartyIndex);
    }

    [Fact]
    public async Task Positions_removed_from_config_count_as_unassigned()
    {
        await Setup((Alice, SignupStatus.SignedUp));
        await _t.Parties().AssignAsync(TestDb.Guild, _eventId, Lead, Alice, 1, 0);

        _t.Sanctuary.Parties.RemoveAt(1);

        Assert.False(_t.Parties().IsPlaced(await SignupOf(Alice)));
    }

    public void Dispose() => _t.Dispose();
}
