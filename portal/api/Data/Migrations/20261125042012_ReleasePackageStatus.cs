using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pdm.Portal.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReleasePackageStatus : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "package_status",
                table: "releases",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "package_status",
                table: "releases");
        }
    }
}
