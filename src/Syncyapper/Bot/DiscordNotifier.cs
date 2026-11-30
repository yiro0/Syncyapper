using System.Net;
using Discord;
using Discord.Net;
using Discord.WebSocket;
using Microsoft.Extensions.Logging;
using Syncyapper.Services;

namespace Syncyapper.Bot;

public sealed class DiscordNotifier(DiscordSocketClient client, ILogger<DiscordNotifier> logger) : INotifier
{
    public async Task<bool> DmAsync(ulong userId, string text)
    {
        try
        {
            if (await client.GetUserAsync(userId) is not { } user) return false;
            await user.SendMessageAsync(text, allowedMentions: AllowedMentions.None);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogInformation("No DM to {User}: {Reason}", userId, (ex as HttpException)?.DiscordCode?.ToString() ?? ex.Message);
            return false;
        }
    }

    public async Task<IReadOnlyList<ulong>> PostAsync(ulong channelId, IReadOnlyList<Ping> pings, MessageComponent? components = null)
    {
        if (await client.GetChannelAsync(channelId) is not IMessageChannel channel) return [];
        var ids = new List<ulong>();
        foreach (var (ping, i) in pings.Select((p, i) => (p, i)))
        {
            var allowed = new AllowedMentions { UserIds = [.. ping.Users], RoleIds = [.. ping.Roles] };
            var message = await channel.SendMessageAsync(ping.Text, allowedMentions: allowed, flags: MessageFlags.SuppressEmbeds,
                components: i == pings.Count - 1 ? components : null);
            ids.Add(message.Id);
        }
        return ids;
    }

    public async Task<EditResult> EditPostAsync(ulong channelId, ulong messageId, Embed embed, MessageComponent components)
    {
        try
        {
            if (await client.GetChannelAsync(channelId) is not IMessageChannel channel)
            {
                logger.LogWarning("Could not update post {Message}: channel {Channel} not found", messageId, channelId);
                return EditResult.Rejected;
            }
            await channel.ModifyMessageAsync(messageId, m =>
            {
                m.Embed = embed;
                m.Components = components;
            });
            return EditResult.Done;
        }
        catch (Exception ex)
        {
            var result = Outcome(ex);
            logger.LogWarning(ex, "Could not update post {Message} in channel {Channel} ({Result})", messageId, channelId, result);
            return result;
        }
    }

    /// <summary>Whether a failed request is worth repeating.</summary>
    public static EditResult Outcome(Exception ex) => ex is HttpException http
        && (int)http.HttpCode is >= 400 and < 500
        && http.HttpCode is not (HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests)
            ? EditResult.Rejected
            : EditResult.Failed;

    public async Task DeleteAsync(ulong channelId, ulong messageId)
    {
        try
        {
            if (await client.GetChannelAsync(channelId) is IMessageChannel channel) await channel.DeleteMessageAsync(messageId);
        }
        catch (HttpException ex)
        {
            logger.LogDebug("Old ping {Message} not deleted: {Reason}", messageId, ex.Reason);
        }
    }

    public bool Serves(ulong guildId) => client.GetGuild(guildId) is not null;

    public IReadOnlySet<ulong> InVoice(ulong guildId, ulong channelId) =>
        client.GetGuild(guildId)?.GetVoiceChannel(channelId)?.ConnectedUsers.Select(u => u.Id).ToHashSet() ?? [];

    public bool IsInServer(ulong guildId, ulong userId) =>
        client.GetGuild(guildId) is not { HasAllMembers: true } guild || guild.GetUser(userId) is not null;
}
