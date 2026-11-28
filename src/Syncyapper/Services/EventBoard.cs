using System.Diagnostics;
using Discord;
using Discord.WebSocket;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Syncyapper.Data;

namespace Syncyapper.Services;

/// <summary>Renders an event's sign-up post (embed + buttons) and keeps the posted message in sync.</summary>
public sealed class EventBoard(DiscordSocketClient client, IOptionsSnapshot<SanctuaryOptions> sanctuary, ILogger<EventBoard> logger)
{
    // Discord limits: 25 fields per embed, 1024 chars per field value, 6000 chars per embed.
    private const int DiscordMaxFields = 25;
    private const int DiscordFieldMax = 1024;
    private const int DiscordEmbedMax = 6000;

    public const string ButtonPrefix = "evt";

    public static string ButtonId(int eventId, string action) => $"{ButtonPrefix}:{eventId}:{action}";

    private IReadOnlyList<PartyTemplate> Layout => sanctuary.Value.Parties;

    /// <summary>The public sign-up post: parties, unassigned, tentative, declined.</summary>
    public Embed BuildEmbed(SanctuaryEvent ev)
    {
        // Try with full details first; fall back to a compact layout if Discord's size limit is hit.
        foreach (var detailed in new[] { true, false })
        {
            var eb = Header(ev, ev.Sanctuary + StatusSuffix(ev.Status));
            var active = Active(ev);
            AddPartyFields(eb, active, detailed, inline: true, reserve: 3);

            var unplaced = active.Where(s => !IsPlaced(s)).ToList();
            AddListField(eb, "Signed up – unassigned", unplaced.Where(s => s.Status == SignupStatus.SignedUp), detailed);
            AddListField(eb, "Tentative – unassigned", unplaced.Where(s => s.Status == SignupStatus.Tentative), detailed);
            AddListField(eb, "Declined", Registered(ev).Where(s => s.Status == SignupStatus.Declined), detailed: false);

            var counts = Registered(ev).GroupBy(s => s.Status).ToDictionary(g => g.Key, g => g.Count());
            eb.WithFooter($"Event #{ev.Id} • {counts.GetValueOrDefault(SignupStatus.SignedUp)} signed up • "
                        + $"{counts.GetValueOrDefault(SignupStatus.Tentative)} tentative • {counts.GetValueOrDefault(SignupStatus.Declined)} declined");

            if (eb.Length <= DiscordEmbedMax || !detailed) return Fit(eb).Build();
        }
        throw new UnreachableException();
    }

    /// <summary>Lead view: every party with CP, plus everyone not placed.</summary>
    public Embed BuildPartyView(SanctuaryEvent ev, ulong guildId)
    {
        foreach (var detailed in new[] { true, false })
        {
            var eb = Header(ev, $"Parties — {ev.Sanctuary}")
                .WithDescription($"Event {Jump(ev, guildId)} • <t:{Unix(ev.StartsAtUtc)}:F>");
            var active = Active(ev);
            AddPartyFields(eb, active, detailed, inline: false, reserve: 1);
            AddListField(eb, "Unassigned", active.Where(s => !IsPlaced(s)), detailed);

            if (eb.Length <= DiscordEmbedMax || !detailed) return Fit(eb).Build();
        }
        throw new UnreachableException();
    }

    public MessageComponent BuildButtons(SanctuaryEvent ev)
    {
        var open = ev.Status == EventStatus.Open;
        return new ComponentBuilder()
            .WithButton("Sign up", ButtonId(ev.Id, "in"), ButtonStyle.Success, disabled: !open)
            .WithButton("Tentative", ButtonId(ev.Id, "maybe"), ButtonStyle.Primary, disabled: !open)
            .WithButton("Decline", ButtonId(ev.Id, "out"), ButtonStyle.Danger, disabled: !open)
            .WithButton("Withdraw", ButtonId(ev.Id, "withdraw"), ButtonStyle.Secondary, disabled: !open)
            .Build();
    }

    /// <summary>Re-renders the posted message. Failures are logged, not thrown (message may be deleted).</summary>
    public async Task RefreshAsync(SanctuaryEvent ev)
    {
        if (ev.MessageId == 0) return;
        try
        {
            if (await client.GetChannelAsync(ev.ChannelId) is not IMessageChannel channel) return;
            await channel.ModifyMessageAsync(ev.MessageId, m =>
            {
                m.Embed = BuildEmbed(ev);
                m.Components = BuildButtons(ev);
            });
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not refresh post for event {Event}", ev.Id);
        }
    }

    private bool IsPlaced(Signup s) => PartyService.IsPlaced(Layout, s);

    public static string Jump(SanctuaryEvent ev, ulong guildId) =>
        ev.MessageId == 0 ? $"#{ev.Id}" : $"[#{ev.Id}](https://discord.com/channels/{guildId}/{ev.ChannelId}/{ev.MessageId})";

    private EmbedBuilder Header(SanctuaryEvent ev, string title) => new EmbedBuilder()
        .WithTitle(title)
        .WithDescription($"<t:{Unix(ev.StartsAtUtc)}:F> (<t:{Unix(ev.StartsAtUtc)}:R>)" + (ev.Note is null ? "" : $"\n\n{ev.Note}"))
        .WithColor(ev.Status switch
        {
            EventStatus.Open => Color.Green,
            EventStatus.Closed => Color.LightGrey,
            _ => Color.Red
        });

    private void AddPartyFields(EmbedBuilder eb, List<Signup> active, bool detailed, bool inline, int reserve)
    {
        foreach (var (party, p) in Layout.Select((x, i) => (x, i)).Take(DiscordMaxFields - reserve))
        {
            var lines = party.Slots.Select((slot, i) =>
            {
                var s = active.FirstOrDefault(x => x.PartyIndex == p && x.SlotIndex == i);
                return $"`{i + 1}` {slot}: " + (s is null ? "—" : Line(s, detailed));
            });
            var filled = active.Count(x => x.PartyIndex == p && x.SlotIndex < party.Slots.Count);
            eb.AddField($"{party.Name} ({filled}/{party.Slots.Count})", Truncate(string.Join("\n", lines)), inline);
        }
    }

    private static void AddListField(EmbedBuilder eb, string title, IEnumerable<Signup> signups, bool detailed)
    {
        var list = signups.OrderBy(s => s.SignedAtUtc).ToList();
        eb.AddField($"{title} ({list.Count})", Truncate(list.Count == 0 ? "—" : string.Join("\n", list.Select(s => Line(s, detailed)))));
    }

    private static string Line(Signup s, bool detailed)
    {
        var m = s.Member;
        var tentative = s.Status == SignupStatus.Tentative ? " *(tentative)*" : "";
        return detailed
            ? $"<@{m.DiscordUserId}> {m.CharacterName} · {m.Class} · CP {m.CombatPower:N0}{tentative}"
            : $"{m.CharacterName} ({m.Class}){tentative}";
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
            longest.Value = v[..(v.Length / 2)] + "\n…";
        }
        return eb;
    }

    private static string StatusSuffix(EventStatus s) => s switch
    {
        EventStatus.Closed => " — closed",
        EventStatus.Cancelled => " — cancelled",
        _ => ""
    };

    private static string Truncate(string s) => s.Length <= DiscordFieldMax ? s : s[..(DiscordFieldMax - 2)] + "\n…";
}
