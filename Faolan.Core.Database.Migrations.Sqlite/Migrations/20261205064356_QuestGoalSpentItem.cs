using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faolan.Core.Database.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class QuestGoalSpentItem : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<uint>(
                name: "SpentItemId",
                table: "QuestGoalDefinitions",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_QuestGoalDefinitions_SpentItemId",
                table: "QuestGoalDefinitions",
                column: "SpentItemId");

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
                name: "FK_QuestGoalDefinitions_Items_SpentItemId",
                table: "QuestGoalDefinitions");

            migrationBuilder.DropIndex(
                name: "IX_QuestGoalDefinitions_SpentItemId",
                table: "QuestGoalDefinitions");

            migrationBuilder.DropColumn(
                name: "SpentItemId",
                table: "QuestGoalDefinitions");
        }
    }
}
