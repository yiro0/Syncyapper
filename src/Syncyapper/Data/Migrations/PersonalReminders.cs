using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Syncyapper.Data.Migrations
{
    /// <inheritdoc />
    public partial class PersonalReminders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PersonalReminders",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    GuildId = table.Column<ulong>(type: "INTEGER", nullable: false),
                    UserId = table.Column<ulong>(type: "INTEGER", nullable: false),
                    EventId = table.Column<int>(type: "INTEGER", nullable: true),
                    BeforeMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                    EveryMinutes = table.Column<int>(type: "INTEGER", nullable: true),
                    Dm = table.Column<bool>(type: "INTEGER", nullable: false),
                    UntilAnswered = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedByUserId = table.Column<ulong>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PersonalReminders", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PersonalReminders_Events_EventId",
                        column: x => x.EventId,
                        principalTable: "Events",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PersonalReminders_EventId",
                table: "PersonalReminders",
                column: "EventId");

            migrationBuilder.CreateIndex(
                name: "IX_PersonalReminders_GuildId_UserId",
                table: "PersonalReminders",
                columns: new[] { "GuildId", "UserId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PersonalReminders");
        }
    }
}
