using Discord;

namespace Syncyapper.Services;

/// <summary>One message and exactly who it may ping.</summary>
public sealed record Ping(string Text, ulong[] Users, ulong[] Roles);

public enum EditResult
{
    Done,

    /// <summary>Discord couldn't be reached, worth trying again.</summary>
    Failed,

    /// <summary>Discord refused: deleted message, no access. Trying again won't help.</summary>
    Rejected,

    /// <summary>Discord doesn't accept what the message is made of.</summary>
    Invalid
}

/// <summary>What an event post is made of. The embed is only there in V1.</summary>
public sealed record PostContent(MessageComponent Components, Embed? Embed = null)
{
    public bool IsV2 => Embed is null;
}

public interface INotifier
{
    /// <summary>False when the user can't be messaged privately.</summary>
    Task<bool> DmAsync(ulong userId, string text);

    /// <summary>Returns the ids of the posted messages. Components go on the last one.</summary>
    Task<IReadOnlyList<ulong>> PostAsync(ulong channelId, IReadOnlyList<Ping> pings, MessageComponent? components = null);

    Task<(EditResult Result, ulong MessageId)> SendPostAsync(ulong channelId, PostContent content);

    Task<EditResult> EditPostAsync(ulong channelId, ulong messageId, PostContent content);

    Task DeleteAsync(ulong channelId, ulong messageId);
    bool Serves(ulong guildId);
    IReadOnlySet<ulong> InVoice(ulong guildId, ulong channelId);
    bool IsInServer(ulong guildId, ulong userId);
}
