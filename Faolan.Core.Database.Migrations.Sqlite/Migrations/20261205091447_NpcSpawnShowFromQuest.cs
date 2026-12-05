using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faolan.Core.Database.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class NpcSpawnShowFromQuest : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<uint>(
                name: "ShowFromQuestId",
                table: "NpcSpawns",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_NpcSpawns_ShowFromQuestId",
                table: "NpcSpawns",
                column: "ShowFromQuestId");

            migrationBuilder.AddForeignKey(
                name: "FK_NpcSpawns_QuestDefinitions_ShowFromQuestId",
                table: "NpcSpawns",
                column: "ShowFromQuestId",
                principalTable: "QuestDefinitions",
                principalColumn: "QuestId",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_NpcSpawns_QuestDefinitions_ShowFromQuestId",
                table: "NpcSpawns");

            migrationBuilder.DropIndex(
                name: "IX_NpcSpawns_ShowFromQuestId",
                table: "NpcSpawns");

            migrationBuilder.DropColumn(
                name: "ShowFromQuestId",
                table: "NpcSpawns");
        }
    }
}
