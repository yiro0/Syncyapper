using Syncyapper.Data;
using Syncyapper.Services;

namespace Syncyapper.Tests;

public sealed class CharacterPostTests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly FakeNotifier _n = new();
    private const ulong Lead = 1, Alice = 2, Bob = 3;

    private async Task<int> NewEvent(double hoursAhead, ulong message)
    {
        var time = $"<t:{_t.Clock.Now.AddHours(hoursAhead).ToUnixTimeSeconds()}>";
        var ev = (await _t.EventsSvc().CreateAsync(TestDb.Guild, Lead, "Ludra", time, null, 9)).Value!;
        await _t.EventsSvc().SetPostAsync(ev.Id, 9, message, PostStyle.V2);
        return ev.Id;
    }

    private Task Yes(int id, ulong user) => _t.EventsSvc().RespondAsync(TestDb.Guild, id, user, SignupStatus.SignedUp);

    [Fact]
    public async Task New_cp_shows_on_the_posts_of_upcoming_events_with_that_character()
    {
        var alice = (await _t.Members().RegisterAsync(TestDb.Guild, Alice, new ProfileInput("Aly", "Cleric", 2000, null))).Value!;
        await _t.Members().RegisterAsync(TestDb.Guild, Bob, new ProfileInput("Bo", "Chanter", null, null));
        var open = await NewEvent(48, 50);
        var closed = await NewEvent(72, 51);
        var cancelled = await NewEvent(96, 52);
        var started = await NewEvent(6, 53);
        var without = await NewEvent(48, 54);
        foreach (var id in new[] { open, closed, cancelled, started }) await Yes(id, Alice);
        await Yes(without, Bob);
        await _t.EventsSvc().CloseAsync(TestDb.Guild, closed, Lead);
        await _t.EventsSvc().CancelAsync(TestDb.Guild, cancelled, Lead);
        _t.Clock.Now = _t.Clock.Now.AddHours(7);

        await _t.Members().UpdateAsync(TestDb.Guild, Alice, new ProfileInput(null, null, 3210, null));
        Assert.True(await _t.Posts(_n).RefreshCharacterAsync(alice.Id));

        Assert.Equal([50ul, 51ul], _n.Edits.Select(e => e.Message).Order());
        Assert.All(_n.Edits, e => Assert.Contains("CP 3.2k", e.Description));
    }

    [Fact]
    public async Task Another_character_of_the_same_person_does_not_touch_the_post()
    {
        var main = (await _t.Members().RegisterAsync(TestDb.Guild, Alice, new ProfileInput("Aly", "Cleric", null, null))).Value!;
        var alt = (await _t.Members().RegisterAsync(TestDb.Guild, Alice, new ProfileInput("Alt", "Chanter", null, null))).Value!;
        await Yes(await NewEvent(48, 50), Alice);

        Assert.Equal([], await _t.EventsSvc().UpcomingWithAsync(alt.Id));
        Assert.Single(await _t.EventsSvc().UpcomingWithAsync(main.Id));
    }

    public void Dispose() => _t.Dispose();
}
