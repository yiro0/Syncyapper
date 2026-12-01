using Discord;
using Microsoft.Extensions.Options;
using Syncyapper.Data;

namespace Syncyapper.Services;

/// <summary>The paged list of a server's members. CP and GS are shown only for those who gave them.</summary>
public sealed class MemberList(ClassIcons icons, INotifier notifier, IOptionsMonitor<ProfileOptions> options)
{
    public const string PageButton = "members-page";
    public const string AnyClass = "any";
    private const int DiscordDescriptionMax = 4096;

    public (Embed Embed, MessageComponent Buttons) Build(IEnumerable<Member> members, int page, string? characterClass)
    {
        var lines = members
            .Where(m => notifier.IsInServer(m.GuildId, m.DiscordUserId))
            .SelectMany(m => MemberService.Active(m).OrderByDescending(c => c.IsDefault).Select(c => (Member: m, Character: c)))
            .Where(x => characterClass is null || x.Character.Class == characterClass)
            .Select(x => Line(x.Member, x.Character))
            .ToList();
        var people = lines.Select(l => l[..l.IndexOf('>')]).Distinct().Count();

        var size = Math.Max(1, options.CurrentValue.MembersPageSize);
        var pages = Math.Max(1, (lines.Count + size - 1) / size);
        page = Math.Clamp(page, 0, pages - 1);
        var text = string.Join("\n", lines.Skip(page * size).Take(size));
        if (text.Length > DiscordDescriptionMax) text = text[..text.LastIndexOf('\n', DiscordDescriptionMax - 2)] + "\n…";

        var embed = new EmbedBuilder()
            .WithTitle(characterClass is null ? "Members" : $"Members – {characterClass}")
            .WithDescription(lines.Count == 0 ? "Nobody." : text)
            .WithFooter($"{people} people, {lines.Count} characters • page {page + 1}/{pages}")
            .Build();
        var buttons = new ComponentBuilder();
        if (pages > 1)
            buttons.WithButton("◀", Id(page - 1), ButtonStyle.Secondary, disabled: page == 0)
                .WithButton("▶", Id(page + 1), ButtonStyle.Secondary, disabled: page == pages - 1);
        return (embed, buttons.Build());

        string Id(int to) => $"{PageButton}:{to}:{characterClass ?? AnyClass}";
    }

    private string Line(Member m, Character c) =>
        $"<@{m.DiscordUserId}> {(c.IsDefault ? "⭐ " : "")}{c.FullName} · {icons.Label(c.Class)}{CombatPower.Suffix(c.CombatPower)}"
        + (c.GearScore is { } gs ? $" · GS {gs:N0}" : "")
        + (m.RegisteredByUserId is null ? "" : " · by a Lead");
}
