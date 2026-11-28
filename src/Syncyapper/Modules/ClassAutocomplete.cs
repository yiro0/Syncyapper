using Discord;
using Discord.Interactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Syncyapper.Modules;

/// <summary>Suggests classes from Sanctuary:Classes in config.</summary>
public sealed class ClassAutocomplete : AutocompleteHandler
{
    // Discord allows at most 25 autocomplete suggestions.
    private const int DiscordMaxChoices = 25;

    public override Task<AutocompletionResult> GenerateSuggestionsAsync(
        IInteractionContext ctx, IAutocompleteInteraction interaction, IParameterInfo parameter, IServiceProvider services)
    {
        var typed = interaction.Data.Current.Value?.ToString() ?? "";
        var classes = services.GetRequiredService<IOptionsMonitor<SanctuaryOptions>>().CurrentValue.Classes;

        var choices = classes
            .Where(c => c.Contains(typed, StringComparison.OrdinalIgnoreCase))
            .Take(DiscordMaxChoices)
            .Select(c => new AutocompleteResult(c, c));

        return Task.FromResult(AutocompletionResult.FromSuccess(choices));
    }
}
