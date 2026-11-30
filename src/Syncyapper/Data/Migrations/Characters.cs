using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Syncyapper.Data.Migrations
{
    /// <inheritdoc />
    public partial class Characters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CharacterId",
                table: "Signups",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "Characters",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    MemberId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    ServerTag = table.Column<string>(type: "TEXT", nullable: true),
                    Class = table.Column<string>(type: "TEXT", nullable: false),
                    CombatPower = table.Column<int>(type: "INTEGER", nullable: false),
                    GearScore = table.Column<int>(type: "INTEGER", nullable: false),
                    IsDefault = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsRemoved = table.Column<bool>(type: "INTEGER", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Characters", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Characters_Members_MemberId",
                        column: x => x.MemberId,
                        principalTable: "Members",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.Sql(
                """
                INSERT INTO Characters (MemberId, Name, ServerTag, Class, CombatPower, GearScore, IsDefault, IsRemoved, UpdatedAtUtc)
                SELECT Id, CharacterName, NULL, Class, CombatPower, GearScore, 1, 0, UpdatedAtUtc FROM Members;
                """);

            migrationBuilder.Sql(
                "UPDATE Signups SET CharacterId = (SELECT c.Id FROM Characters c WHERE c.MemberId = Signups.MemberId);");

            migrationBuilder.DropColumn(
                name: "CharacterName",
                table: "Members");

            migrationBuilder.DropColumn(
                name: "Class",
                table: "Members");

            migrationBuilder.DropColumn(
                name: "CombatPower",
                table: "Members");

            migrationBuilder.DropColumn(
                name: "GearScore",
                table: "Members");

            migrationBuilder.CreateIndex(
                name: "IX_Signups_CharacterId",
                table: "Signups",
                column: "CharacterId");

            migrationBuilder.CreateIndex(
                name: "IX_Characters_MemberId",
                table: "Characters",
                column: "MemberId");

            migrationBuilder.AddForeignKey(
                name: "FK_Signups_Characters_CharacterId",
                table: "Signups",
                column: "CharacterId",
                principalTable: "Characters",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            throw new NotSupportedException("Characters can't be folded back into members. Restore a database backup instead.");
    }
}
