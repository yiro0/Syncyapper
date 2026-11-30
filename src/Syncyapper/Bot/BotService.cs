using System.Reflection;
using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Syncyapper.Modules;
using Syncyapper.Services;

namespace Syncyapper.Bot;

/// <summary>Connects to Discord, registers slash commands in every server and routes interactions.</summary>
public sealed class BotService(
    DiscordSocketClient client,
    InteractionService interactions,
    IServiceProvider services,
    IOptions<BotOptions> options,
    IOptionsMonitor<SanctuaryOptions> sanctuary,
    ClassIcons icons,
    StalePosts stale,
    ILogger<BotService> logger) : IHostedService
{
    private readonly BotOptions _opt = options.Value;

    public async Task StartAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_opt.Token))
            throw new InvalidOperationException(
                "Bot:Token is missing. From the repo root run: dotnet user-secrets set \"Bot:Token\" \"<token>\" --project src/Syncyapper " +
                "(or set the SYNCY_Bot__Token environment variable, or put it in src/Syncyapper/appsettings.Local.json).");

        if (sanctuary.CurrentValue.Classes.Count == 0)
            throw new InvalidOperationException("Missing config: Sanctuary:Classes.");

        interactions.AddTypeConverter<CharacterClass>(new CharacterClassConverter(sanctuary));

        client.Log += LogDiscord;
        interactions.Log += LogDiscord;
        client.Ready += OnReady;
        client.JoinedGuild += RegisterCommands;
        client.InteractionCreated += OnInteraction;
        interactions.InteractionExecuted += OnInteractionExecuted;

        await interactions.AddModulesAsync(Assembly.GetExecutingAssembly(), services);
        await client.LoginAsync(TokenType.Bot, _opt.Token);
        await client.StartAsync();
    }

    public async Task StopAsync(CancellationToken ct)
    {
        await client.StopAsync();
        await client.LogoutAsync();
    }

    private async Task OnReady()
    {
        logger.LogInformation("Logged in as {User}, serving {Count} server(s)", client.CurrentUser, client.Guilds.Count);
        foreach (var guild in client.Guilds) await RegisterCommands(guild);
        stale.AddAll();
        _ = Task.Run(LoadIcons);
    }

    private async Task LoadIcons()
    {
        try
        {
            await icons.LoadAsync(new ApplicationEmojiStore(client));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not load class icons");
        }
    }

    private async Task RegisterCommands(SocketGuild guild)
    {
        try
        {
            await interactions.RegisterCommandsToGuildAsync(guild.Id);
            logger.LogInformation("Commands registered to {Guild} ({GuildId})", guild.Name, guild.Id);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not register commands to {Guild} ({GuildId})", guild.Name, guild.Id);
        }
    }

    private async Task OnInteraction(SocketInteraction interaction)
    {
        try
        {
            var ctx = new SocketInteractionContext(client, interaction);
            await interactions.ExecuteCommandAsync(ctx, services);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Interaction failed");
            if (interaction.Type is InteractionType.ApplicationCommand && !interaction.HasResponded)
                await interaction.RespondAsync("Something went wrong.", ephemeral: true);
        }
    }

    private async Task OnInteractionExecuted(ICommandInfo command, IInteractionContext ctx, IResult result)
    {
        if (result.IsSuccess) return;

        var message = result.Error switch
        {
            InteractionCommandError.UnmetPrecondition => result.ErrorReason,
            InteractionCommandError.Exception => "Something went wrong.",
            _ => result.ErrorReason
        };

        if (result is ExecuteResult { Exception: { } ex })
            logger.LogError(ex, "Command {Command} by {User} failed", command?.Name, ctx.User.Id);
        else if (result.Error is InteractionCommandError.Exception)
            logger.LogError("Command {Command} by {User} failed: {Reason}", command?.Name, ctx.User.Id, result.ErrorReason);
        else
            logger.LogDebug("Command {Command} rejected: {Error} {Reason}", command?.Name, result.Error, result.ErrorReason);

        if (!ctx.Interaction.HasResponded)
            await ctx.Interaction.RespondAsync(message, ephemeral: true);
        else
            await ctx.Interaction.FollowupAsync(message, ephemeral: true);
    }

    private Task LogDiscord(LogMessage msg)
    {
        var level = msg.Severity switch
        {
            LogSeverity.Critical => LogLevel.Critical,
            LogSeverity.Error => LogLevel.Error,
            LogSeverity.Warning => LogLevel.Warning,
            LogSeverity.Info => LogLevel.Information,
            LogSeverity.Verbose => LogLevel.Debug,
            _ => LogLevel.Trace
        };
        logger.Log(level, msg.Exception, "[{Source}] {Message}", msg.Source, msg.Message);
        return Task.CompletedTask;
    }
}
