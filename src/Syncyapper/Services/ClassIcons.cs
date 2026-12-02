using Discord;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Syncyapper.Services;

/// <summary>Where the bot's own emojis live.</summary>
public interface IEmojiStore
{
    Task<IReadOnlyList<Emote>> ListAsync();
    Task<Emote> UploadAsync(string name, string path);
}

/// <summary>Emojis of the Discord application, usable in every server.</summary>
public sealed class ApplicationEmojiStore(IDiscordClient client) : IEmojiStore
{
    public async Task<IReadOnlyList<Emote>> ListAsync() => (await client.GetApplicationEmotesAsync()).ToList();

    public async Task<Emote> UploadAsync(string name, string path)
    {
        using var image = new Image(path);
        return await client.CreateApplicationEmoteAsync(name, image);
    }
}

/// <summary>Shows class icons from Sanctuary:ClassIcons, uploading missing ones as application emojis.</summary>
public sealed class ClassIcons(IOptionsMonitor<SanctuaryOptions> sanctuary, ILogger<ClassIcons> logger)
{
    private IReadOnlyDictionary<string, Emote> _icons = new Dictionary<string, Emote>();

    public Emote? Find(string characterClass) => _icons.GetValueOrDefault(characterClass);

    public string Label(string characterClass) => Find(characterClass) is { } icon ? $"{icon} {characterClass}" : characterClass;

    public async Task LoadAsync(IEmojiStore store)
    {
        var opt = sanctuary.CurrentValue;
        var uploaded = (await store.ListAsync()).GroupBy(e => e.Name).ToDictionary(g => g.Key, g => g.First());
        var icons = new Dictionary<string, Emote>(StringComparer.OrdinalIgnoreCase);

        foreach (var (characterClass, file) in opt.ClassIcons)
        {
            var name = EmojiName(characterClass);
            var path = Path.Combine(AppContext.BaseDirectory, opt.ClassIconFolder, file);
            try
            {
                if (uploaded.TryGetValue(name, out var icon)) icons[characterClass] = icon;
                else if (File.Exists(path)) icons[characterClass] = await store.UploadAsync(name, path);
                else logger.LogWarning("No icon for {Class}: {Path} not found", characterClass, path);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not upload the icon for {Class}", characterClass);
            }
        }
        _icons = icons;
    }

    /// <summary>Discord allows only letters, digits and underscores.</summary>
    private static string EmojiName(string characterClass) =>
        string.Concat(characterClass.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_'));
}
