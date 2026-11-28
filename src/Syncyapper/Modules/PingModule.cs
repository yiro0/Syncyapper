using Discord.Interactions;

namespace Syncyapper.Modules;

public sealed class PingModule : InteractionModuleBase<SocketInteractionContext>
{
    [SlashCommand("ping", "Check if the bot is alive")]
    public Task Ping() => RespondAsync($"Pong! {Context.Client.Latency} ms", ephemeral: true);
}
