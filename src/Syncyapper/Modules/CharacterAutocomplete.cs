using Discord;
using Discord.Interactions;
using Microsoft.Extensions.DependencyInjection;
using Syncyapper.Services;

namespace Syncyapper.Modules;

/// <summary>Searchable game servers from GameServers (value = tag).</summary>
public sealed class GameServerAutocomplete : AutocompleteHandler
{
    private const int DiscordMaxChoices = 25;

    public override Task<AutocompletionResult> GenerateSuggestionsAsync(
        IInteractionContext ctx, IAutocompleteInteraction interaction, IParameterInfo parameter, IServiceProvider services)
    {
        var typed = interaction.Data.Current.Value?.ToString();
        var choices = services.GetRequiredService<GameServers>().Search(typed)
            .Take(DiscordMaxChoices)
            .Select(s => new AutocompleteResult($"{s.Name} [{s.Tag}] – {s.Faction}", s.Tag));
        return Task.FromResult(AutocompletionResult.FromSuccess(choices));
    }
}

/// <summary>The user's own characters (value = character id).</summary>
public sealed class OwnCharacterAutocomplete : AutocompleteHandler
{
    private const int DiscordMaxChoices = 25;

    public override async Task<AutocompletionResult> GenerateSuggestionsAsync(
        IInteractionContext ctx, IAutocompleteInteraction interaction, IParameterInfo parameter, IServiceProvider services)
    {
        var typed = interaction.Data.Current.Value?.ToString() ?? "";
        await using var scope = services.CreateAsyncScope();
        var characters = await scope.ServiceProvider.GetRequiredService<MemberService>()
            .CharactersAsync(interaction.GuildId ?? 0, interaction.User.Id);
        var choices = characters
            .Where(c => c.FullName.Contains(typed, StringComparison.OrdinalIgnoreCase))
            .Take(DiscordMaxChoices)
            .Select(c => new AutocompleteResult($"{c.FullName} – {c.Class}{(c.IsDefault ? " (default)" : "")}", c.Id));
        return AutocompletionResult.FromSuccess(choices);
    }
}
