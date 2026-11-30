using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Syncyapper.Data;
using Syncyapper.Services;

namespace Syncyapper.Tests;

public sealed class MultiServerTests : IDisposable
{
    private readonly TestDb _t = new();
    private const ulong Lead = 1, Alice = 2, LeadRole = 10, OfficerRole = 11, MemberRole = 20;

    [Fact]
    public async Task Same_user_has_separate_profiles_per_server()
    {
        var svc = _t.Members();
        Assert.True((await svc.RegisterAsync(TestDb.Guild, Alice, new ProfileInput("Here", "Cleric", 1, 1))).Ok);
        Assert.True((await svc.RegisterAsync(TestDb.OtherGuild, Alice, new ProfileInput("There", "Chanter", 2, 2))).Ok);

        await svc.UnregisterAsync(TestDb.Guild, Alice);

        Assert.False((await svc.FindAsync(TestDb.Guild, Alice))!.IsRegistered);
        Assert.True((await svc.FindAsync(TestDb.OtherGuild, Alice))!.IsRegistered);
    }

    [Fact]
    public async Task Events_cannot_be_reached_from_another_server()
    {
        var ev = (await _t.EventsSvc().CreateAsync(TestDb.Guild, Lead, "A", "<t:1795871220>", null, 9)).Value!;
        await _t.Members().RegisterAsync(TestDb.Guild, Alice, new ProfileInput("Alice", "Cleric", 1, 1));
        await _t.Members().RegisterAsync(TestDb.OtherGuild, Alice, new ProfileInput("Alice", "Cleric", 1, 1));
        await _t.EventsSvc().RespondAsync(TestDb.Guild, ev.Id, Alice, SignupStatus.SignedUp);

        var other = TestDb.OtherGuild;
        Assert.Empty(await _t.EventsSvc().ListOpenAsync(other));
        Assert.Null(await _t.EventsSvc().GetAsync(other, ev.Id));
        Assert.False((await _t.EventsSvc().RespondAsync(other, ev.Id, Alice, SignupStatus.Declined)).Ok);
        Assert.False((await _t.EventsSvc().CloseAsync(other, ev.Id, Lead)).Ok);
        Assert.False((await _t.EventsSvc().CancelAsync(other, ev.Id, Lead)).Ok);
        Assert.False((await _t.EventsSvc().ReopenAsync(other, ev.Id, Lead)).Ok);
        Assert.Null(await _t.Parties().GetEventAsync(other, ev.Id));
        Assert.False((await _t.Parties().AssignAsync(other, ev.Id, Lead, Alice, 0, 0)).Ok);
        Assert.False((await _t.Parties().ClearAsync(other, ev.Id, Lead)).Ok);
        Assert.Equal(EventStatus.Open, (await _t.EventsSvc().GetAsync(TestDb.Guild, ev.Id))!.Status);
    }

    [Fact]
    public async Task Audit_entries_belong_to_a_server()
    {
        await _t.Members().RegisterAsync(TestDb.OtherGuild, Alice, new ProfileInput("Alice", "Cleric", 1, 1));
        Assert.All(_t.Db.AuditEntries, a => Assert.Equal(TestDb.OtherGuild, a.GuildId));
    }

    [Fact]
    public async Task Logging_level_is_per_server()
    {
        await _t.Settings().UpdateAsync(TestDb.Guild, Lead, new SetupInput(Logging: LogLevelSetting.Off));
        await _t.Settings().UpdateAsync(TestDb.OtherGuild, Lead, new SetupInput(Logging: LogLevelSetting.Basic));

        await _t.Members().RegisterAsync(TestDb.Guild, Alice, new ProfileInput("Alice", "Cleric", 1, 1));
        await _t.Members().RegisterAsync(TestDb.OtherGuild, Alice, new ProfileInput("Alice", "Cleric", 1, 1));
        await _t.Members().UpdateAsync(TestDb.OtherGuild, Alice, new ProfileInput(null, null, 5, null));

        Assert.DoesNotContain(_t.Db.AuditEntries, a => a.GuildId == TestDb.Guild);
        Assert.Contains(_t.Db.AuditEntries, a => a.GuildId == TestDb.OtherGuild && a.Action == "register");
        Assert.DoesNotContain(_t.Db.AuditEntries, a => a.Action == "profile-update");
    }

    [Fact]
    public async Task Several_roles_can_have_access_and_leads_count_as_members()
    {
        var s = _t.Settings();
        await s.UpdateAsync(TestDb.Guild, Lead, new SetupInput(AddLeadRole: LeadRole, AddMemberRole: MemberRole));
        await s.UpdateAsync(TestDb.Guild, Lead, new SetupInput(AddLeadRole: OfficerRole));

        Assert.True(await s.HasAccessAsync(TestDb.Guild, [LeadRole], RoleKind.Lead));
        Assert.True(await s.HasAccessAsync(TestDb.Guild, [OfficerRole], RoleKind.Lead));
        Assert.True(await s.HasAccessAsync(TestDb.Guild, [OfficerRole], RoleKind.Member));
        Assert.True(await s.HasAccessAsync(TestDb.Guild, [MemberRole], RoleKind.Member));
        Assert.False(await s.HasAccessAsync(TestDb.Guild, [MemberRole], RoleKind.Lead));
        Assert.False(await s.HasAccessAsync(TestDb.OtherGuild, [LeadRole], RoleKind.Lead));
    }

    [Fact]
    public async Task Removed_role_loses_access()
    {
        var s = _t.Settings();
        await s.UpdateAsync(TestDb.Guild, Lead, new SetupInput(AddLeadRole: LeadRole, AddMemberRole: LeadRole));

        Assert.True((await s.UpdateAsync(TestDb.Guild, Lead, new SetupInput(RemoveRole: LeadRole))).Ok);
        Assert.False(await s.HasAccessAsync(TestDb.Guild, [LeadRole], RoleKind.Member));
        Assert.False((await s.UpdateAsync(TestDb.Guild, Lead, new SetupInput(RemoveRole: LeadRole))).Ok);
    }

    [Fact]
    public async Task Everyone_cannot_be_lead_but_can_be_member()
    {
        Assert.False((await _t.Settings().UpdateAsync(TestDb.Guild, Lead, new SetupInput(AddLeadRole: TestDb.Guild))).Ok);
        Assert.True((await _t.Settings().UpdateAsync(TestDb.Guild, Lead, new SetupInput(AddMemberRole: TestDb.Guild))).Ok);
    }

    [Fact]
    public async Task Setup_keeps_settings_that_were_not_given()
    {
        var s = _t.Settings();
        await s.UpdateAsync(TestDb.Guild, Lead, new SetupInput(SignupChannel: 7, LogChannel: 8));
        await s.UpdateAsync(TestDb.Guild, Lead, new SetupInput(LogChannel: 9));

        var saved = await s.GetAsync(TestDb.Guild);
        Assert.Equal((7ul, 9ul), (saved!.SignupChannelId, saved.LogChannelId));
    }

    [Fact]
    public async Task Voice_channel_is_kept_per_server()
    {
        await _t.Settings().UpdateAsync(TestDb.Guild, Lead, new SetupInput(VoiceChannel: 5));
        await _t.Settings().UpdateAsync(TestDb.Guild, Lead, new SetupInput(LogChannel: 9));
        await _t.Settings().UpdateAsync(TestDb.OtherGuild, Lead, new SetupInput(LogChannel: 9));

        Assert.Equal(5ul, (await _t.Settings().GetAsync(TestDb.Guild))!.VoiceChannelId);
        Assert.Null((await _t.Settings().GetAsync(TestDb.OtherGuild))!.VoiceChannelId);
    }

    [Fact]
    public async Task Single_server_database_is_moved_once()
    {
        using var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();
        using var db = new BotDbContext(new DbContextOptionsBuilder<BotDbContext>().UseSqlite(conn).Options);
        var initial = db.Database.GetMigrations().First();
        await db.GetService<IMigrator>().MigrateAsync(initial);
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO Members (Id, DiscordUserId, CharacterName, Class, CombatPower, GearScore, IsRegistered, RegisteredAtUtc, UpdatedAtUtc)
            VALUES (1, 111, 'Yerho', 'Templar', 209100, 300, 1, '2026-11-28', '2026-11-28');
            INSERT INTO Events (Id, Sanctuary, StartsAtUtc, Status, ChannelId, MessageId, CreatedByUserId, CreatedAtUtc)
            VALUES (1, 'A', '2026-12-01', 'Open', 1, 1, 1, '2026-11-28');
            INSERT INTO Signups (Id, EventId, MemberId, Status, SignedAtUtc, PartyIndex, SlotIndex)
            VALUES (1, 1, 1, 'SignedUp', '2026-11-28', 0, 0);
            """);

        await db.Database.MigrateAsync();
        var bot = new BotOptions { GuildId = TestDb.Guild, LeadRoleId = LeadRole, MemberRoleId = MemberRole };
        var audit = new AuditLogOptions { ChannelId = 77 };
        await LegacyImport.RunAsync(db, bot, audit);

        var signup = await db.Signups.Include(s => s.Member).Include(s => s.Character).Include(s => s.Event).SingleAsync();
        Assert.Equal((TestDb.Guild, TestDb.Guild, "Yerho", 0), (signup.Member.GuildId, signup.Event.GuildId, signup.Character.Name, signup.SlotIndex));
        var c = await db.Characters.SingleAsync();
        Assert.Equal((1, "Templar", 209100, 300, true, (string?)null), (c.MemberId, c.Class, c.CombatPower, c.GearScore, c.IsDefault, c.ServerTag));
        Assert.Equal(new DateTime(2026, 11, 28), c.UpdatedAtUtc);
        var settings = await db.GuildSettings.Include(g => g.Roles).SingleAsync();
        Assert.Equal((77ul, 2), (settings.LogChannelId, settings.Roles.Count));

        settings.LogChannelId = 88;
        await db.SaveChangesAsync();
        await LegacyImport.RunAsync(db, bot, audit);
        Assert.Equal(88ul, (await db.GuildSettings.SingleAsync()).LogChannelId);
    }

    public void Dispose() => _t.Dispose();
}
