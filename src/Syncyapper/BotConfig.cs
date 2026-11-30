using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.EnvironmentVariables;

namespace Syncyapper;

public static class BotConfig
{
    /// <summary>Where a setting's value comes from, for the log. Never the value itself.</summary>
    public static string SourceOf(IConfigurationRoot config, string key) =>
        config.Providers.LastOrDefault(p => p.TryGet(key, out var value) && !string.IsNullOrEmpty(value)) switch
        {
            null => "nowhere",
            EnvironmentVariablesConfigurationProvider => "environment variable",
            FileConfigurationProvider { Source.Path: "secrets.json" } => "user secrets",
            FileConfigurationProvider file => file.Source.Path ?? "file",
            var other => other.GetType().Name
        };

    /// <summary>
    /// Sources on top of appsettings.json, later ones win: user secrets (shared by every copy of the project),
    /// appsettings.Local.json (only this folder), SYNCY_ environment variables.
    /// </summary>
    public static IConfigurationBuilder AddBotSources(this IConfigurationBuilder config) => config
        .AddJsonFile("help.json", optional: true, reloadOnChange: true)
        .AddUserSecrets<BotOptions>(optional: true)
        .AddJsonFile("appsettings.Local.json", optional: true)
        .AddEnvironmentVariables("SYNCY_");
}
