using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Syncyapper.Data.Migrations
{
    /// <inheritdoc />
    public partial class MultiServer : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Members_DiscordUserId",
                table: "Members");

            migrationBuilder.DropIndex(
                name: "IX_Events_StartsAtUtc",
                table: "Events");

            migrationBuilder.DropIndex(
                name: "IX_AuditEntries_AtUtc",
                table: "AuditEntries");

            migrationBuilder.AddColumn<ulong>(
                name: "GuildId",
                table: "Members",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0ul);

            migrationBuilder.AddColumn<ulong>(
                name: "GuildId",
                table: "Events",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0ul);

            migrationBuilder.AddColumn<ulong>(
                name: "GuildId",
                table: "AuditEntries",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0ul);

            migrationBuilder.CreateTable(
                name: "GuildSettings",
                columns: table => new
                {
                    GuildId = table.Column<ulong>(type: "INTEGER", nullable: false),
                    SignupChannelId = table.Column<ulong>(type: "INTEGER", nullable: true),
                    LogChannelId = table.Column<ulong>(type: "INTEGER", nullable: true),
                    Logging = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GuildSettings", x => x.GuildId);
                });

            migrationBuilder.CreateTable(
                name: "GuildRoles",
                columns: table => new
                {
                    GuildId = table.Column<ulong>(type: "INTEGER", nullable: false),
                    RoleId = table.Column<ulong>(type: "INTEGER", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GuildRoles", x => new { x.GuildId, x.RoleId, x.Kind });
                    table.ForeignKey(
                        name: "FK_GuildRoles_GuildSettings_GuildId",
                        column: x => x.GuildId,
                        principalTable: "GuildSettings",
                        principalColumn: "GuildId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Members_GuildId_DiscordUserId",
                table: "Members",
                columns: new[] { "GuildId", "DiscordUserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Events_GuildId_StartsAtUtc",
                table: "Events",
                columns: new[] { "GuildId", "StartsAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditEntries_GuildId_AtUtc",
                table: "AuditEntries",
                columns: new[] { "GuildId", "AtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "GuildRoles");

            migrationBuilder.DropTable(
                name: "GuildSettings");

            migrationBuilder.DropIndex(
                name: "IX_Members_GuildId_DiscordUserId",
                table: "Members");

            migrationBuilder.DropIndex(
                name: "IX_Events_GuildId_StartsAtUtc",
                table: "Events");

            migrationBuilder.DropIndex(
                name: "IX_AuditEntries_GuildId_AtUtc",
                table: "AuditEntries");

            migrationBuilder.DropColumn(
                name: "GuildId",
                table: "Members");

            migrationBuilder.DropColumn(
                name: "GuildId",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "GuildId",
                table: "AuditEntries");

            migrationBuilder.CreateIndex(
                name: "IX_Members_DiscordUserId",
                table: "Members",
                column: "DiscordUserId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Events_StartsAtUtc",
                table: "Events",
                column: "StartsAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_AuditEntries_AtUtc",
                table: "AuditEntries",
                column: "AtUtc");
        }
    }
}
