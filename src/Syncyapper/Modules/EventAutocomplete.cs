using System.Globalization;
using Discord;
using Discord.Interactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Syncyapper.Services;

namespace Syncyapper.Modules;

/// <summary>Suggests open events as "#id Sanctuary – date" (value = event id).</summary>
public sealed class OpenEventAutocomplete : AutocompleteHandler
{
    private const int DiscordMaxChoices = 25;

    public override async Task<AutocompletionResult> GenerateSuggestionsAsync(
        IInteractionContext ctx, IAutocompleteInteraction interaction, IParameterInfo parameter, IServiceProvider services)
    {
        var typed = interaction.Data.Current.Value?.ToString() ?? "";
        await using var scope = services.CreateAsyncScope();
        var opt = scope.ServiceProvider.GetRequiredService<IOptionsSnapshot<EventOptions>>().Value;
        var zone = TryZone(opt.TimeZone);
        var events = await scope.ServiceProvider.GetRequiredService<EventService>().ListOpenAsync(interaction.GuildId ?? 0);

        var choices = events
            .Select(e => (e.Id, Name: $"#{e.Id} {e.Sanctuary} – {TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(e.StartsAtUtc, DateTimeKind.Utc), zone).ToString(opt.DateTimeFormat, CultureInfo.InvariantCulture)}"))
            .Where(c => c.Name.Contains(typed, StringComparison.OrdinalIgnoreCase))
            .Take(DiscordMaxChoices)
            .Select(c => new AutocompleteResult(c.Name, c.Id));

        return AutocompletionResult.FromSuccess(choices);
    }

    private static TimeZoneInfo TryZone(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.Utc; }
    }
}

/// <summary>Suggests sanctuary names from Events:Sanctuaries.</summary>
public sealed class SanctuaryAutocomplete : AutocompleteHandler
{
    private const int DiscordMaxChoices = 25;

    public override Task<AutocompletionResult> GenerateSuggestionsAsync(
        IInteractionContext ctx, IAutocompleteInteraction interaction, IParameterInfo parameter, IServiceProvider services)
    {
        var typed = interaction.Data.Current.Value?.ToString() ?? "";
        var names = services.GetRequiredService<IOptionsMonitor<EventOptions>>().CurrentValue.Sanctuaries;
        var choices = names
            .Where(n => n.Contains(typed, StringComparison.OrdinalIgnoreCase))
            .Take(DiscordMaxChoices)
            .Select(n => new AutocompleteResult(n, n));
        return Task.FromResult(AutocompletionResult.FromSuccess(choices));
    }
}
