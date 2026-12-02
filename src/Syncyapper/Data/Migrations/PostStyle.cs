using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Syncyapper.Data.Migrations
{
    /// <inheritdoc />
    public partial class PostStyle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PostStyle",
                table: "Events",
                type: "TEXT",
                nullable: false,
                defaultValue: "V1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PostStyle",
                table: "Events");
        }
    }
}
