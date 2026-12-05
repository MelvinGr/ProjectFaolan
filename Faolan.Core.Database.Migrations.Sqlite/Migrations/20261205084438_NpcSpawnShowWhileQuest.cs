using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faolan.Core.Database.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class NpcSpawnShowWhileQuest : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<uint>(
                name: "ShowWhileQuestId",
                table: "NpcSpawns",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_NpcSpawns_ShowWhileQuestId",
                table: "NpcSpawns",
                column: "ShowWhileQuestId");

            migrationBuilder.AddForeignKey(
                name: "FK_NpcSpawns_QuestDefinitions_ShowWhileQuestId",
                table: "NpcSpawns",
                column: "ShowWhileQuestId",
                principalTable: "QuestDefinitions",
                principalColumn: "QuestId",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_NpcSpawns_QuestDefinitions_ShowWhileQuestId",
                table: "NpcSpawns");

            migrationBuilder.DropIndex(
                name: "IX_NpcSpawns_ShowWhileQuestId",
                table: "NpcSpawns");

            migrationBuilder.DropColumn(
                name: "ShowWhileQuestId",
                table: "NpcSpawns");
        }
    }
}
