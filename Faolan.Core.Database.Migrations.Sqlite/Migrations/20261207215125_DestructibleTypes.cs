using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faolan.Core.Database.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class DestructibleTypes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DestructibleTypes",
                columns: table => new
                {
                    GeometryAssetId = table.Column<uint>(type: "INTEGER", nullable: false),
                    RespawnSeconds = table.Column<float>(type: "REAL", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DestructibleTypes", x => x.GeometryAssetId);
                });

            migrationBuilder.CreateTable(
                name: "DestructibleVisualSteps",
                columns: table => new
                {
                    GeometryAssetId = table.Column<uint>(type: "INTEGER", nullable: false),
                    Phase = table.Column<byte>(type: "INTEGER", nullable: false),
                    Sequence = table.Column<int>(type: "INTEGER", nullable: false),
                    Kind = table.Column<uint>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: true),
                    Word0 = table.Column<uint>(type: "INTEGER", nullable: false),
                    Word1 = table.Column<uint>(type: "INTEGER", nullable: false),
                    Word2 = table.Column<uint>(type: "INTEGER", nullable: false),
                    Word3 = table.Column<uint>(type: "INTEGER", nullable: false),
                    Word4 = table.Column<uint>(type: "INTEGER", nullable: false),
                    Word5 = table.Column<uint>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DestructibleVisualSteps", x => new { x.GeometryAssetId, x.Phase, x.Sequence });
                    table.ForeignKey(
                        name: "FK_DestructibleVisualSteps_DestructibleTypes_GeometryAssetId",
                        column: x => x.GeometryAssetId,
                        principalTable: "DestructibleTypes",
                        principalColumn: "GeometryAssetId",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DestructibleVisualSteps");

            migrationBuilder.DropTable(
                name: "DestructibleTypes");
        }
    }
}
