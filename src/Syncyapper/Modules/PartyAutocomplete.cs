using Discord;
using Discord.Interactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Syncyapper.Services;

namespace Syncyapper.Modules;

/// <summary>Parties from Sanctuary:Parties (value = index).</summary>
public sealed class PartyNameAutocomplete : AutocompleteHandler
{
    private const int DiscordMaxChoices = 25;

    public override Task<AutocompletionResult> GenerateSuggestionsAsync(
        IInteractionContext ctx, IAutocompleteInteraction interaction, IParameterInfo parameter, IServiceProvider services)
    {
        var typed = interaction.Data.Current.Value?.ToString() ?? "";
        var layout = services.GetRequiredService<IOptionsMonitor<SanctuaryOptions>>().CurrentValue.Parties;
        var choices = layout
            .Select((p, i) => (p.Name, i))
            .Where(p => p.Name.Contains(typed, StringComparison.OrdinalIgnoreCase))
            .Take(DiscordMaxChoices)
            .Select(p => new AutocompleteResult(p.Name, p.i));
        return Task.FromResult(AutocompletionResult.FromSuccess(choices));
    }
}

/// <summary>Slots of the party chosen in the "party" option, showing who holds each (value = index).</summary>
public sealed class PartySlotAutocomplete : AutocompleteHandler
{
    private const int DiscordMaxChoices = 25;

    public override async Task<AutocompletionResult> GenerateSuggestionsAsync(
        IInteractionContext ctx, IAutocompleteInteraction interaction, IParameterInfo parameter, IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var parties = scope.ServiceProvider.GetRequiredService<PartyService>();
        var options = interaction.Data.Options;

        if (!TryInt(options.FirstOrDefault(o => o.Name == "party")?.Value, out var partyIndex) || partyIndex < 0 || partyIndex >= parties.Layout.Count)
            return AutocompletionResult.FromSuccess([new AutocompleteResult("Pick a party first", -1)]);

        var ev = TryInt(options.FirstOrDefault(o => o.Name == "event")?.Value, out var eventId)
            ? await parties.GetEventAsync(interaction.GuildId ?? 0, eventId)
            : null;

        var typed = interaction.Data.Current.Value?.ToString() ?? "";
        var choices = parties.Layout[partyIndex].Slots
            .Select((slot, i) =>
            {
                var holder = ev?.Signups.FirstOrDefault(s => s.PartyIndex == partyIndex && s.SlotIndex == i)?.Member;
                return (Name: $"{i + 1}. {slot} — {(holder is null ? "empty" : $"{holder.CharacterName} ({holder.Class})")}", i);
            })
            .Where(c => c.Name.Contains(typed, StringComparison.OrdinalIgnoreCase))
            .Take(DiscordMaxChoices)
            .Select(c => new AutocompleteResult(c.Name, c.i));

        return AutocompletionResult.FromSuccess(choices);
    }

    private static bool TryInt(object? value, out int result)
    {
        result = 0;
        return value is not null && int.TryParse(value.ToString(), out result);
    }
}
