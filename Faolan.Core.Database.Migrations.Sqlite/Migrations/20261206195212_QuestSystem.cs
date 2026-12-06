using Microsoft.EntityFrameworkCore.Migrations;
#nullable disable
namespace Faolan.Core.Database.Migrations.Sqlite.Migrations
{

    /// <inheritdoc />
    public partial class QuestSystem : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<uint>(
                name: "PickupItemId",
                table: "WorldObjects",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<uint>(
                name: "SpentItemId",
                table: "QuestGoalDefinitions",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<uint>(
                name: "ShowFromQuestId",
                table: "NpcSpawns",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<uint>(
                name: "ShowWhileQuestId",
                table: "NpcSpawns",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<uint>(
                name: "MaxStackSize",
                table: "Items",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0u);
            migrationBuilder.AddColumn<uint>(
                name: "TradeLineId",
                table: "ConversationNodes",
                type: "INTEGER",
                nullable: true);
            migrationBuilder.AddColumn<uint>(
                name: "MapId",
                table: "ConversationEntries",
                type: "INTEGER",
                nullable: true);
            migrationBuilder.CreateIndex(
                name: "IX_QuestGoalDefinitions_SpentItemId",
                table: "QuestGoalDefinitions",
                column: "SpentItemId");

            migrationBuilder.CreateIndex(
                name: "IX_NpcSpawns_ShowFromQuestId",
                table: "NpcSpawns",
                column: "ShowFromQuestId");
            migrationBuilder.CreateIndex(
                name: "IX_NpcSpawns_ShowWhileQuestId",
                table: "NpcSpawns",
                column: "ShowWhileQuestId");

            migrationBuilder.AddForeignKey(
                name: "FK_NpcSpawns_QuestDefinitions_ShowFromQuestId",
                table: "NpcSpawns",
                column: "ShowFromQuestId",
                principalTable: "QuestDefinitions",
                principalColumn: "QuestId",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_NpcSpawns_QuestDefinitions_ShowWhileQuestId",
                table: "NpcSpawns",
                column: "ShowWhileQuestId",
                principalTable: "QuestDefinitions",
                principalColumn: "QuestId",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_QuestGoalDefinitions_Items_SpentItemId",
                table: "QuestGoalDefinitions",
                column: "SpentItemId",
                principalTable: "Items",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_NpcSpawns_QuestDefinitions_ShowFromQuestId",
                table: "NpcSpawns");
            migrationBuilder.DropForeignKey(
                name: "FK_NpcSpawns_QuestDefinitions_ShowWhileQuestId",
                table: "NpcSpawns");
            migrationBuilder.DropForeignKey(
                name: "FK_QuestGoalDefinitions_Items_SpentItemId",
                table: "QuestGoalDefinitions");
            migrationBuilder.DropIndex(
                name: "IX_QuestGoalDefinitions_SpentItemId",
                table: "QuestGoalDefinitions");
            migrationBuilder.DropIndex(
                name: "IX_NpcSpawns_ShowFromQuestId",
                table: "NpcSpawns");
            migrationBuilder.DropIndex(
                name: "IX_NpcSpawns_ShowWhileQuestId",
                table: "NpcSpawns");
            migrationBuilder.DropColumn(
                name: "PickupItemId",
                table: "WorldObjects");
            migrationBuilder.DropColumn(
                name: "SpentItemId",
                table: "QuestGoalDefinitions");
            migrationBuilder.DropColumn(
                name: "ShowFromQuestId",
                table: "NpcSpawns");
            migrationBuilder.DropColumn(
                name: "ShowWhileQuestId",
                table: "NpcSpawns");
            migrationBuilder.DropColumn(
                name: "MaxStackSize",
                table: "Items");
            migrationBuilder.DropColumn(
                name: "TradeLineId",
                table: "ConversationNodes");
            migrationBuilder.DropColumn(
                name: "MapId",
                table: "ConversationEntries");
        }
    }
}
