using Discord.Interactions;

namespace Syncyapper.Modules;

/// <summary>
/// Acknowledges every command and click before doing anything, so a slow connection can't make Discord give up on it.
/// Answers go out with FollowupAsync and are visible only to the user.
/// </summary>
public abstract class BotModule : InteractionModuleBase<SocketInteractionContext>
{
    protected ulong GuildId => Context.Interaction.GuildId!.Value;

    public override Task BeforeExecuteAsync(ICommandInfo command) => DeferAsync(ephemeral: true);

    protected static string Outdated(bool updated) => updated ? ""
        : "\n⚠️ It's saved, but I couldn't update the post. If the connection was the problem, I'll update it once it's back.";
}
