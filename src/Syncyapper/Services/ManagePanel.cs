using Discord;
using Microsoft.Extensions.Options;
using Syncyapper.Data;

namespace Syncyapper.Services;

/// <summary>
/// The private panels behind an event post's Manage button: Leads get parties, sign-ups, pings and status,
/// everyone else gets their own answer and character.
/// </summary>
public sealed class ManagePanel(ClassIcons icons, IOptionsSnapshot<SanctuaryOptions> sanctuary)
{
    /// <summary>A select menu holds at most this many options.</summary>
    public const int MenuMax = 25;

    /// <summary>A select menu can let a Lead pick at most this many people at once.</summary>
    public const int PickMax = 10;

    /// <summary>A row holds at most this many buttons.</summary>
    private const int RowMax = 5;

    public const string Open = "mng";
    public const string Home = "mng-home";
    public const string PartyView = "mng-party";
    public const string Slot = "mng-slot";
    public const string ClearParty = "mng-clear";
    public const string Add = "mng-add";
    public const string Remove = "mng-rm";
    public const string Ping = "mng-ping";
    public const string PingForm = "mng-pingf";
    public const string Reschedule = "mng-time";
    public const string RescheduleForm = "mng-timef";
    public const string Status = "mng-status";
    public const string Settle = "mng-settle";
    public const string Character = "mng-char";
    public const string Empty = "none";
    public const string Toggle = "mng-opt";
    public const string TakeOut = "mng-out";
    public const string Who = "mng-who";
    public const string CharacterFor = "mng-charfor";

    /// <summary>At most this many people get a character menu at once.</summary>
    public const int CharacterMenusMax = 3;

    /// <summary>Switches a Lead can turn on in the panel, kept in the menus' ids.</summary>
    public const int TellThem = 1;
    public const int EvenIfNo = 2;

    public static bool Has(int options, int flag) => (options & flag) != 0;

    private SanctuaryOptions Options => sanctuary.Value;

    public static string OpenId(int eventId) => $"{Open}:{eventId}";

    public static IReadOnlyList<(PingWho Who, string Label)> PingGroups { get; } =
    [
        (PingWho.Yes, "Signed up"),
        (PingWho.NoReaction, "No answer yet"),
        (PingWho.InParty, "In a party"),
        (PingWho.WithoutParty, "Without a party")
    ];

    /// <summary>Main Lead panel: what's going on, plus everything a Lead can change.</summary>
    public MessageComponent Lead(SanctuaryEvent ev, string? notice = null, int options = 0, IReadOnlyList<(ulong UserId, IReadOnlyList<Character> Characters)>? pick = null)
    {
        var active = Active(ev);
        var placed = active.Count(IsPlaced);
        var slots = Options.Parties.Sum(p => p.Slots.Count);
        var text = $"### Manage {ev.Sanctuary} {EventBoard.Jump(ev)}\n"
            + $"{StatusText(ev.Status)} · {active.Count} said Yes · {placed}/{slots} placed"
            + (ev.SettledAtUtc is null ? "" : " · parties settled")
            + Notice(notice);

        var card = new ContainerBuilder().WithTextDisplay(text);
        var cancelled = ev.Status == EventStatus.Cancelled;
        if (!cancelled)
        {
            foreach (var row in PartyButtons(ev.Id, current: null)) card.WithActionRow(row);
            card.WithActionRow(new ActionRowBuilder().WithSelectMenu(new SelectMenuBuilder()
                .WithType(ComponentType.UserSelect).WithCustomId($"{Add}:{ev.Id}:{options}")
                .WithPlaceholder("Sign people up…").WithMinValues(1).WithMaxValues(PickMax)));
            if (active.Count > 0)
            {
                var remove = new SelectMenuBuilder().WithCustomId($"{Remove}:{ev.Id}:{options}").WithPlaceholder("Take people off…").WithMinValues(1);
                foreach (var s in active.OrderBy(s => s.SignedAtUtc).Take(MenuMax))
                    remove.AddOption(s.Character.FullName, s.Member.DiscordUserId.ToString(), Where(s), emote: icons.Find(s.Character.Class));
                card.WithActionRow(new ActionRowBuilder().WithSelectMenu(remove.WithMaxValues(Math.Min(PickMax, remove.Options.Count))));

                var who = new SelectMenuBuilder().WithCustomId($"{Who}:{ev.Id}:{options}").WithPlaceholder("Change someone's character…");
                foreach (var s in active.OrderBy(s => s.SignedAtUtc).Take(MenuMax))
                    who.AddOption(s.Character.FullName, s.Member.DiscordUserId.ToString(), Where(s), emote: icons.Find(s.Character.Class));
                card.WithActionRow(new ActionRowBuilder().WithSelectMenu(who));
            }
            var placedPeople = active.Where(IsPlaced).OrderBy(s => s.PartyIndex).ThenBy(s => s.SlotIndex).Take(MenuMax).ToList();
            if (placedPeople.Count > 0)
            {
                var takeOut = new SelectMenuBuilder().WithCustomId($"{TakeOut}:{ev.Id}:{options}").WithPlaceholder("Take out of their party (they stay signed up)…").WithMinValues(1);
                foreach (var s in placedPeople)
                    takeOut.AddOption(s.Character.FullName, s.Member.DiscordUserId.ToString(), Where(s), emote: icons.Find(s.Character.Class));
                card.WithActionRow(new ActionRowBuilder().WithSelectMenu(takeOut.WithMaxValues(Math.Min(PickMax, placedPeople.Count))));
            }
            foreach (var (userId, characters) in (pick ?? []).Where(p => p.Characters.Count > 1).Take(CharacterMenusMax))
            {
                var current = active.FirstOrDefault(s => s.Member.DiscordUserId == userId);
                if (current is null) continue;
                var menu = new SelectMenuBuilder().WithCustomId($"{CharacterFor}:{ev.Id}:{userId}:{options}").WithPlaceholder($"Character for {current.Character.FullName}");
                foreach (var c in characters.Take(MenuMax))
                    menu.AddOption(c.FullName, c.Id.ToString(), $"{c.Class}{CombatPower.Suffix(c.CombatPower)}", emote: icons.Find(c.Class), isDefault: c.Id == current.CharacterId);
                card.WithTextDisplay($"Which character does <@{userId}> bring?");
                card.WithActionRow(new ActionRowBuilder().WithSelectMenu(menu));
            }
            var ping = new SelectMenuBuilder().WithCustomId($"{Ping}:{ev.Id}").WithPlaceholder("Ping a group…");
            foreach (var (who, label) in PingGroups) ping.AddOption(label, who.ToString());
            card.WithActionRow(new ActionRowBuilder().WithSelectMenu(ping));
            card.WithActionRow(new ActionRowBuilder()
                .WithButton(Switch("Message them", Has(options, TellThem)), $"{Toggle}:{ev.Id}:{options ^ TellThem}", Has(options, TellThem) ? ButtonStyle.Success : ButtonStyle.Secondary)
                .WithButton(Switch("Also if they said No", Has(options, EvenIfNo)), $"{Toggle}:{ev.Id}:{options ^ EvenIfNo}", Has(options, EvenIfNo) ? ButtonStyle.Success : ButtonStyle.Secondary));
        }

        var buttons = new ActionRowBuilder();
        if (!cancelled)
        {
            buttons.WithButton("Reschedule", $"{Reschedule}:{ev.Id}:0", ButtonStyle.Secondary);
            buttons.WithButton("Reschedule + ping", $"{Reschedule}:{ev.Id}:1", ButtonStyle.Secondary);
            buttons.WithButton("Reminders", $"{ReminderPanel.Home}:{ev.Id}", ButtonStyle.Secondary);
            buttons.WithButton(ev.SettledAtUtc is null ? "Settle parties" : "Unsettle parties", $"{Settle}:{ev.Id}", ButtonStyle.Primary);
        }
        buttons.WithButton(ev.Status == EventStatus.Open ? "Close sign-ups" : "Reopen sign-ups", $"{Status}:{ev.Id}",
            ev.Status == EventStatus.Open ? ButtonStyle.Danger : ButtonStyle.Success);
        card.WithActionRow(buttons);
        return new ComponentBuilderV2().WithContainer(card).Build();
    }

    /// <summary>One party: a menu per slot, emptying a menu takes that person out.</summary>
    public MessageComponent Party(SanctuaryEvent ev, int party, string? notice = null)
    {
        var template = Options.Parties[party];
        var active = Active(ev);
        var cut = false;
        var card = new ContainerBuilder().WithTextDisplay($"### {template.Name} · {ev.Sanctuary} {EventBoard.Jump(ev)}\nPick who plays each slot. Picking someone from another slot swaps them." + Notice(notice));
        for (var slot = 0; slot < template.Slots.Count; slot++)
        {
            var name = template.Slots[slot];
            var occupant = active.FirstOrDefault(s => s.PartyIndex == party && s.SlotIndex == slot);
            var candidates = Candidates(active, name, occupant).ToList();
            cut |= candidates.Count > MenuMax - 1;
            var menu = new SelectMenuBuilder().WithCustomId($"{Slot}:{ev.Id}:{party}:{slot}")
                .WithPlaceholder($"{slot + 1}. {name}: empty").WithMinValues(1).WithMaxValues(1)
                .AddOption("— empty —", Empty, $"{slot + 1}. {name}", isDefault: false);
            foreach (var s in candidates.Take(MenuMax - 1))
                menu.AddOption($"{slot + 1}. {name}: {s.Character.FullName}", s.Member.DiscordUserId.ToString(), Where(s),
                    emote: icons.Find(s.Character.Class), isDefault: s == occupant);
            card.WithActionRow(new ActionRowBuilder().WithSelectMenu(menu));
        }
        if (cut) card.WithTextDisplay("-# Not everyone fits in the menus. Use `/party assign` for anyone missing.");

        foreach (var row in PartyButtons(ev.Id, party)) card.WithActionRow(row);
        card.WithActionRow(new ActionRowBuilder()
            .WithButton("Back", $"{Home}:{ev.Id}", ButtonStyle.Secondary)
            .WithButton($"Clear {template.Name}", $"{ClearParty}:{ev.Id}:{party}", ButtonStyle.Danger));
        return new ComponentBuilderV2().WithContainer(card).Build();
    }

    /// <summary>A member's own view: answer, character and place.</summary>
    public MessageComponent Member(SanctuaryEvent ev, Signup? mine, IReadOnlyList<Character> characters, bool waitlisted, string? notice = null)
    {
        var place = mine is null || mine.Status == SignupStatus.Declined ? ""
            : IsPlaced(mine) ? $"\nYour place: **{Options.Parties[mine.PartyIndex!.Value].Name} {Options.Parties[mine.PartyIndex!.Value].Slots[mine.SlotIndex!.Value]}**"
            : waitlisted ? "\nYou're on the **waitlist**." : "\nNo party yet.";
        var answer = mine is null ? "You haven't answered yet."
            : mine.Status == SignupStatus.Declined ? "Your answer: **No**."
            : $"Your answer: **Yes** as **{mine.Character.FullName}**.";
        var card = new ContainerBuilder().WithTextDisplay($"### {ev.Sanctuary} {EventBoard.Jump(ev)}\n{answer}{place}" + Notice(notice));

        if (mine is { Status: SignupStatus.SignedUp } && characters.Count > 1 && ev.Status == EventStatus.Open)
        {
            var menu = new SelectMenuBuilder().WithCustomId($"{Character}:{ev.Id}").WithPlaceholder("Which character?");
            foreach (var c in characters.Take(MenuMax))
                menu.AddOption(c.FullName, c.Id.ToString(), $"{c.Class}{CombatPower.Suffix(c.CombatPower)}", emote: icons.Find(c.Class), isDefault: c.Id == mine.CharacterId);
            card.WithActionRow(new ActionRowBuilder().WithSelectMenu(menu));
        }
        if (ev.Status == EventStatus.Open)
            card.WithActionRow(new ActionRowBuilder()
                .WithButton("Yes", EventBoard.ButtonId(ev.Id, EventBoard.YesAction), ButtonStyle.Success)
                .WithButton("No", EventBoard.ButtonId(ev.Id, EventBoard.NoAction), ButtonStyle.Danger));
        else card.WithTextDisplay("-# Sign-ups are closed. Ask a Lead if something needs changing.");
        return new ComponentBuilderV2().WithContainer(card).Build();
    }

    /// <summary>Who's offered for a slot: whoever is in it, then free people who fit, then other free people, then people placed elsewhere.</summary>
    private IEnumerable<Signup> Candidates(List<Signup> active, string slot, Signup? occupant) =>
        active.Where(s => s != occupant)
            .OrderBy(s => IsPlaced(s))
            .ThenBy(s => !Roster.Fits(Options, slot, s.Character.Class))
            .ThenBy(s => s.SignedAtUtc)
            .Prepend(occupant)
            .OfType<Signup>();

    private IEnumerable<ActionRowBuilder> PartyButtons(int eventId, int? current)
    {
        var buttons = Options.Parties.Select((p, i) => new ButtonBuilder($"Edit {p.Name}", $"{PartyView}:{eventId}:{i}",
            i == current ? ButtonStyle.Primary : ButtonStyle.Secondary, isDisabled: i == current)).ToList();
        foreach (var chunk in buttons.Chunk(RowMax))
        {
            var row = new ActionRowBuilder();
            foreach (var b in chunk) row.AddComponent(b);
            yield return row;
        }
    }

    private string Where(Signup s) =>
        $"{s.Character.Class}{CombatPower.Suffix(s.Character.CombatPower)} · "
        + (IsPlaced(s) ? $"now {Options.Parties[s.PartyIndex!.Value].Name} {Options.Parties[s.PartyIndex!.Value].Slots[s.SlotIndex!.Value]}" : "no party");

    private static string Switch(string name, bool on) => $"{name}: {(on ? "on" : "off")}";

    private static string Notice(string? notice) => string.IsNullOrWhiteSpace(notice) ? "" : $"\n\n{notice}";

    private static string StatusText(EventStatus status) => status switch
    {
        EventStatus.Open => "Sign-ups open",
        EventStatus.Closed => "Sign-ups closed",
        _ => "Cancelled"
    };

    private bool IsPlaced(Signup s) => PartyService.IsPlaced(Options.Parties, s);

    private static List<Signup> Active(SanctuaryEvent ev) =>
        ev.Signups.Where(s => s.Member.IsRegistered && s.Status != SignupStatus.Declined).ToList();
}
