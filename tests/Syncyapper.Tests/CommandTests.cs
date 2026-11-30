using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Syncyapper.Data;
using Syncyapper.Modules;
using Syncyapper.Services;

namespace Syncyapper.Tests;

/// <summary>Builds the real commands the way the bot does, without connecting to Discord.</summary>
public sealed class CommandTests : IAsyncLifetime
{
    private readonly InteractionService _commands = new(new DiscordSocketClient());

    public async Task InitializeAsync()
    {
        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(new DiscordSocketClient())
            .AddSingleton(TimeProvider.System)
            .AddDbContext<BotDbContext>(o => o.UseSqlite("Data Source=:memory:"))
            .AddScoped<AuditLog>().AddScoped<GuildSettingsService>().AddScoped<MemberService>()
            .AddScoped<EventService>().AddScoped<EventBoard>().AddScoped<PartyService>()
            .AddSingleton<GameServers>()
            .Configure<SanctuaryOptions>(o => o.Classes = ["Cleric"])
            .BuildServiceProvider();
        _commands.AddTypeConverter<CharacterClass>(
            new CharacterClassConverter(services.GetRequiredService<IOptionsMonitor<SanctuaryOptions>>()));
        await _commands.AddModulesAsync(typeof(BotDbContext).Assembly, services);
    }

    private SlashCommandInfo Command(string name) => _commands.SlashCommands.Single(c => c.Name == name);

    [Fact]
    public void Setup_is_hidden_from_and_refused_to_non_admins()
    {
        var setup = Command("setup");

        Assert.Equal(GuildPermission.Administrator, setup.Module.DefaultMemberPermissions ?? setup.DefaultMemberPermissions);
        var checks = setup.Module.Preconditions.Concat(setup.Preconditions).OfType<RequireUserPermissionAttribute>();
        Assert.Contains(checks, c => c.GuildPermission == GuildPermission.Administrator);
    }

    [Theory]
    [InlineData("setup", "voice_channel", ChannelType.Voice)]
    [InlineData("setup", "signup_channel", ChannelType.Text)]
    [InlineData("create", "voice", ChannelType.Voice)]
    public void Channel_options_offer_the_right_kind_of_channel(string command, string option, ChannelType offered)
    {
        var parameter = Command(command).Parameters.Single(p => p.Name == option);
        Assert.Contains(offered, Offered(parameter));
        Assert.DoesNotContain(offered == ChannelType.Voice ? ChannelType.Text : ChannelType.Voice, Offered(parameter));
    }

    private static IEnumerable<ChannelType> Offered(SlashCommandParameterInfo parameter)
    {
        var properties = new ApplicationCommandOptionProperties();
        parameter.TypeConverter.Write(properties, parameter);
        return (properties.ChannelTypes ?? []).Concat(parameter.ChannelTypes);
    }

    public Task DisposeAsync()
    {
        _commands.Dispose();
        return Task.CompletedTask;
    }
}
