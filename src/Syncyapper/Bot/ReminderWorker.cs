using Discord;
using Discord.WebSocket;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Syncyapper.Services;

namespace Syncyapper.Bot;

/// <summary>Checks regularly whether sign-ups should close, a post is outdated or any reminder is due.</summary>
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
            await Safely("Closing sign-ups", CloseDue);
            await Safely("Updating posts", s => s.GetRequiredService<PostSync>().RunAsync());
            await Safely("Reminder check", s => s.GetRequiredService<ReminderService>().RunAsync());
        }
    }

    private async Task CloseDue(IServiceProvider services)
    {
        var closed = await services.GetRequiredService<EventService>()
            .CloseDueAsync(id => client.GetGuild(id) is not null, client.CurrentUser.Id);
        var posts = services.GetRequiredService<EventPosts>();
        foreach (var ev in closed) await posts.RefreshAsync(ev);
    }

    private async Task Safely(string what, Func<IServiceProvider, Task> step)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await step(scope.ServiceProvider);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{What} failed", what);
        }
    }
}
