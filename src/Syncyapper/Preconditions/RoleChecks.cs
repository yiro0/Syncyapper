using Discord;
using Discord.Interactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Syncyapper.Preconditions;

/// <summary>Only users with the configured Lead role.</summary>
public sealed class RequireLeadAttribute : PreconditionAttribute
{
    public override Task<PreconditionResult> CheckRequirementsAsync(IInteractionContext ctx, ICommandInfo cmd, IServiceProvider services)
    {
        var opt = services.GetRequiredService<IOptions<BotOptions>>().Value;
        return Task.FromResult(HasRole(ctx, opt.LeadRoleId)
            ? PreconditionResult.FromSuccess()
            : PreconditionResult.FromError("Only Leads can use this."));
    }

    internal static bool HasRole(IInteractionContext ctx, ulong roleId) =>
        ctx.User is IGuildUser gu && gu.RoleIds.Contains(roleId);
}

/// <summary>Users with the Member role (Leads pass too).</summary>
public sealed class RequireMemberAttribute : PreconditionAttribute
{
    public override Task<PreconditionResult> CheckRequirementsAsync(IInteractionContext ctx, ICommandInfo cmd, IServiceProvider services)
    {
        var opt = services.GetRequiredService<IOptions<BotOptions>>().Value;
        var ok = RequireLeadAttribute.HasRole(ctx, opt.MemberRoleId) || RequireLeadAttribute.HasRole(ctx, opt.LeadRoleId);
        return Task.FromResult(ok
            ? PreconditionResult.FromSuccess()
            : PreconditionResult.FromError("You need the Member role to use this."));
    }
}
