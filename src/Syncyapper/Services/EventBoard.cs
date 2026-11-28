using Discord;
using Discord.WebSocket;
using Microsoft.Extensions.Logging;
using Syncyapper.Data;

namespace Syncyapper.Services;

/// <summary>Renders an event's sign-up post (embed + buttons) and keeps the posted message in sync.</summary>
public sealed class EventBoard(DiscordSocketClient client, ILogger<EventBoard> logger)
{
    // Discord limits: embed field values max 1024 chars.
    private const int DiscordFieldMax = 1024;

    public const string ButtonPrefix = "evt";

    public static string ButtonId(int eventId, string action) => $"{ButtonPrefix}:{eventId}:{action}";

    public Embed BuildEmbed(SanctuaryEvent ev)
    {
        var unix = new DateTimeOffset(DateTime.SpecifyKind(ev.StartsAtUtc, DateTimeKind.Utc)).ToUnixTimeSeconds();
        var eb = new EmbedBuilder()
            .WithTitle($"{ev.Sanctuary}{StatusSuffix(ev.Status)}")
            .WithDescription($"<t:{unix}:F> (<t:{unix}:R>)" + (ev.Note is null ? "" : $"\n\n{ev.Note}"))
            .WithColor(ev.Status switch
            {
                EventStatus.Open => Color.Green,
                EventStatus.Closed => Color.LightGrey,
                _ => Color.Red
            })
            .WithFooter($"Event #{ev.Id}");

        foreach (var status in Enum.GetValues<SignupStatus>())
        {
            var list = ev.Signups
                .Where(s => s.Status == status && s.Member.IsRegistered)
                .OrderBy(s => s.SignedAtUtc)
                .ToList();
            eb.AddField($"{Title(status)} ({list.Count})", Truncate(list.Count == 0 ? "—" : string.Join("\n", list.Select(Line))), inline: status != SignupStatus.SignedUp);
        }
        return eb.Build();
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

    public static string Jump(SanctuaryEvent ev, ulong guildId) =>
        ev.MessageId == 0 ? $"#{ev.Id}" : $"[#{ev.Id}](https://discord.com/channels/{guildId}/{ev.ChannelId}/{ev.MessageId})";

    private static string Line(Signup s) => $"<@{s.Member.DiscordUserId}> {s.Member.CharacterName} · {s.Member.Class} · CP {s.Member.CombatPower:N0}";

    private static string Title(SignupStatus s) => s switch
    {
        SignupStatus.SignedUp => "Signed up",
        SignupStatus.Tentative => "Tentative",
        SignupStatus.Declined => "Declined",
        _ => s.ToString()
    };

    private static string StatusSuffix(EventStatus s) => s switch
    {
        EventStatus.Closed => " — closed",
        EventStatus.Cancelled => " — cancelled",
        _ => ""
    };

    private static string Truncate(string s) => s.Length <= DiscordFieldMax ? s : s[..(DiscordFieldMax - 2)] + "\n…";
}
