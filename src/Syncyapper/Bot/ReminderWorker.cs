using Discord;
using Discord.WebSocket;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Syncyapper.Services;

namespace Syncyapper.Bot;

/// <summary>Checks regularly whether any reminder is due.</summary>
public sealed class ReminderWorker(
    DiscordSocketClient client,
    IServiceScopeFactory scopes,
    IOptionsMonitor<ReminderOptions> options,
    ILogger<ReminderWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var rules = ReminderRules.Parse(options.CurrentValue.Default, options.CurrentValue);
        if (!rules.Ok) logger.LogError("Reminders:Default can't be read, the Default preset sends nothing: {Error}", rules.Error);

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, options.CurrentValue.CheckSeconds)));
        while (await timer.WaitForNextTickAsync(ct))
        {
            if (client.ConnectionState != ConnectionState.Connected) continue;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<ReminderService>().RunAsync();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Reminder check failed");
            }
        }
    }
}
