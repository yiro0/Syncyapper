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

    public async Task<(EditResult Result, ulong MessageId)> SendPostAsync(ulong channelId, PostContent content)
    {
        ulong id = 0;
        var result = await TryAsync($"send a post to channel {channelId}", channelId, async channel => id = (await channel.SendMessageAsync(
            embed: content.Embed, components: content.Components, allowedMentions: AllowedMentions.None,
            flags: content.IsV2 ? MessageFlags.ComponentsV2 : MessageFlags.None)).Id);
        return (result, id);
    }

    public Task<EditResult> EditPostAsync(ulong channelId, ulong messageId, PostContent content) =>
        TryAsync($"update post {messageId} in channel {channelId}", channelId, channel => channel.ModifyMessageAsync(messageId, m =>
        {
            m.Components = content.Components;
            m.AllowedMentions = AllowedMentions.None;
            if (content.IsV2)
            {
                m.Content = null;
                m.Embeds = Array.Empty<Embed>();
                m.Flags = MessageFlags.ComponentsV2;
            }
            else m.Embed = content.Embed;
        }));

    private async Task<EditResult> TryAsync(string what, ulong channelId, Func<IMessageChannel, Task> action)
    {
        try
        {
            if (await client.GetChannelAsync(channelId) is not IMessageChannel channel)
            {
                logger.LogWarning("Could not {What}: channel not found", what);
                return EditResult.Rejected;
            }
            await action(channel);
            return EditResult.Done;
        }
        catch (Exception ex)
        {
            var result = Outcome(ex);
            logger.LogWarning(ex, "Could not {What} ({Result})", what, result);
            return result;
        }
    }

    /// <summary>Whether a failed request is worth repeating. ArgumentException: Discord.Net itself refused the content.</summary>
    public static EditResult Outcome(Exception ex) => ex switch
    {
        ArgumentException => EditResult.Invalid,
        HttpException { HttpCode: HttpStatusCode.BadRequest } => EditResult.Invalid,
        HttpException { HttpCode: HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests } => EditResult.Failed,
        HttpException http when (int)http.HttpCode is >= 400 and < 500 => EditResult.Rejected,
        _ => EditResult.Failed
    };

    public async Task DeleteAsync(ulong channelId, ulong messageId)
    {
        try
        {
            if (await client.GetChannelAsync(channelId) is IMessageChannel channel) await channel.DeleteMessageAsync(messageId);
        }
        catch (Exception ex)
        {
            logger.LogInformation("Message {Message} not deleted: {Reason}", messageId, ex.Message);
        }
    }

    public bool Serves(ulong guildId) => client.GetGuild(guildId) is not null;

    public IReadOnlySet<ulong> InVoice(ulong guildId, ulong channelId) =>
        client.GetGuild(guildId)?.GetVoiceChannel(channelId)?.ConnectedUsers.Select(u => u.Id).ToHashSet() ?? [];

    public bool IsInServer(ulong guildId, ulong userId) =>
        client.GetGuild(guildId) is not { HasAllMembers: true } guild || guild.GetUser(userId) is not null;
}
