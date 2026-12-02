using Discord.Interactions;

namespace Syncyapper.Modules;

public sealed class PingModule : BotModule
{
    [SlashCommand("ping", "Check if the bot is alive")]
    public Task Ping() => FollowupAsync($"Pong! {Context.Client.Latency} ms", ephemeral: true);
}
