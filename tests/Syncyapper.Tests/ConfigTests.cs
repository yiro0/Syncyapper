using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.EnvironmentVariables;

namespace Syncyapper.Tests;

public sealed class ConfigTests
{
    [Fact]
    public void Folder_settings_override_user_secrets_and_environment_overrides_both()
    {
        var builder = new ConfigurationBuilder().AddBotSources();

        var order = builder.Sources.Select(s => s switch
        {
            FileConfigurationSource f => Path.GetFileName(f.Path),
            EnvironmentVariablesConfigurationSource => "environment",
            _ => "other"
        }).ToList();

        Assert.Equal(["secrets.json", "appsettings.Local.json", "environment"], order.Where(o => o != "help.json"));
    }
}
