using Discord;
using Discord.Interactions;
using Microsoft.Extensions.Options;

namespace Syncyapper.Modules;

/// <summary>A class name from Sanctuary:Classes.</summary>
public sealed record CharacterClass(string Name);

/// <summary>
/// Shows Sanctuary:Classes as a fixed dropdown on slash commands (no free text) and validates the value.
/// Choices are sent to Discord when commands are registered, so a config change needs a bot restart.
/// </summary>
public sealed class CharacterClassConverter(IOptionsMonitor<SanctuaryOptions> sanctuary) : TypeConverter<CharacterClass>
{
    private const int DiscordMaxChoices = 25;

    public override ApplicationCommandOptionType GetDiscordType() => ApplicationCommandOptionType.String;

    public override void Write(ApplicationCommandOptionProperties properties, IParameterInfo parameter)
    {
        properties.Choices = sanctuary.CurrentValue.Classes
            .Take(DiscordMaxChoices)
            .Select(c => new ApplicationCommandOptionChoiceProperties { Name = c, Value = c })
            .ToList();
    }

    public override Task<TypeConverterResult> ReadAsync(IInteractionContext context, IApplicationCommandInteractionDataOption option, IServiceProvider services)
    {
        var value = option.Value?.ToString()?.Trim();
        var match = sanctuary.CurrentValue.Classes.FirstOrDefault(c => string.Equals(c, value, StringComparison.OrdinalIgnoreCase));
        return Task.FromResult(match is null
            ? TypeConverterResult.FromError(InteractionCommandError.ConvertFailed, $"Unknown class `{value}`. Pick one from the list.")
            : TypeConverterResult.FromSuccess(new CharacterClass(match)));
    }
}
