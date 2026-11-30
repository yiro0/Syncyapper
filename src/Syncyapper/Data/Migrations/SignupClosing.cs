using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Syncyapper.Data.Migrations
{
    /// <inheritdoc />
    public partial class SignupClosing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CloseMinutesBefore",
                table: "GuildSettings",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ClosedAutomatically",
                table: "Events",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReopenedAtUtc",
                table: "Events",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CloseMinutesBefore",
                table: "GuildSettings");

            migrationBuilder.DropColumn(
                name: "ClosedAutomatically",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "ReopenedAtUtc",
                table: "Events");
        }
    }
}
