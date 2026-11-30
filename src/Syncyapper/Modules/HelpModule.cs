using Discord;
using Discord.Interactions;
using Microsoft.Extensions.Options;
using Syncyapper.Data;
using Syncyapper.Preconditions;
using Syncyapper.Services;

namespace Syncyapper.Modules;

[RequireContext(ContextType.Guild)]
public sealed class HelpModule(IOptionsMonitor<List<HelpLine>> help, IServiceProvider services) : InteractionModuleBase<SocketInteractionContext>
{
    [SlashCommand("help", "Pomoc / Help")]
    public async Task Help()
    {
        var lead = await Access.HasAsync(Context, services, RoleKind.Lead);
        var admin = Context.User is IGuildUser { GuildPermissions.Administrator: true };
        await RespondAsync(embeds: HelpText.Build(help.CurrentValue, lead, admin), ephemeral: true);
    }
}
