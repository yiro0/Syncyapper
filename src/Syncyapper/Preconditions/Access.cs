using Discord;
using Discord.Interactions;
using Microsoft.Extensions.DependencyInjection;
using Syncyapper.Data;
using Syncyapper.Services;

namespace Syncyapper.Preconditions;

public static class Access
{
    public static async Task<bool> HasAsync(IInteractionContext ctx, IServiceProvider services, RoleKind kind)
    {
        if (ctx.Interaction.GuildId is not { } guildId || ctx.User is not IGuildUser user) return false;
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<GuildSettingsService>().HasAccessAsync(guildId, user.RoleIds, kind);
    }
}

/// <summary>Only users with one of the server's Lead roles.</summary>
public sealed class RequireLeadAttribute : PreconditionAttribute
{
    public override async Task<PreconditionResult> CheckRequirementsAsync(IInteractionContext ctx, ICommandInfo cmd, IServiceProvider services) =>
        await Access.HasAsync(ctx, services, RoleKind.Lead)
            ? PreconditionResult.FromSuccess()
            : PreconditionResult.FromError("Only Leads can use this. If the bot is new here, the server owner needs to run `/setup`.");
}

/// <summary>Users with one of the server's Member roles (Leads pass too).</summary>
public sealed class RequireMemberAttribute : PreconditionAttribute
{
    public override async Task<PreconditionResult> CheckRequirementsAsync(IInteractionContext ctx, ICommandInfo cmd, IServiceProvider services) =>
        await Access.HasAsync(ctx, services, RoleKind.Member)
            ? PreconditionResult.FromSuccess()
            : PreconditionResult.FromError("You need the Member role to use this. If the bot is new here, the server owner needs to run `/setup`.");
}

/// <summary>The server owner or a Lead.</summary>
public sealed class RequireOwnerOrLeadAttribute : PreconditionAttribute
{
    public override async Task<PreconditionResult> CheckRequirementsAsync(IInteractionContext ctx, ICommandInfo cmd, IServiceProvider services) =>
        ctx.Guild?.OwnerId == ctx.User.Id || await Access.HasAsync(ctx, services, RoleKind.Lead)
            ? PreconditionResult.FromSuccess()
            : PreconditionResult.FromError("Only the server owner or a Lead can use this.");
}
