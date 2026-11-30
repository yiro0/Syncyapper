using Discord;

namespace Syncyapper.Services;

/// <summary>Builds the /help guide from help.json, showing only what the user can use.</summary>
public static class HelpText
{
    public static Embed[] Build(IEnumerable<HelpLine> lines, bool lead, bool admin) => lines
        .Where(l => l.For switch { HelpFor.Lead => lead, HelpFor.Admin => admin, _ => true })
        .GroupBy(l => l.For)
        .OrderBy(g => g.Key)
        .Select(g => new EmbedBuilder()
            .WithTitle(g.Key switch { HelpFor.Lead => "Lead", HelpFor.Admin => "Admin", _ => "Syncyapper" })
            .WithDescription(string.Join("\n", g.Select(l => $"`{l.Command}` — [PL] {l.Pl} [EN] {l.En}")))
            .Build())
        .ToArray();
}
