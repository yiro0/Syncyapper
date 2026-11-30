using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.EnvironmentVariables;

namespace Syncyapper.Tests;

public sealed class ConfigTests
{
    [Fact]
    public void Source_of_a_value_names_where_it_won_and_never_the_value()
    {
        var name = $"SYNCYTEST{Guid.NewGuid():N}_";
        Environment.SetEnvironmentVariable(name + "Bot__Token", "secret");
        try
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection([new("Bot:Token", "other")])
                .AddEnvironmentVariables(name)
                .Build();

            Assert.Equal("environment variable", BotConfig.SourceOf(config, "Bot:Token"));
            Assert.Equal("nowhere", BotConfig.SourceOf(config, "Bot:Missing"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(name + "Bot__Token", null);
        }
    }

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
