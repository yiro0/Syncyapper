using Syncyapper.Data;
using Syncyapper.Services;

namespace Syncyapper.Tests;

public sealed class EventBoardTests : IDisposable
{
    private readonly TestDb _t = new();
    private const ulong Lead = 1;

    private async Task<SanctuaryEvent> EventWith(int people, int placed)
    {
        var ev = (await _t.EventsSvc().CreateAsync(TestDb.Guild, Lead, "Sanctuary A", "<t:1795871220>", "Bring potions", 9)).Value!;
        for (var i = 0; i < people; i++)
        {
            var user = (ulong)(100 + i);
            await _t.Members().RegisterAsync(TestDb.Guild, user, new ProfileInput($"Char{i}", "Cleric", 1000 + i, 500));
            await _t.EventsSvc().RespondAsync(TestDb.Guild, ev.Id, user, (i % 5) switch { 3 => SignupStatus.Tentative, 4 => SignupStatus.Declined, _ => SignupStatus.SignedUp });
            if (i < placed) await _t.Parties().AssignAsync(TestDb.Guild, ev.Id, Lead, user, i / 5 % 2, i % 5);
        }
        return (await _t.Parties().GetEventAsync(TestDb.Guild, ev.Id))!;
    }

    [Fact]
    public async Task Post_shows_parties_unassigned_tentative_declined()
    {
        var ev = await EventWith(people: 10, placed: 3);
        var embed = _t.Board().BuildEmbed(ev);

        var names = embed.Fields.Select(f => f.Name).ToList();
        Assert.Equal(["P1 (3/5)", "P2 (0/5)", "Signed up – unassigned (3)", "Tentative – unassigned (2)", "Declined (2)"], names);
        Assert.Contains("Char0", embed.Fields[0].Value);
        Assert.Contains("Tank", embed.Fields[0].Value);
        Assert.Contains("6 signed up", embed.Footer!.Value.Text);
    }

    [Fact]
    public async Task Post_shows_where_to_meet()
    {
        var with = (await _t.EventsSvc().CreateAsync(TestDb.Guild, Lead, "A", "<t:1795871220:t>", null, 9, voiceChannelId: 77)).Value!;
        var without = (await _t.EventsSvc().CreateAsync(TestDb.Guild, Lead, "A", "<t:1795871220:t>", null, 9)).Value!;

        Assert.Contains("<#77>", _t.Board().BuildEmbed(with).Description);
        Assert.DoesNotContain("<#", _t.Board().BuildEmbed(without).Description);
    }

    [Fact]
    public async Task Huge_roster_still_fits_discord_limits()
    {
        var ev = await EventWith(people: 300, placed: 10);
        var embed = _t.Board().BuildEmbed(ev);
        var view = _t.Board().BuildPartyView(ev);

        Assert.True(embed.Length <= 6000);
        Assert.True(view.Length <= 6000);
        Assert.All(embed.Fields, f => Assert.True(f.Value.Length <= 1024));
    }

    public void Dispose() => _t.Dispose();
}
