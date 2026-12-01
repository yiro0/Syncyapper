using System.Globalization;
using Discord;
using Discord.Interactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Syncyapper.Data;
using Syncyapper.Services;

namespace Syncyapper.Modules;

/// <summary>Open events, for answering and closing.</summary>
public sealed class OpenEventAutocomplete : EventAutocomplete
{
    protected override Task<List<SanctuaryEvent>> List(EventService events, ulong guildId) => events.ListOpenAsync(guildId);
}

/// <summary>Open and closed events, for Leads.</summary>
public sealed class ManagedEventAutocomplete : EventAutocomplete
{
    protected override Task<List<SanctuaryEvent>> List(EventService events, ulong guildId) => events.ListManagedAsync(guildId);
}

/// <summary>Closed and cancelled events.</summary>
public sealed class ReopenableEventAutocomplete : EventAutocomplete
{
    protected override Task<List<SanctuaryEvent>> List(EventService events, ulong guildId) => events.ListReopenableAsync(guildId);
}

/// <summary>Suggests events as "#id Sanctuary – date" (value = event id).</summary>
public abstract class EventAutocomplete : AutocompleteHandler
{
    protected abstract Task<List<SanctuaryEvent>> List(EventService events, ulong guildId);

    private const int DiscordMaxChoices = 25;

    public override async Task<AutocompletionResult> GenerateSuggestionsAsync(
        IInteractionContext ctx, IAutocompleteInteraction interaction, IParameterInfo parameter, IServiceProvider services)
    {
        var typed = interaction.Data.Current.Value?.ToString() ?? "";
        await using var scope = services.CreateAsyncScope();
        var opt = scope.ServiceProvider.GetRequiredService<IOptionsSnapshot<EventOptions>>().Value;
        var service = scope.ServiceProvider.GetRequiredService<EventService>();
        var zone = TryZone(await service.TimeZoneAsync(interaction.GuildId ?? 0));
        var events = await List(service, interaction.GuildId ?? 0);

        var choices = events
            .Select(e => (e.Id, Name: $"#{e.Id} {e.Sanctuary} – {TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(e.StartsAtUtc, DateTimeKind.Utc), zone).ToString(opt.DateTimeFormat, CultureInfo.InvariantCulture)}{Suffix(e.Status)}"))
            .Where(c => c.Name.Contains(typed, StringComparison.OrdinalIgnoreCase))
            .Take(DiscordMaxChoices)
            .Select(c => new AutocompleteResult(c.Name, c.Id));

        return AutocompletionResult.FromSuccess(choices);
    }

    private static string Suffix(EventStatus status) => status switch
    {
        EventStatus.Closed => " (closed)",
        EventStatus.Cancelled => " (cancelled)",
        _ => ""
    };

    private static TimeZoneInfo TryZone(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.Utc; }
    }
}

/// <summary>Suggests time zones from Events:TimeZones.</summary>
public sealed class TimeZoneAutocomplete : AutocompleteHandler
{
    private const int DiscordMaxChoices = 25;

    public override Task<AutocompletionResult> GenerateSuggestionsAsync(
        IInteractionContext ctx, IAutocompleteInteraction interaction, IParameterInfo parameter, IServiceProvider services)
    {
        var typed = interaction.Data.Current.Value?.ToString() ?? "";
        var zones = services.GetRequiredService<IOptionsMonitor<EventOptions>>().CurrentValue.TimeZones;
        return Task.FromResult(AutocompletionResult.FromSuccess(zones
            .Where(z => z.Contains(typed, StringComparison.OrdinalIgnoreCase))
            .Take(DiscordMaxChoices)
            .Select(z => new AutocompleteResult(z, z))));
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
