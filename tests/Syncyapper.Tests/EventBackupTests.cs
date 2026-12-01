using Syncyapper.Data;
using Syncyapper.Services;

namespace Syncyapper.Tests;

public sealed class EventBackupTests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly TestDb _empty = new();
    private readonly FakeNotifier _n = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("syncy").FullName;
    private const ulong Lead = 1, Alice = 2, Bob = 3;

    private async Task<SanctuaryEvent> Full()
    {
        var time = $"<t:{_t.Clock.Now.AddHours(48).ToUnixTimeSeconds()}>";
        var ev = (await _t.EventsSvc().CreateAsync(TestDb.Guild, Lead, "Ludra", time, "Mikstury ąęł", 9, 77)).Value!;
        await _t.EventsSvc().SetPostAsync(ev.Id, 9, 55, PostStyle.V2);
        await _t.Members().RegisterAsync(TestDb.Guild, Alice, new ProfileInput("Aly", "Cleric", 1000, 300));
        await _t.Members().RegisterAsync(TestDb.Guild, Bob, new ProfileInput("Bob", "Chanter", null, null));
        await _t.EventsSvc().RespondAsync(TestDb.Guild, ev.Id, Alice, SignupStatus.SignedUp);
        await _t.EventsSvc().RespondAsync(TestDb.Guild, ev.Id, Bob, SignupStatus.Declined);
        await _t.Parties().AssignAsync(TestDb.Guild, ev.Id, Lead, Alice, 1, 4);
        await _t.Parties().SettleAsync(TestDb.Guild, ev.Id, Lead, true);
        await _t.ReminderSettings().SetAsync(TestDb.Guild, Lead, ev.Id, ReminderPreset.None, null);
        return (await _t.EventsSvc().GetFreshAsync(ev.Id))!;
    }

    private Task<Result<SanctuaryEvent>> Restore(TestDb t, string text, bool replace = false) =>
        t.Backups(_n).RestoreAsync(TestDb.Guild, Lead, text, replace);

    private static void AssertSame(SanctuaryEvent a, SanctuaryEvent b)
    {
        Assert.Equal((a.Sanctuary, a.StartsAtUtc, a.Note, a.Status, a.Reminders, a.SettledAtUtc, a.VoiceChannelId, a.ChannelId, a.CreatedByUserId),
            (b.Sanctuary, b.StartsAtUtc, b.Note, b.Status, b.Reminders, b.SettledAtUtc, b.VoiceChannelId, b.ChannelId, b.CreatedByUserId));
        Assert.Equal(People(a), People(b));
    }

    private static List<(ulong, string, string, int?, int?, SignupStatus, int?, int?)> People(SanctuaryEvent ev) => ev.Signups
        .Select(s => (s.Member.DiscordUserId, s.Character.Name, s.Character.Class, s.Character.CombatPower, s.Character.GearScore, s.Status, s.PartyIndex, s.SlotIndex))
        .OrderBy(x => x.DiscordUserId).ToList();

    [Fact]
    public async Task Everything_comes_back_in_an_empty_database()
    {
        var ev = await Full();

        var r = await Restore(_empty, EventBackupService.ToText(ev));

        Assert.True(r.Ok, r.Error);
        AssertSame(ev, (await _empty.EventsSvc().GetFreshAsync(r.Value!.Id))!);
        Assert.All(_empty.Db.Members.ToList(), m => Assert.True(m.IsRegistered));
    }

    [Fact]
    public async Task Nobody_is_told_again_about_a_position_they_already_had()
    {
        var ev = await Full();
        var back = (await Restore(_empty, EventBackupService.ToText(ev))).Value!;
        await _empty.EventsSvc().SetPostAsync(back.Id, 9, 56, PostStyle.V2);
        _empty.Clock.Now = _t.Clock.Now.AddHours(1);

        await _empty.Reminders(_n).RunAsync();

        Assert.Empty(_n.Dms);
        Assert.Empty(_n.Posts);
    }

    [Fact]
    public async Task Existing_event_is_overwritten_only_when_asked()
    {
        var ev = await Full();
        var text = EventBackupService.ToText(ev);
        await _t.Parties().ClearAsync(TestDb.Guild, ev.Id, Lead);
        await _t.EventsSvc().RespondAsync(TestDb.Guild, ev.Id, Bob, SignupStatus.SignedUp);

        Assert.False((await Restore(_t, text)).Ok);
        var r = await Restore(_t, text, replace: true);

        Assert.True(r.Ok, r.Error);
        var now = (await _t.EventsSvc().GetFreshAsync(ev.Id))!;
        AssertSame(ev, now);
        Assert.Equal(55ul, now.MessageId);
        Assert.Equal(2, _t.Db.Characters.Count());
    }

    [Fact]
    public async Task People_who_left_the_server_are_skipped()
    {
        var text = EventBackupService.ToText(await Full());
        _n.LeftServer.Add(Alice);

        var r = await Restore(_empty, text);

        Assert.Equal([Bob], r.Value!.Signups.Select(s => s.Member.DiscordUserId));
    }

    [Fact]
    public async Task Someone_who_unregistered_is_not_registered_again()
    {
        var text = EventBackupService.ToText(await Full());
        await _t.Members().UnregisterAsync(TestDb.Guild, Alice);

        await Restore(_t, text, replace: true);

        Assert.False((await _t.Members().FindAsync(TestDb.Guild, Alice))!.IsRegistered);
    }

    [Fact]
    public async Task Backup_of_another_server_is_refused()
    {
        var text = EventBackupService.ToText(await Full());
        Assert.False((await _t.Backups(_n).RestoreAsync(TestDb.OtherGuild, Lead, text, true)).Ok);
    }

    [Theory]
    [InlineData("\"Version\": 1", "\"Version\": 99")]
    [InlineData("\"Slot\": 4", "\"Slot\": 40")]
    [InlineData("\"Class\": \"Cleric\"", "\"Class\": \"Wizard\"")]
    [InlineData("\"Class\": \"Cleric\"", "\"Class\": null")]
    [InlineData("\"Character\": \"Aly\"", "\"Character\": \"much too long a name\"")]
    [InlineData("\"CombatPower\": 1000", "\"CombatPower\": -5")]
    [InlineData("\"Sanctuary\": \"Ludra\"", "\"Sanctuary\": \" \"")]
    [InlineData("\"UserId\": 3", "\"UserId\": 2")]
    [InlineData("\"Answer\": \"SignedUp\"", "\"Answer\": \"Declined\"")]
    [InlineData("\"Answer\": \"SignedUp\"", "\"Answer\": 77")]
    [InlineData("\"CustomReminders\": null", "\"CustomReminders\": \"nonsense\"")]
    [InlineData("\"Signups\": [", "\"Signups\": [ null,")]
    [InlineData("{", "")]
    public async Task Damaged_or_edited_files_are_refused_and_change_nothing(string from, string to)
    {
        var text = EventBackupService.ToText(await Full());
        Assert.Contains(from, text);
        var at = text.IndexOf(from, StringComparison.Ordinal);

        var r = await Restore(_empty, text[..at] + to + text[(at + from.Length)..]);

        Assert.False(r.Ok);
        Assert.Empty(_empty.Db.Events.ToList());
        Assert.Empty(_empty.Db.Members.ToList());
    }

    [Fact]
    public async Task Two_people_cannot_share_a_place()
    {
        var text = EventBackupService.ToText(await Full()).Replace("\"Declined\"", "\"SignedUp\"").Replace("\"Party\": null", "\"Party\": 1").Replace("\"Slot\": null", "\"Slot\": 4");
        Assert.False((await Restore(_empty, text)).Ok);
    }

    [Fact]
    public async Task Too_many_answers_are_refused()
    {
        _empty.PostOpt.RestoreMaxSignups = 1;
        Assert.False((await Restore(_empty, EventBackupService.ToText(await Full()))).Ok);
    }

    [Fact]
    public async Task Text_copy_is_kept_up_to_date_and_old_ones_are_deleted()
    {
        _t.PostOpt.BackupFolder = _folder;
        var ev = await Full();
        var old = Path.Combine(_folder, "500-event-99.txt");
        File.WriteAllText(old, "");
        File.SetLastWriteTimeUtc(old, _t.Clock.Now.AddDays(-61).UtcDateTime);

        await _t.Posts(_n).RefreshAsync(ev);
        await _t.Parties().ClearAsync(TestDb.Guild, ev.Id, Lead);
        await _t.Posts(_n).RefreshAsync(ev);
        _t.Files.DeleteOld();

        var file = Assert.Single(Directory.GetFiles(_folder));
        var now = (await _t.EventsSvc().GetFreshAsync(ev.Id))!;
        Assert.Equal(EventBackupService.ToText(now), File.ReadAllText(file));
        Assert.DoesNotContain("\"Slot\": 4", File.ReadAllText(file));
    }

    public void Dispose()
    {
        _t.Dispose();
        _empty.Dispose();
        Directory.Delete(_folder, recursive: true);
    }
}
