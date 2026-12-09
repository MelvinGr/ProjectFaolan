using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faolan.Core.Database.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class NpcQuestDrops : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "NpcQuestDrops",
                columns: table => new
                {
                    NpcTemplateId = table.Column<uint>(type: "INTEGER", nullable: false),
                    ItemTemplateId = table.Column<uint>(type: "INTEGER", nullable: false),
                    Kills = table.Column<uint>(type: "INTEGER", nullable: false),
                    Drops = table.Column<uint>(type: "INTEGER", nullable: false),
                    MaxPerBag = table.Column<uint>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NpcQuestDrops", x => new { x.NpcTemplateId, x.ItemTemplateId });
                    table.ForeignKey(
                        name: "FK_NpcQuestDrops_Items_ItemTemplateId",
                        column: x => x.ItemTemplateId,
                        principalTable: "Items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_NpcQuestDrops_NpcTemplates_NpcTemplateId",
                        column: x => x.NpcTemplateId,
                        principalTable: "NpcTemplates",
                        principalColumn: "TemplateId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_NpcQuestDrops_ItemTemplateId",
                table: "NpcQuestDrops",
                column: "ItemTemplateId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "NpcQuestDrops");
        }
    }
}
