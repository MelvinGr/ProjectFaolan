using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faolan.Core.Database.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class KillCategoryMembers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "KillCategoryMembers",
                columns: table => new
                {
                    CategoryId = table.Column<uint>(type: "INTEGER", nullable: false),
                    NpcTemplateId = table.Column<uint>(type: "INTEGER", nullable: false),
                    Kills = table.Column<uint>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KillCategoryMembers", x => new { x.CategoryId, x.NpcTemplateId });
                    table.ForeignKey(
                        name: "FK_KillCategoryMembers_NpcTemplates_NpcTemplateId",
                        column: x => x.NpcTemplateId,
                        principalTable: "NpcTemplates",
                        principalColumn: "TemplateId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_KillCategoryMembers_NpcTemplateId",
                table: "KillCategoryMembers",
                column: "NpcTemplateId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "KillCategoryMembers");
        }
    }
}
