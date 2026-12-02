using Discord;
using Syncyapper.Data;
using Syncyapper.Services;

namespace Syncyapper.Tests;

/// <summary>Posts in both styles: switching between them, and what happens when Discord doesn't accept V2.</summary>
public sealed class EventPostsTests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly FakeNotifier _n = new();
    private const ulong Lead = 1, Alice = 2;

    private EventPosts Posts => _t.Posts(_n);

    private async Task<SanctuaryEvent> NewEvent(double hours = 48)
    {
        var time = $"<t:{_t.Clock.Now.AddHours(hours).ToUnixTimeSeconds()}>";
        return (await _t.EventsSvc().CreateAsync(TestDb.Guild, Lead, "Ludra", time, "Bring potions", 9)).Value!;
    }

    private async Task<SanctuaryEvent> PostedV1()
    {
        var ev = await NewEvent();
        await _t.EventsSvc().SetPostAsync(ev.Id, 9, 55, PostStyle.V1);
        return ev;
    }

    private async Task<SanctuaryEvent> PostedV2()
    {
        var ev = await NewEvent();
        await Posts.PublishAsync(ev);
        Assert.Equal(PostStyle.V2, _n.Sent.Single().Style);
        return ev;
    }

    private async Task<(ulong Message, PostStyle Style)> Saved(SanctuaryEvent ev)
    {
        var now = (await _t.EventsSvc().GetFreshAsync(ev.Id))!;
        return (now.MessageId, now.PostStyle);
    }

    private async Task PlaceAlice(SanctuaryEvent ev)
    {
        await _t.Members().RegisterAsync(TestDb.Guild, Alice, new ProfileInput("Aly", "Cleric", 1000, null));
        await _t.EventsSvc().RespondAsync(TestDb.Guild, ev.Id, Alice, SignupStatus.SignedUp);
        await _t.Parties().AssignAsync(TestDb.Guild, ev.Id, Lead, Alice, 1, 4);
    }

    [Fact]
    public async Task New_event_is_posted_as_v2()
    {
        var ev = await PostedV2();

        Assert.Equal((_n.Sent[0].Message, PostStyle.V2), await Saved(ev));
        Assert.Contains("Bring potions", _n.Sent[0].Text);
    }

    [Fact]
    public async Task New_event_is_posted_as_v1_when_discord_does_not_accept_v2()
    {
        _n.NoV2 = true;
        var ev = await NewEvent();

        Assert.Equal(EditResult.Done, await Posts.PublishAsync(ev));

        Assert.Equal((_n.Sent.Single().Message, PostStyle.V1), await Saved(ev));
    }

    [Fact]
    public async Task Old_post_becomes_v2_in_place()
    {
        var ev = await PostedV1();

        Assert.True(await Posts.RefreshAsync(ev));

        Assert.Equal((55ul, PostStyle.V2), (_n.Edits.Single().Message, _n.Edits.Single().Style));
        Assert.Equal((55ul, PostStyle.V2), await Saved(ev));
        Assert.Empty(_n.Sent);
    }

    [Fact]
    public async Task Old_post_stays_v1_and_up_to_date_when_it_cannot_become_v2()
    {
        _n.NoV2 = true;
        var ev = await PostedV1();

        Assert.True(await Posts.RefreshAsync(ev));
        Assert.True(await Posts.RefreshAsync(ev));

        Assert.All(_n.Edits, e => Assert.Equal(PostStyle.V1, e.Style));
        Assert.Equal(2, _n.Edits.Count);
        Assert.Equal((55ul, PostStyle.V1), await Saved(ev));
        Assert.False(_t.Stale.MayUpgrade(ev.Id));
    }

    [Fact]
    public async Task Unreachable_discord_does_not_count_as_refusing_v2()
    {
        var ev = await PostedV1();
        _n.Edit = EditResult.Failed;

        Assert.False(await Posts.RefreshAsync(ev));

        Assert.True(_t.Stale.MayUpgrade(ev.Id));
        Assert.Equal((55ul, PostStyle.V1), await Saved(ev));
        Assert.NotEmpty(_t.Stale.Snapshot());
    }

    [Fact]
    public async Task Setting_the_style_back_to_v1_sends_v2_posts_again_with_everything_in_them()
    {
        var ev = await PostedV2();
        await PlaceAlice(ev);
        var old = _n.Sent[0].Message;
        _t.PostOpt.Style = PostStyle.V1;

        Assert.True(await Posts.RefreshAsync(ev));

        var sent = _n.Sent[^1];
        Assert.Equal((2, 9ul, PostStyle.V1), (_n.Sent.Count, sent.Channel, sent.Style));
        Assert.Equal((sent.Message, PostStyle.V1), await Saved(ev));
        Assert.Equal([old], _n.Deleted);
        Assert.Contains("P2 (1/5)", sent.Text);
        Assert.Contains("Aly", sent.Text);

        await Posts.RefreshAsync(ev);
        Assert.Equal(2, _n.Sent.Count);
    }

    [Fact]
    public async Task V2_post_that_discord_stops_accepting_is_sent_again_as_v1_once()
    {
        var ev = await PostedV2();
        _n.NoV2 = true;

        Assert.True(await Posts.RefreshAsync(ev));
        Assert.True(await Posts.RefreshAsync(ev));

        Assert.Equal([PostStyle.V2, PostStyle.V1], _n.Sent.Select(s => s.Style));
        Assert.Equal(PostStyle.V1, (await Saved(ev)).Style);
    }

    [Fact]
    public async Task Old_message_is_kept_when_the_new_one_cannot_be_sent()
    {
        var ev = await PostedV2();
        _t.PostOpt.Style = PostStyle.V1;
        _n.Edit = EditResult.Failed;

        Assert.False(await Posts.RefreshAsync(ev));

        Assert.Empty(_n.Deleted);
        Assert.Equal((_n.Sent[0].Message, PostStyle.V2), await Saved(ev));
    }

    [Fact]
    public async Task Cancelled_and_started_events_are_not_sent_again()
    {
        var cancelled = await PostedV2();
        await _t.EventsSvc().CancelAsync(TestDb.Guild, cancelled.Id, Lead);
        _n.Sent.Clear();
        var started = await PostedV2();
        _n.Sent.Clear();
        _t.PostOpt.Style = PostStyle.V1;

        Assert.True(await Posts.RefreshAsync(cancelled));
        _t.Clock.Now = _t.Clock.Now.AddHours(50);
        Assert.True(await Posts.RefreshAsync(started));

        Assert.Empty(_n.Sent);
        Assert.Equal([PostStyle.V2, PostStyle.V2], _n.Edits.Select(e => e.Style));
    }

    [Fact]
    public async Task Repost_moves_the_event_to_a_new_message_and_channel()
    {
        var ev = await PostedV2();
        var old = _n.Sent[0].Message;

        Assert.Equal(EditResult.Done, await Posts.RepostAsync(ev, channelId: 10));

        Assert.Equal((10ul, PostStyle.V2), (_n.Sent[^1].Channel, _n.Sent[^1].Style));
        Assert.Equal([old], _n.Deleted);
        Assert.Equal(10ul, (await _t.EventsSvc().GetFreshAsync(ev.Id))!.ChannelId);
    }

    [Fact]
    public async Task Repost_can_force_v1_and_gives_v2_another_chance()
    {
        var ev = await PostedV1();
        _t.Stale.ForbidUpgrade(ev.Id);

        await Posts.RepostAsync(ev, style: PostStyle.V1);

        Assert.Equal(PostStyle.V1, _n.Sent.Single().Style);
        Assert.True(_t.Stale.MayUpgrade(ev.Id));
    }

    [Fact]
    public async Task Update_always_shows_the_newest_data_even_from_an_older_copy_of_the_event()
    {
        var ev = await PostedV2();
        var older = (await _t.EventsSvc().GetFreshAsync(ev.Id))!;
        await PlaceAlice(ev);

        await Posts.RefreshAsync(older);

        Assert.Contains("Aly", _n.Edits.Single().Description);
    }

    [Fact]
    public async Task V2_post_has_the_parties_under_each_other_and_the_buttons()
    {
        var ev = await NewEvent();
        await PlaceAlice(ev);
        var card = Assert.IsType<ContainerComponent>(Assert.Single(_t.Board().BuildV2((await _t.EventsSvc().GetFreshAsync(ev.Id))!).Components));

        var texts = card.Components.OfType<TextDisplayComponent>().Select(d => d.Content).ToList();
        Assert.StartsWith("## Ludra", texts[0]);
        Assert.StartsWith("### P1 (0/5)", texts[1]);
        Assert.StartsWith("### P2 (1/5)", texts[2]);
        Assert.Equal(5, texts[2].Split('\n').Skip(1).Count());
        Assert.Equal(["Yes", "No", "Manage"], card.Components.OfType<ActionRowComponent>().Single().Components.OfType<ButtonComponent>().Select(b => b.Label));
    }

    [Fact]
    public async Task Huge_v2_post_fits_discord_limits()
    {
        var ev = await NewEvent();
        for (var i = 0; i < 300; i++)
        {
            await _t.Members().RegisterAsync(TestDb.Guild, (ulong)(100 + i), new ProfileInput($"Char{i}", "Cleric", 1000, 500));
            await _t.EventsSvc().RespondAsync(TestDb.Guild, ev.Id, (ulong)(100 + i), SignupStatus.SignedUp);
        }

        var text = FakeNotifier.TextOf(new PostContent(_t.Board().BuildV2((await _t.EventsSvc().GetFreshAsync(ev.Id))!)));

        Assert.InRange(text.Length, 1000, 4010);
        Assert.Contains("300 yes", text);
    }

    public void Dispose() => _t.Dispose();
}
