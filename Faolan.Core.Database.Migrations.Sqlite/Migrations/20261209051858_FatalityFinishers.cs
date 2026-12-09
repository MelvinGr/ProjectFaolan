using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faolan.Core.Database.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class FatalityFinishers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "FatalityGroups",
                columns: table => new
                {
                    Id = table.Column<uint>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Criteria = table.Column<uint>(type: "INTEGER", nullable: true),
                    OffhandCriteria = table.Column<uint>(type: "INTEGER", nullable: true),
                    Kind = table.Column<byte>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FatalityGroups", x => x.Id);
                    table.CheckConstraint("CK_FatalityGroup_Kind", "Kind IN (0, 1, 2, 3, 4)");
                });

            migrationBuilder.CreateTable(
                name: "FatalityFinishers",
                columns: table => new
                {
                    GroupId = table.Column<uint>(type: "INTEGER", nullable: false),
                    Position = table.Column<uint>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    MinLevel = table.Column<uint>(type: "INTEGER", nullable: false),
                    SelfTargetAnimation = table.Column<string>(type: "TEXT", nullable: false),
                    TargetAnimation = table.Column<string>(type: "TEXT", nullable: false),
                    MaleSeconds = table.Column<float>(type: "REAL", nullable: true),
                    FemaleSeconds = table.Column<float>(type: "REAL", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FatalityFinishers", x => new { x.GroupId, x.Position });
                    table.ForeignKey(
                        name: "FK_FatalityFinishers_FatalityGroups_GroupId",
                        column: x => x.GroupId,
                        principalTable: "FatalityGroups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FatalityFinishers");

            migrationBuilder.DropTable(
                name: "FatalityGroups");
        }
    }
}
