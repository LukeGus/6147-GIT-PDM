using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pdm.Portal.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReleaseDrawings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string[]>(
                name: "drawing_paths",
                table: "releases",
                type: "text[]",
                nullable: false,
                defaultValue: new string[0]);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "drawing_paths",
                table: "releases");
        }
    }
}
