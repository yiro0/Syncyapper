using Discord;
using Microsoft.Extensions.Logging.Abstractions;
using Syncyapper.Services;

namespace Syncyapper.Tests;

public sealed class FakeEmojiStore(params string[] existing) : IEmojiStore
{
    private readonly List<Emote> _emotes = existing.Select((n, i) => new Emote((ulong)(i + 1), n, false)).ToList();
    public List<string> Uploads { get; } = [];
    public string? FailOn { get; init; }

    public Task<IReadOnlyList<Emote>> ListAsync() => Task.FromResult<IReadOnlyList<Emote>>(_emotes.ToList());

    public Task<Emote> UploadAsync(string name, string path)
    {
        if (name == FailOn) throw new InvalidOperationException("upload failed");
        Uploads.Add(name);
        var emote = new Emote(100 + (ulong)Uploads.Count, name, false);
        _emotes.Add(emote);
        return Task.FromResult(emote);
    }
}

public sealed class ClassIconsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("syncyapper-icons").FullName;
    private readonly SanctuaryOptions _options;

    public ClassIconsTests()
    {
        _options = new SanctuaryOptions
        {
            ClassIconFolder = _folder,
            ClassIcons = new() { ["Cleric"] = "cleric-icon.png", ["Chanter"] = "chanter-icon.png" }
        };
        File.WriteAllBytes(Path.Combine(_folder, "cleric-icon.png"), [1]);
        File.WriteAllBytes(Path.Combine(_folder, "chanter-icon.png"), [1]);
    }

    private ClassIcons Icons() => new(TestDb.Monitor(_options), NullLogger<ClassIcons>.Instance);

    [Fact]
    public async Task Missing_icons_are_uploaded_once()
    {
        var store = new FakeEmojiStore("chanter");

        await Icons().LoadAsync(store);
        await Icons().LoadAsync(store);

        Assert.Equal(["cleric"], store.Uploads);
    }

    [Fact]
    public async Task Label_is_icon_and_name()
    {
        var icons = Icons();
        await icons.LoadAsync(new FakeEmojiStore("cleric"));

        Assert.Equal("<:cleric:1> Cleric", icons.Label("Cleric"));
        Assert.Equal("Wizard", icons.Label("Wizard"));
    }

    [Fact]
    public void Label_is_just_the_name_before_icons_are_loaded()
    {
        Assert.Equal("Cleric", Icons().Label("Cleric"));
    }

    [Fact]
    public async Task Class_without_a_file_is_shown_without_an_icon()
    {
        File.Delete(Path.Combine(_folder, "cleric-icon.png"));
        var store = new FakeEmojiStore();
        var icons = Icons();

        await icons.LoadAsync(store);

        Assert.Equal(["chanter"], store.Uploads);
        Assert.Equal("Cleric", icons.Label("Cleric"));
    }

    [Fact]
    public async Task One_failed_upload_does_not_stop_the_others()
    {
        var icons = Icons();

        await icons.LoadAsync(new FakeEmojiStore { FailOn = "cleric" });

        Assert.Equal("Cleric", icons.Label("Cleric"));
        Assert.Equal("<:chanter:101> Chanter", icons.Label("Chanter"));
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);
}
