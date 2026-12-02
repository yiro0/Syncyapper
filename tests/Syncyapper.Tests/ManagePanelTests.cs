using Discord;
using Microsoft.Extensions.Configuration;
using Syncyapper.Data;
using Syncyapper.Services;

namespace Syncyapper.Tests;

public sealed class ManagePanelTests : IDisposable
{
    private readonly TestDb _t = new();
    private const ulong Lead = 1;
    private ulong _next = 100;
    private int _id;

    private static readonly SanctuaryOptions Real = new ConfigurationBuilder()
        .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"))
        .Build().GetSection("Sanctuary").Get<SanctuaryOptions>()!;

    public ManagePanelTests()
    {
        _t.Sanctuary.Classes = Real.Classes;
        _t.Sanctuary.Parties = Real.Parties;
        _t.Sanctuary.SlotClasses = Real.SlotClasses;
    }

    private async Task<SanctuaryEvent> Event()
    {
        if (_id == 0)
        {
            var time = $"<t:{_t.Clock.Now.AddDays(5).ToUnixTimeSeconds()}>";
            _id = (await _t.EventsSvc().CreateAsync(TestDb.Guild, Lead, "Ludra", time, null, 9)).Value!.Id;
        }
        return (await _t.Parties().GetEventAsync(TestDb.Guild, _id))!;
    }

    private async Task<ulong> Yes(string cls, string? second = null)
    {
        await Event();
        var user = _next++;
        Assert.True((await _t.Members().RegisterAsync(TestDb.Guild, user, new ProfileInput($"C{user}", cls, null, null))).Ok);
        if (second is not null) Assert.True((await _t.Members().RegisterAsync(TestDb.Guild, user, new ProfileInput($"D{user}", second, null, null))).Ok);
        Assert.True((await _t.EventsSvc().RespondAsync(TestDb.Guild, _id, user, SignupStatus.SignedUp)).Ok);
        return user;
    }

    private Task Place(ulong user, int party, int slot) => _t.Parties().AssignAsync(TestDb.Guild, _id, Lead, user, party, slot);

    private static List<IMessageComponent> All(MessageComponent c) => c.Components.SelectMany(Flatten).ToList();

    private static IEnumerable<IMessageComponent> Flatten(IMessageComponent c) => c switch
    {
        ContainerComponent box => box.Components.SelectMany(Flatten).Prepend(c),
        ActionRowComponent row => row.Components.SelectMany(Flatten).Prepend(c),
        _ => [c]
    };

    private static List<SelectMenuComponent> Menus(MessageComponent c) => All(c).OfType<SelectMenuComponent>().ToList();
    private static List<string> Buttons(MessageComponent c) => All(c).OfType<ButtonComponent>().Select(b => b.Label).ToList();
    private static string Text(MessageComponent c) => string.Join("\n", All(c).OfType<TextDisplayComponent>().Select(t => t.Content));

    [Fact]
    public async Task A_slot_menu_offers_the_person_in_it_then_free_people_who_fit_then_others()
    {
        var placedCleric = await Yes("Cleric");
        var freeTemplar = await Yes("Templar");
        var freeCleric = await Yes("Cleric");
        var elsewhere = await Yes("Ranger");
        await Place(placedCleric, 0, 4);
        await Place(elsewhere, 1, 1);

        var cleric = Menus(_t.Panel().Party(await Event(), 0)).Single(m => m.CustomId == $"{ManagePanel.Slot}:{_id}:0:4");

        Assert.Equal([ManagePanel.Empty, $"{placedCleric}", $"{freeCleric}", $"{freeTemplar}", $"{elsewhere}"], cleric.Options.Select(o => o.Value));
        Assert.Equal($"{placedCleric}", cleric.Options.Single(o => o.IsDefault == true).Value);
        Assert.Contains("now P2", cleric.Options.Last().Description);
    }

    [Fact]
    public async Task A_party_has_one_menu_per_slot_and_an_empty_slot_has_nothing_picked()
    {
        await Yes("Cleric");

        var menus = Menus(_t.Panel().Party(await Event(), 1));

        Assert.Equal(Real.Parties[1].Slots.Count, menus.Count);
        Assert.All(menus, m => Assert.DoesNotContain(m.Options, o => o.IsDefault == true));
        Assert.Contains("Clear P2", Buttons(_t.Panel().Party(await Event(), 1)));
    }

    [Fact]
    public async Task Menus_never_hold_more_than_discord_allows_and_say_so()
    {
        for (var i = 0; i < 30; i++) await Yes("Ranger");

        var panel = _t.Panel().Party(await Event(), 0);

        Assert.All(Menus(panel), m => Assert.Equal(ManagePanel.MenuMax, m.Options.Count));
        Assert.Contains("/party assign", Text(panel));
        Assert.All(Menus(_t.Panel().Lead(await Event())), m => Assert.True(m.Options.Count <= ManagePanel.MenuMax && m.MaxValues <= ManagePanel.PickMax));
    }

    [Fact]
    public async Task Lead_panel_offers_closing_while_open_and_reopening_when_closed()
    {
        await Yes("Cleric");
        var open = Buttons(_t.Panel().Lead(await Event()));
        await _t.EventsSvc().CloseAsync(TestDb.Guild, _id, Lead);
        await _t.Parties().SettleAsync(TestDb.Guild, _id, Lead, true);
        var closed = Buttons(_t.Panel().Lead(await Event()));

        Assert.Contains("Close sign-ups", open);
        Assert.Contains("Settle parties", open);
        Assert.Contains("Reopen sign-ups", closed);
        Assert.Contains("Unsettle parties", closed);
        Assert.Contains("Edit P1", open);
    }

    [Fact]
    public async Task A_cancelled_event_can_only_be_reopened()
    {
        await Yes("Cleric");
        await _t.EventsSvc().CancelAsync(TestDb.Guild, _id, Lead);

        var panel = _t.Panel().Lead(await Event());

        Assert.Equal(["Reopen sign-ups"], Buttons(panel));
        Assert.Empty(Menus(panel));
    }

    [Fact]
    public async Task Only_people_who_said_yes_can_be_taken_off()
    {
        var yes = await Yes("Cleric");
        var no = await Yes("Ranger");
        await _t.EventsSvc().RespondAsync(TestDb.Guild, _id, no, SignupStatus.Declined);

        var remove = Menus(_t.Panel().Lead(await Event())).Single(m => m.CustomId.StartsWith(ManagePanel.Remove + ":"));

        Assert.Equal([$"{yes}"], remove.Options.Select(o => o.Value));
        Assert.Equal(1, remove.MaxValues);
    }

    [Fact]
    public async Task Switches_are_off_by_default_and_signing_up_or_taking_off_uses_them()
    {
        await Yes("Cleric");

        var off = _t.Panel().Lead(await Event());
        var both = _t.Panel().Lead(await Event(), options: ManagePanel.TellThem | ManagePanel.EvenIfNo);

        Assert.Contains("Message them: off", Buttons(off));
        Assert.Contains("Also if they said No: off", Buttons(off));
        Assert.Contains("Message them: on", Buttons(both));
        Assert.Contains("Also if they said No: on", Buttons(both));
        Assert.Contains(Menus(both), m => m.CustomId == $"{ManagePanel.Add}:{_id}:3");
        Assert.Contains(All(off).OfType<ButtonComponent>(), b => b.CustomId == $"{ManagePanel.Toggle}:{_id}:{ManagePanel.TellThem}");
        Assert.Contains(All(both).OfType<ButtonComponent>(), b => b.CustomId == $"{ManagePanel.Toggle}:{_id}:{ManagePanel.TellThem}");
        Assert.Contains(Menus(off), m => m.CustomId == $"{ManagePanel.Add}:{_id}:0");
        Assert.Contains(Menus(both), m => m.CustomId == $"{ManagePanel.Remove}:{_id}:3");
    }

    [Fact]
    public async Task Taking_out_of_a_party_lists_only_placed_people()
    {
        var placed = await Yes("Cleric");
        await Yes("Ranger");
        await Place(placed, 0, 4);

        var takeOut = Menus(_t.Panel().Lead(await Event())).Single(m => m.CustomId.StartsWith(ManagePanel.TakeOut + ":"));

        Assert.Equal([$"{placed}"], takeOut.Options.Select(o => o.Value));
    }

    [Fact]
    public async Task Leads_pick_a_character_for_people_who_have_several()
    {
        var two = await Yes("Cleric", second: "Ranger");
        var one = await Yes("Templar");
        var characters = await _t.Members().CharactersAsync(TestDb.Guild, two);

        var panel = _t.Panel().Lead(await Event(), pick: [(two, characters), (one, await _t.Members().CharactersAsync(TestDb.Guild, one))]);

        var menu = Menus(panel).Single(m => m.CustomId.StartsWith(ManagePanel.CharacterFor + ":"));
        Assert.Equal($"{ManagePanel.CharacterFor}:{_id}:{two}:0", menu.CustomId);
        Assert.Equal(characters.Select(c => $"{c.Id}"), menu.Options.Select(o => o.Value));
        Assert.Equal($"{characters[0].Id}", menu.Options.Single(o => o.IsDefault == true).Value);
        Assert.Contains(Menus(panel), m => m.CustomId.StartsWith(ManagePanel.Who + ":"));
    }

    [Fact]
    public async Task The_fullest_lead_panel_stays_within_discord_limits()
    {
        var pick = new List<(ulong, IReadOnlyList<Character>)>();
        for (var i = 0; i < 30; i++)
        {
            var user = await Yes("Cleric", second: "Ranger");
            if (i < 10) await Place(user, i / 5, i % 5);
            pick.Add((user, await _t.Members().CharactersAsync(TestDb.Guild, user)));
        }

        var panel = _t.Panel().Lead(await Event(), "notice", ManagePanel.TellThem, pick);

        Assert.True(All(panel).Count <= 40, $"{All(panel).Count} components");
        Assert.Equal(ManagePanel.CharacterMenusMax, Menus(panel).Count(m => m.CustomId.StartsWith(ManagePanel.CharacterFor + ":")));
        Assert.All(Menus(panel).Where(m => m.Type == ComponentType.SelectMenu), m => Assert.InRange(m.Options.Count, 1, ManagePanel.MenuMax));
    }

    [Fact]
    public async Task A_lead_can_change_someones_character_and_another_class_leaves_the_party()
    {
        var other = await Yes("Templar");
        var user = await Yes("Cleric", second: "Ranger");
        await _t.Members().RegisterAsync(TestDb.Guild, user, new ProfileInput($"E{user}", "Cleric", null, null));
        var characters = await _t.Members().CharactersAsync(TestDb.Guild, user);
        await Place(user, 0, 4);
        await _t.EventsSvc().CloseAsync(TestDb.Guild, _id, Lead);
        var signedAt = (await Event()).Signups.Single(s => s.Member.DiscordUserId == user).SignedAtUtc;
        _t.Clock.Now = _t.Clock.Now.AddHours(1);

        var sameClass = await _t.EventsSvc().SetCharacterAsync(TestDb.Guild, _id, Lead, user, characters[2].Id);
        Assert.True(sameClass.Ok, sameClass.Error);
        Assert.Equal(4, (await Event()).Signups.Single(s => s.Member.DiscordUserId == user).SlotIndex);

        var otherClass = await _t.EventsSvc().SetCharacterAsync(TestDb.Guild, _id, Lead, user, characters[1].Id);
        Assert.True(otherClass.Ok, otherClass.Error);
        var signup = (await Event()).Signups.Single(s => s.Member.DiscordUserId == user);
        Assert.Equal(characters[1].Id, signup.CharacterId);
        Assert.Null(signup.PartyIndex);
        Assert.Equal(signedAt, signup.SignedAtUtc);

        Assert.False((await _t.EventsSvc().SetCharacterAsync(TestDb.Guild, _id, Lead, user, characters[1].Id)).Ok);
        Assert.False((await _t.EventsSvc().SetCharacterAsync(TestDb.Guild, _id, Lead, user, 9999)).Ok);
        await _t.Members().RegisterAsync(TestDb.Guild, other, new ProfileInput($"F{other}", "Ranger", null, null));
        var spare = (await _t.Members().CharactersAsync(TestDb.Guild, other))[1].Id;
        await _t.EventsSvc().RemoveAsync(TestDb.Guild, _id, Lead, other);
        Assert.False((await _t.EventsSvc().SetCharacterAsync(TestDb.Guild, _id, Lead, other, spare)).Ok);
        await _t.EventsSvc().CancelAsync(TestDb.Guild, _id, Lead);
        Assert.False((await _t.EventsSvc().SetCharacterAsync(TestDb.Guild, _id, Lead, user, characters[0].Id)).Ok);
    }

    [Fact]
    public async Task Members_see_their_place_and_can_switch_characters()
    {
        var user = await Yes("Cleric", second: "Ranger");
        await Place(user, 0, 4);
        var ev = await Event();
        var mine = ev.Signups.Single(s => s.Member.DiscordUserId == user);
        var characters = await _t.Members().CharactersAsync(TestDb.Guild, user);

        var panel = _t.Panel().Member(ev, mine, characters, waitlisted: false);

        Assert.Contains("P1 Cleric", Text(panel));
        Assert.Equal(2, Menus(panel).Single().Options.Count);
        Assert.Equal(["Yes", "No"], Buttons(panel));
    }

    [Fact]
    public async Task Members_are_told_when_they_wait_and_get_no_buttons_once_closed()
    {
        var user = await Yes("Cleric", second: "Ranger");
        await _t.EventsSvc().CloseAsync(TestDb.Guild, _id, Lead);
        var ev = await Event();
        var mine = ev.Signups.Single(s => s.Member.DiscordUserId == user);

        var panel = _t.Panel().Member(ev, mine, await _t.Members().CharactersAsync(TestDb.Guild, user), waitlisted: true);

        Assert.Contains("waitlist", Text(panel));
        Assert.Empty(Buttons(panel));
        Assert.Contains("closed", Text(panel));
        Assert.Empty(Menus(panel));
    }

    [Fact]
    public async Task Clearing_one_party_keeps_the_other()
    {
        var a = await Yes("Cleric");
        var b = await Yes("Cleric");
        await Place(a, 0, 4);
        await Place(b, 1, 4);

        await _t.Parties().ClearAsync(TestDb.Guild, _id, Lead, party: 0);

        var ev = await Event();
        Assert.Null(ev.Signups.Single(s => s.Member.DiscordUserId == a).PartyIndex);
        Assert.Equal(1, ev.Signups.Single(s => s.Member.DiscordUserId == b).PartyIndex);
    }

    [Fact]
    public async Task Reschedule_form_starts_with_the_current_time_as_a_lead_would_type_it()
    {
        var ev = await Event();

        var text = await _t.EventsSvc().LocalTimeAsync(TestDb.Guild, ev.StartsAtUtc);
        var moved = await _t.EventsSvc().RescheduleAsync(TestDb.Guild, _id, Lead, text);

        Assert.Equal("2026-12-03 13:00", text);
        Assert.Equal(ev.StartsAtUtc, moved.Value?.StartsAtUtc ?? ev.StartsAtUtc);
    }

    public void Dispose() => _t.Dispose();
}
