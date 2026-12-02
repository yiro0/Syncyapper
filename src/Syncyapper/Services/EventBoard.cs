using System.Diagnostics;
using Discord;
using Microsoft.Extensions.Options;
using Syncyapper.Data;

namespace Syncyapper.Services;

/// <summary>Renders an event's sign-up post (embed + buttons) in either style.</summary>
public sealed class EventBoard(ClassIcons icons, IOptionsSnapshot<SanctuaryOptions> sanctuary)
{
    private const int DiscordMaxFields = 25;
    private const int DiscordFieldMax = 1024;
    private const int DiscordEmbedMax = 6000;
    private const int DiscordTextMax = 4000;

    /// <summary>More parties than this share one block, a message can have 40 components.</summary>
    private const int MaxSeparateParties = 12;

    public const string ButtonPrefix = "evt";
    public const string YesAction = "in";
    public const string NoAction = "out";

    public static string ButtonId(int eventId, string action) => $"{ButtonPrefix}:{eventId}:{action}";

    private IReadOnlyList<PartyTemplate> Layout => sanctuary.Value.Parties;

    /// <summary>The public sign-up post: parties, unassigned, no.</summary>
    public Embed BuildEmbed(SanctuaryEvent ev)
    {
        foreach (var detailed in new[] { true, false })
        {
            var eb = Header(ev, ev.Sanctuary + StatusSuffix(ev.Status));
            var active = Active(ev);
            AddPartyFields(eb, active, detailed, reserve: 4);

            var waitlist = Waitlist(ev);
            AddListField(eb, "Yes – unassigned", active.Where(s => !IsPlaced(s)).Except(waitlist), detailed);
            if (waitlist.Count > 0) AddListField(eb, WaitlistTitle, waitlist, detailed);
            AddListField(eb, "No", Registered(ev).Where(s => s.Status == SignupStatus.Declined), detailed: false);

            eb.WithFooter(Footer(ev));

            if (eb.Length <= DiscordEmbedMax || !detailed) return Fit(eb).Build();
        }
        throw new UnreachableException();
    }

    public PostContent Build(SanctuaryEvent ev, PostStyle style) =>
        style == PostStyle.V2 ? new PostContent(BuildV2(ev)) : new PostContent(BuildButtons(ev), BuildEmbed(ev));

    /// <summary>The public sign-up post made of V2 components: every part takes the full width.</summary>
    public MessageComponent BuildV2(SanctuaryEvent ev)
    {
        var parts = new List<string>();
        var lined = 0;
        foreach (var detailed in new[] { true, false })
        {
            (parts, lined) = Parts(ev, detailed);
            if (parts.Sum(p => p.Length) <= DiscordTextMax) break;
        }
        while (parts.Sum(p => p.Length) > DiscordTextMax)
        {
            var longest = parts.IndexOf(parts.MaxBy(p => p.Length)!);
            parts[longest] = Cut(parts[longest], parts[longest].Length / 2);
        }

        var card = new ContainerBuilder().WithAccentColor(Accent(ev.Status));
        for (var i = 0; i < parts.Count - 1; i++)
        {
            card.WithTextDisplay(parts[i]);
            if (i < lined) card.WithSeparator();
        }
        card.WithTextDisplay(parts[^1]).WithActionRow(Row(ev));
        return new ComponentBuilderV2().WithContainer(card).Build();
    }

    /// <summary>The post's texts, and how many of them get a line under them: the header and each party. The lists below stay together.</summary>
    private (List<string> Parts, int Lined) Parts(SanctuaryEvent ev, bool detailed)
    {
        var active = Active(ev);
        var waitlist = Waitlist(ev);
        var parties = Layout.Select((party, p) =>
            $"### {party.Name} ({Filled(active, party, p)}/{party.Slots.Count})\n{string.Join("\n", SlotLines(active, party, p, detailed))}").ToList();
        if (parties.Count > MaxSeparateParties) parties = [string.Join("\n", parties)];
        return ([
            $"## {ev.Sanctuary}{StatusSuffix(ev.Status)}\n{Description(ev)}",
            .. parties,
            List("Yes – unassigned", active.Where(s => !IsPlaced(s)).Except(waitlist), detailed),
            .. waitlist.Count > 0 ? [List(WaitlistTitle, waitlist, detailed)] : Array.Empty<string>(),
            List("No", Registered(ev).Where(s => s.Status == SignupStatus.Declined), detailed: false),
            $"-# {Footer(ev)}"
        ], 1 + parties.Count);
    }

    private string List(string title, IEnumerable<Signup> signups, bool detailed)
    {
        var lines = signups.OrderBy(s => s.SignedAtUtc).Select(s => Line(s, detailed)).ToList();
        return $"**{title} ({lines.Count})**" + (lines.Count == 0 ? "" : "\n" + string.Join("\n", lines));
    }

    /// <summary>Lead view: every party with CP, plus everyone not placed.</summary>
    public Embed BuildPartyView(SanctuaryEvent ev)
    {
        foreach (var detailed in new[] { true, false })
        {
            var eb = Header(ev, $"Parties — {ev.Sanctuary}")
                .WithDescription($"Event {Jump(ev)} • <t:{Unix(ev.StartsAtUtc)}:F>");
            var active = Active(ev);
            AddPartyFields(eb, active, detailed, reserve: 1);
            AddListField(eb, "Unassigned", active.Where(s => !IsPlaced(s)), detailed);

            if (eb.Length <= DiscordEmbedMax || !detailed) return Fit(eb).Build();
        }
        throw new UnreachableException();
    }

    public MessageComponent BuildButtons(SanctuaryEvent ev) => new ComponentBuilder().AddRow(Row(ev)).Build();

    private static ActionRowBuilder Row(SanctuaryEvent ev)
    {
        var open = ev.Status == EventStatus.Open;
        return new ActionRowBuilder()
            .WithButton("Yes", ButtonId(ev.Id, YesAction), ButtonStyle.Success, disabled: !open)
            .WithButton("No", ButtonId(ev.Id, NoAction), ButtonStyle.Danger, disabled: !open)
            .WithButton("Manage", ManagePanel.OpenId(ev.Id), ButtonStyle.Secondary);
    }

    private const string WaitlistTitle = "Waitlist";

    /// <summary>People no free place fits. They aren't pinged unless a Lead places them.</summary>
    public IReadOnlyList<Signup> Waitlist(SanctuaryEvent ev) => Roster.Plan(sanctuary.Value, ev).Waitlist;

    private bool IsPlaced(Signup s) => PartyService.IsPlaced(Layout, s);

    public static string Jump(SanctuaryEvent ev) =>
        ev.MessageId == 0 ? $"#{ev.Id}" : $"[#{ev.Id}](https://discord.com/channels/{ev.GuildId}/{ev.ChannelId}/{ev.MessageId})";

    private EmbedBuilder Header(SanctuaryEvent ev, string title) => new EmbedBuilder()
        .WithTitle(title)
        .WithDescription(Description(ev))
        .WithColor(Accent(ev.Status));

    private static string Description(SanctuaryEvent ev) =>
        $"<t:{Unix(ev.StartsAtUtc)}:F> (<t:{Unix(ev.StartsAtUtc)}:R>)"
        + (ev.VoiceChannelId is { } voice ? $"\n🔊 <#{voice}>" : "")
        + (ev.Note is null ? "" : $"\n\n{ev.Note}");

    private static Color Accent(EventStatus status) => status switch
    {
        EventStatus.Open => Color.Green,
        EventStatus.Closed => Color.LightGrey,
        _ => Color.Red
    };

    private static string Footer(SanctuaryEvent ev)
    {
        var counts = Registered(ev).GroupBy(s => s.Status).ToDictionary(g => g.Key, g => g.Count());
        return $"Event #{ev.Id} • {counts.GetValueOrDefault(SignupStatus.SignedUp)} yes • {counts.GetValueOrDefault(SignupStatus.Declined)} no"
             + (ev.SettledAtUtc is null ? "" : " • parties settled");
    }

    private IEnumerable<string> SlotLines(List<Signup> active, PartyTemplate party, int p, bool detailed) =>
        party.Slots.Select((slot, i) =>
        {
            var s = active.FirstOrDefault(x => x.PartyIndex == p && x.SlotIndex == i);
            return $"`{i + 1}` {slot}: " + (s is null ? "—" : Line(s, detailed));
        });

    private static int Filled(List<Signup> active, PartyTemplate party, int p) =>
        active.Count(x => x.PartyIndex == p && x.SlotIndex < party.Slots.Count);

    private void AddPartyFields(EmbedBuilder eb, List<Signup> active, bool detailed, int reserve)
    {
        foreach (var (party, p) in Layout.Select((x, i) => (x, i)).Take(DiscordMaxFields - reserve))
        {
            eb.AddField($"{party.Name} ({Filled(active, party, p)}/{party.Slots.Count})", Truncate(string.Join("\n", SlotLines(active, party, p, detailed))));
        }
    }

    private void AddListField(EmbedBuilder eb, string title, IEnumerable<Signup> signups, bool detailed)
    {
        var list = signups.OrderBy(s => s.SignedAtUtc).ToList();
        eb.AddField($"{title} ({list.Count})", Truncate(list.Count == 0 ? "—" : string.Join("\n", list.Select(s => Line(s, detailed)))));
    }

    private string Line(Signup s, bool detailed)
    {
        var c = s.Character;
        return detailed
            ? $"<@{s.Member.DiscordUserId}> {c.FullName} · {icons.Label(c.Class)}{CombatPower.Suffix(c.CombatPower)}"
            : $"{c.FullName} ({icons.Label(c.Class)})";
    }

    private static List<Signup> Registered(SanctuaryEvent ev) => ev.Signups.Where(s => s.Member.IsRegistered).ToList();

    private static List<Signup> Active(SanctuaryEvent ev) => Registered(ev).Where(s => s.Status != SignupStatus.Declined).ToList();

    private static long Unix(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds();

    /// <summary>Last resort: trim the longest fields until the embed fits.</summary>
    private static EmbedBuilder Fit(EmbedBuilder eb)
    {
        while (eb.Length > DiscordEmbedMax)
        {
            var longest = eb.Fields.MaxBy(f => f.Value.ToString()!.Length)!;
            var v = longest.Value.ToString()!;
            longest.Value = Cut(v, v.Length / 2);
        }
        return eb;
    }

    private static string StatusSuffix(EventStatus s) => s switch
    {
        EventStatus.Closed => " — closed",
        EventStatus.Cancelled => " — cancelled",
        _ => ""
    };

    private static string Truncate(string s) => s.Length <= DiscordFieldMax ? s : Cut(s, DiscordFieldMax - 2);

    /// <summary>Drops whole lines from the end until the text fits, so mentions and icons stay intact.</summary>
    private static string Cut(string s, int max)
    {
        var end = s.LastIndexOf('\n', max);
        return end <= 0 ? "…" : s[..end] + "\n…";
    }
}
