using System.Net;
using Discord.Net;
using Syncyapper.Bot;
using Syncyapper.Data;
using Syncyapper.Services;

namespace Syncyapper.Tests;

/// <summary>Event posts catch up with the database after an edit didn't reach Discord.</summary>
public sealed class PostSyncTests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly FakeNotifier _n = new();
    private const ulong Lead = 1;

    private string In(double hours) => $"<t:{Unix(hours)}>";
    private long Unix(double hours) => _t.Clock.Now.AddHours(hours).ToUnixTimeSeconds();

    private async Task<SanctuaryEvent> NewEvent(double hours = 48, ulong message = 55, ulong guild = TestDb.Guild)
    {
        var ev = (await _t.EventsSvc().CreateAsync(guild, Lead, "Ludra", In(hours), null, 9)).Value!;
        if (message != 0) await _t.EventsSvc().SetPostAsync(ev.Id, ev.ChannelId, message, PostStyle.V1);
        return ev;
    }

    [Fact]
    public async Task Post_that_missed_a_reschedule_is_fixed_once_discord_is_back()
    {
        var ev = await NewEvent();
        _n.Edit = EditResult.Failed;
        var moved = (await _t.EventsSvc().RescheduleAsync(TestDb.Guild, ev.Id, Lead, In(47))).Value!;
        Assert.False(await _t.Posts(_n).RefreshAsync(moved));

        await _t.Sync(_n).RunAsync();
        Assert.Empty(_n.Edits);

        _n.Edit = EditResult.Done;
        await _t.Sync(_n).RunAsync();
        Assert.Equal(55ul, Assert.Single(_n.Edits).Message);
        Assert.Contains($"<t:{Unix(47)}:F>", _n.Edits[0].Description);

        await _t.Sync(_n).RunAsync();
        Assert.Single(_n.Edits);
    }

    [Fact]
    public async Task Retried_post_shows_the_latest_data()
    {
        var ev = await NewEvent();
        _n.Edit = EditResult.Failed;
        await _t.Posts(_n).RefreshAsync(ev);
        await _t.EventsSvc().RescheduleAsync(TestDb.Guild, ev.Id, Lead, In(30));
        _n.Edit = EditResult.Done;

        await _t.Sync(_n).RunAsync();

        Assert.Contains($"<t:{Unix(30)}:F>", Assert.Single(_n.Edits).Description);
    }

    [Fact]
    public async Task Post_updated_by_something_else_is_not_retried()
    {
        var ev = await NewEvent();
        _n.Edit = EditResult.Failed;
        await _t.Posts(_n).RefreshAsync(ev);
        _n.Edit = EditResult.Done;
        Assert.True(await _t.Posts(_n).RefreshAsync(ev));

        await _t.Sync(_n).RunAsync();

        Assert.Single(_n.Edits);
    }

    [Fact]
    public async Task Post_that_was_deleted_or_is_out_of_reach_is_not_retried()
    {
        var ev = await NewEvent();
        _n.Edit = EditResult.Rejected;
        Assert.False(await _t.Posts(_n).RefreshAsync(ev));
        _n.Edit = EditResult.Done;

        await _t.Sync(_n).RunAsync();

        Assert.Empty(_n.Edits);
    }

    [Fact]
    public async Task After_connecting_every_current_post_is_updated_once()
    {
        _t.Events.ManageDaysAfterStart = 7;
        await NewEvent(1, 1);
        _t.Clock.Now = _t.Clock.Now.AddDays(9);
        await NewEvent(48, 2);
        var closed = await NewEvent(48, 3);
        await _t.EventsSvc().CloseAsync(TestDb.Guild, closed.Id, Lead);
        var cancelled = await NewEvent(48, 4);
        await _t.EventsSvc().CancelAsync(TestDb.Guild, cancelled.Id, Lead);
        await NewEvent(48, 0);
        await NewEvent(48, 6, TestDb.OtherGuild);
        _n.NotServed.Add(TestDb.OtherGuild);
        _t.Stale.AddAll();

        await _t.Sync(_n).RunAsync();
        await _t.Sync(_n).RunAsync();

        Assert.Equal(new ulong[] { 2, 3, 4 }, _n.Edits.Select(e => e.Message).Order());
    }

    [Fact]
    public async Task Failures_after_connecting_are_retried()
    {
        await NewEvent();
        _t.Stale.AddAll();
        _n.Edit = EditResult.Failed;
        await _t.Sync(_n).RunAsync();
        _n.Edit = EditResult.Done;

        await _t.Sync(_n).RunAsync();

        Assert.Single(_n.Edits);
    }

    [Fact]
    public async Task Event_without_a_post_needs_no_update()
    {
        var ev = await NewEvent(message: 0);

        Assert.True(await _t.Posts(_n).RefreshAsync(ev));
        Assert.Empty(_n.Edits);
    }

    [Fact]
    public async Task Event_that_could_not_be_posted_does_not_stay_behind()
    {
        var ev = await NewEvent(message: 0);

        await _t.EventsSvc().DiscardAsync(ev, Lead);

        Assert.Empty(_t.Db.Events.ToList());
        Assert.Contains(_t.Db.AuditEntries.ToList(), a => a.Action == "event-discarded" && a.EventId == ev.Id);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, EditResult.Rejected)]
    [InlineData(HttpStatusCode.BadRequest, EditResult.Invalid)]
    [InlineData(HttpStatusCode.Forbidden, EditResult.Rejected)]
    [InlineData(HttpStatusCode.TooManyRequests, EditResult.Failed)]
    [InlineData(HttpStatusCode.BadGateway, EditResult.Failed)]
    public void Only_refusals_are_final(HttpStatusCode code, EditResult expected) =>
        Assert.Equal(expected, DiscordNotifier.Outcome(new HttpException(code, null)));

    [Fact]
    public void Connection_problems_are_worth_a_retry()
    {
        Assert.Equal(EditResult.Failed, DiscordNotifier.Outcome(new HttpRequestException()));
        Assert.Equal(EditResult.Failed, DiscordNotifier.Outcome(new TimeoutException()));
        Assert.Equal(EditResult.Failed, DiscordNotifier.Outcome(new TaskCanceledException()));
    }

    public void Dispose() => _t.Dispose();
}
