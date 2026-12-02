using Discord;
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
            await _t.EventsSvc().RespondAsync(TestDb.Guild, ev.Id, user, i % 5 == 4 ? SignupStatus.Declined : SignupStatus.SignedUp);
            if (i < placed) await _t.Parties().AssignAsync(TestDb.Guild, ev.Id, Lead, user, i / 5 % 2, i % 5);
        }
        return (await _t.Parties().GetEventAsync(TestDb.Guild, ev.Id))!;
    }

    [Fact]
    public async Task Post_shows_parties_unassigned_and_no()
    {
        var ev = await EventWith(people: 10, placed: 3);
        var embed = _t.Board().BuildEmbed(ev);

        var names = embed.Fields.Select(f => f.Name).ToList();
        Assert.Equal(["P1 (3/5)", "P2 (0/5)", "Yes – unassigned (5)", "No (2)"], names);
        Assert.Contains("Char0", embed.Fields[0].Value);
        Assert.Contains("Tank", embed.Fields[0].Value);
        Assert.Contains("8 yes", embed.Footer!.Value.Text);
    }

    [Fact]
    public async Task V2_post_has_a_line_under_the_header_and_each_party_only()
    {
        var ev = await EventWith(people: 10, placed: 3);

        var card = _t.Board().BuildV2(ev).Components.OfType<ContainerComponent>().Single().Components.ToList();
        var kinds = card.Select(c => c is SeparatorComponent ? "line" : c is TextDisplayComponent ? "text" : "row").ToList();

        Assert.Equal(["text", "line", "text", "line", "text", "line"], kinds.Take(6));
        Assert.DoesNotContain("line", kinds.Skip(6));
        Assert.Equal("row", kinds[^1]);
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
    public async Task Post_has_yes_no_and_manage_buttons()
    {
        var buttons = Buttons(await EventWith(people: 0, placed: 0));

        Assert.Equal([("Yes", ButtonStyle.Success, false), ("No", ButtonStyle.Danger, false), ("Manage", ButtonStyle.Secondary, false)], buttons);
    }

    [Fact]
    public async Task Yes_and_no_are_disabled_when_sign_ups_are_closed_but_manage_is_not()
    {
        var ev = await EventWith(people: 0, placed: 0);
        await _t.EventsSvc().CloseAsync(TestDb.Guild, ev.Id, Lead);

        Assert.Equal([true, true, false], Buttons(ev).Select(b => b.Disabled));
    }

    private List<(string Label, ButtonStyle Style, bool Disabled)> Buttons(SanctuaryEvent ev) =>
        _t.Board().BuildButtons(ev).Components.OfType<ActionRowComponent>().SelectMany(r => r.Components)
            .OfType<ButtonComponent>().Select(b => (b.Label, b.Style, b.IsDisabled)).ToList();

    [Fact]
    public async Task Post_shows_the_class_icon_next_to_the_class_name()
    {
        await _t.Icons.LoadAsync(new FakeEmojiStore("cleric"));

        var embed = _t.Board().BuildEmbed(await EventWith(people: 1, placed: 1));

        Assert.Contains("<:cleric:1> Cleric", embed.Fields[0].Value);
    }

    [Fact]
    public async Task Long_lists_are_cut_between_people_not_inside_an_icon()
    {
        await _t.Icons.LoadAsync(new FakeEmojiStore("cleric"));

        var embed = _t.Board().BuildEmbed(await EventWith(people: 300, placed: 0));

        var list = embed.Fields.Single(f => f.Name.StartsWith("Waitlist")).Value;
        Assert.EndsWith("…", list);
        Assert.All(list.Split('\n')[..^1], line => Assert.Matches(@"<:cleric:1> Cleric .* CP [0-9.,]+k$", line));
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
