using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Syncyapper.Data;
using Syncyapper.Modules;
using Syncyapper.Preconditions;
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
            .AddScoped<EventService>().AddScoped<EventBoard>().AddScoped<ManagePanel>().AddScoped<ReminderPanel>().AddSingleton<PeoplePicks>().AddSingleton<StalePosts>().AddSingleton<MemberList>().AddScoped<EventPosts>().AddScoped<EventBackupService>().AddSingleton<BackupFiles>().AddHttpClient().AddScoped<PartyService>()
            .AddScoped<ReminderService>().AddScoped<ReminderSettingsService>().AddSingleton<INotifier, FakeNotifier>()
            .AddSingleton<GameServers>().AddSingleton<ClassIcons>()
            .Configure<List<HelpLine>>(o => o.AddRange(Help))
            .Configure<SanctuaryOptions>(o => o.Classes = ["Cleric"])
            .BuildServiceProvider();
        _commands.AddTypeConverter<CharacterClass>(
            new CharacterClassConverter(services.GetRequiredService<IOptionsMonitor<SanctuaryOptions>>()));
        await _commands.AddModulesAsync(typeof(BotDbContext).Assembly, services);
    }

    private static List<HelpLine> Help => new ConfigurationBuilder()
        .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "help.json"))
        .Build().GetSection("Help").Get<List<HelpLine>>()!;

    [Fact]
    public void Help_explains_exactly_the_commands_that_exist()
    {
        var real = _commands.SlashCommands
            .Select(FullName);

        Assert.Equal(real.Order(), Help.Select(l => l.Command).Order());
    }

    [Fact]
    public void Every_command_and_click_is_acknowledged_first()
    {
        var modules = typeof(BotDbContext).Assembly.GetTypes().Where(t => !t.IsAbstract && typeof(IInteractionModuleBase).IsAssignableFrom(t));
        Assert.All(modules, m => Assert.True(typeof(BotModule).IsAssignableFrom(m), m.Name));
    }

    [Fact]
    public void Help_has_both_languages_for_every_command()
    {
        Assert.All(Help, l => Assert.False(string.IsNullOrWhiteSpace(l.Pl) || string.IsNullOrWhiteSpace(l.En), l.Command));
    }

    [Fact]
    public void Lead_only_commands_are_explained_to_leads_only()
    {
        var leadOnly = _commands.SlashCommands
            .Where(c => c.Module.Preconditions.OfType<RequireLeadAttribute>().Any())
            .Select(FullName);

        Assert.Equal(leadOnly.Order(), Help.Where(l => l.For == HelpFor.Lead).Select(l => l.Command).Order());
    }

    [Fact]
    public void Whole_help_fits_in_one_discord_message()
    {
        var embeds = HelpText.Build(Help, lead: true, admin: true);

        Assert.True(embeds.Sum(e => e.Length) <= 6000);
        Assert.All(embeds, e => Assert.True(e.Description.Length <= 4096));
    }

    [Fact]
    public void Lead_commands_also_offer_closed_events()
    {
        var pickers = _commands.SlashCommands
            .Where(c => c.Module.Preconditions.OfType<RequireLeadAttribute>().Any())
            .SelectMany(c => c.Parameters.Where(p => p.Name == "event").Select(p => (Command: FullName(c), Handler: p.AutocompleteHandler?.GetType())))
            .ToList();

        Assert.NotEmpty(pickers);
        Assert.All(pickers, p => Assert.Equal(p.Command switch
        {
            "/event reopen" => typeof(ReopenableEventAutocomplete),
            "/event close" => typeof(OpenEventAutocomplete),
            _ => typeof(ManagedEventAutocomplete)
        }, p.Handler));
    }

    private static string FullName(SlashCommandInfo c) => "/" + (c.Module.SlashGroupName is { } group ? $"{group} " : "") + c.Name;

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
