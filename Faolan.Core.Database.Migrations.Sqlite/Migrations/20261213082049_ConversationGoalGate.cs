using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faolan.Core.Database.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class ConversationGoalGate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<uint>(
                name: "ConditionGoalId",
                table: "ConversationEntries",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ConversationEntries_ConditionGoalId",
                table: "ConversationEntries",
                column: "ConditionGoalId");

            migrationBuilder.AddForeignKey(
                name: "FK_ConversationEntries_QuestGoalDefinitions_ConditionGoalId",
                table: "ConversationEntries",
                column: "ConditionGoalId",
                principalTable: "QuestGoalDefinitions",
                principalColumn: "GoalId",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ConversationEntries_QuestGoalDefinitions_ConditionGoalId",
                table: "ConversationEntries");

            migrationBuilder.DropIndex(
                name: "IX_ConversationEntries_ConditionGoalId",
                table: "ConversationEntries");

            migrationBuilder.DropColumn(
                name: "ConditionGoalId",
                table: "ConversationEntries");
        }
    }
}
