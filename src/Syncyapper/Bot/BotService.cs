using System.Collections.Concurrent;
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

    /// <summary>Servers that already have the commands since the bot started.</summary>
    private readonly ConcurrentDictionary<ulong, bool> _registered = new();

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
        client.JoinedGuild += OnJoinedGuild;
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

    /// <summary>Runs on every new connection, so slow work goes to the background: waiting here holds up the connection.</summary>
    private Task OnReady()
    {
        logger.LogInformation("Logged in as {User}, serving {Count} server(s)", client.CurrentUser, client.Guilds.Count);
        stale.AddAll();
        _ = Task.Run(RegisterAllCommands);
        _ = Task.Run(LoadIcons);
        return Task.CompletedTask;
    }

    private async Task RegisterAllCommands()
    {
        foreach (var guild in client.Guilds.Where(g => !_registered.ContainsKey(g.Id)).ToList()) await RegisterCommands(guild);
    }

    private Task OnJoinedGuild(SocketGuild guild)
    {
        _ = Task.Run(() => RegisterCommands(guild));
        return Task.CompletedTask;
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
            _registered[guild.Id] = true;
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
                await Tell(interaction, "Something went wrong.");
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

        await Tell(ctx.Interaction, message);
    }

    private async Task Tell(IDiscordInteraction interaction, string message)
    {
        try
        {
            if (!interaction.HasResponded) await interaction.RespondAsync(message, ephemeral: true);
            else await interaction.FollowupAsync(message, ephemeral: true);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Could not answer {User}: {Reason}", interaction.User.Id, ex.Message);
        }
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
