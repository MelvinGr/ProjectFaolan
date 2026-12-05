using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faolan.Core.Database.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class WorldObjectDestinationRotation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<float>(
                name: "DestinationRotationW",
                table: "WorldObjects",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<float>(
                name: "DestinationRotationX",
                table: "WorldObjects",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<float>(
                name: "DestinationRotationY",
                table: "WorldObjects",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<float>(
                name: "DestinationRotationZ",
                table: "WorldObjects",
                type: "REAL",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DestinationRotationW",
                table: "WorldObjects");

            migrationBuilder.DropColumn(
                name: "DestinationRotationX",
                table: "WorldObjects");

            migrationBuilder.DropColumn(
                name: "DestinationRotationY",
                table: "WorldObjects");

            migrationBuilder.DropColumn(
                name: "DestinationRotationZ",
                table: "WorldObjects");
        }
    }
}
