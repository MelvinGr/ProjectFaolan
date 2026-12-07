using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faolan.Core.Database.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    /// <remarks>
    ///     Written in this folder's migration style: the EF 11 scaffolder reformats the whole snapshot. The schema change
    ///     is exactly the one `dotnet ef migrations add` produces for it; do not re-scaffold.
    /// </remarks>
    public partial class ConversationEdgePlayerGates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte>(
                name: "ConditionArchetype",
                table: "ConversationEdges",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<byte>(
                name: "ConditionRace",
                table: "ConversationEdges",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<byte>(
                name: "ConditionSex",
                table: "ConversationEdges",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_ConversationEdge_ConditionArchetype",
                table: "ConversationEdges",
                sql: "ConditionArchetype IN (0, 1, 2, 3, 4)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ConversationEdge_ConditionRace",
                table: "ConversationEdges",
                sql: "ConditionRace IN (1, 2, 3, 10)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ConversationEdge_ConditionSex",
                table: "ConversationEdges",
                sql: "ConditionSex IN (0, 1, 2, 3)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ConversationEdge_ConditionArchetype",
                table: "ConversationEdges");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ConversationEdge_ConditionRace",
                table: "ConversationEdges");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ConversationEdge_ConditionSex",
                table: "ConversationEdges");

            migrationBuilder.DropColumn(
                name: "ConditionArchetype",
                table: "ConversationEdges");

            migrationBuilder.DropColumn(
                name: "ConditionRace",
                table: "ConversationEdges");

            migrationBuilder.DropColumn(
                name: "ConditionSex",
                table: "ConversationEdges");
        }
    }
}
