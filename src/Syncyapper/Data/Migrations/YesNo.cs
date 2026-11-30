using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Syncyapper.Data.Migrations
{
    /// <inheritdoc />
    public partial class YesNo : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE Signups SET Status = 'SignedUp' WHERE Status = 'Tentative';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
