using Microsoft.Extensions.Configuration;

namespace Syncyapper;

public static class BotConfig
{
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
