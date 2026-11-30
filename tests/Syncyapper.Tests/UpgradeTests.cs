using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Syncyapper.Data;

namespace Syncyapper.Tests;

public sealed class UpgradeTests
{
    [Fact]
    public async Task Existing_cp_and_gs_are_kept()
    {
        using var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();
        using var db = new BotDbContext(new DbContextOptionsBuilder<BotDbContext>().UseSqlite(conn).Options);
        await db.GetService<IMigrator>().MigrateAsync("YesNo");
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO Members (Id, GuildId, DiscordUserId, IsRegistered, RegisteredAtUtc, UpdatedAtUtc)
            VALUES (1, 500, 111, 1, '2026-11-28', '2026-11-28');
            INSERT INTO Characters (Id, MemberId, Name, Class, CombatPower, GearScore, IsDefault, IsRemoved, UpdatedAtUtc)
            VALUES (1, 1, 'A', 'Cleric', 209100, 300, 1, 0, '2026-11-28');
            """);

        await db.Database.MigrateAsync();

        var c = await db.Characters.SingleAsync();
        Assert.Equal((209100, 300), (c.CombatPower, c.GearScore));
    }

    [Fact]
    public async Task Tentative_becomes_yes_and_keeps_its_party_slot()
    {
        using var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();
        using var db = new BotDbContext(new DbContextOptionsBuilder<BotDbContext>().UseSqlite(conn).Options);
        await db.GetService<IMigrator>().MigrateAsync("Characters");
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO Members (Id, GuildId, DiscordUserId, IsRegistered, RegisteredAtUtc, UpdatedAtUtc)
            VALUES (1, 500, 111, 1, '2026-11-28', '2026-11-28'), (2, 500, 222, 1, '2026-11-28', '2026-11-28');
            INSERT INTO Characters (Id, MemberId, Name, Class, CombatPower, GearScore, IsDefault, IsRemoved, UpdatedAtUtc)
            VALUES (1, 1, 'A', 'Cleric', 1, 1, 1, 0, '2026-11-28'), (2, 2, 'B', 'Cleric', 1, 1, 1, 0, '2026-11-28');
            INSERT INTO Events (Id, GuildId, Sanctuary, StartsAtUtc, Status, ChannelId, MessageId, CreatedByUserId, CreatedAtUtc)
            VALUES (1, 500, 'A', '2026-12-01', 'Open', 1, 1, 1, '2026-11-28');
            INSERT INTO Signups (Id, EventId, MemberId, CharacterId, Status, SignedAtUtc, PartyIndex, SlotIndex)
            VALUES (1, 1, 1, 1, 'Tentative', '2026-11-28', 1, 2), (2, 1, 2, 2, 'Declined', '2026-11-28', NULL, NULL);
            """);

        await db.Database.MigrateAsync();

        var signups = await db.Signups.OrderBy(s => s.Id).ToListAsync();
        Assert.Equal((SignupStatus.SignedUp, 1, 2), (signups[0].Status, signups[0].PartyIndex, signups[0].SlotIndex));
        Assert.Equal(SignupStatus.Declined, signups[1].Status);
    }
}
