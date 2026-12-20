using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faolan.Core.Database.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class NpcAmbushObjectTrigger : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<uint>(
                name: "QuestDefinitionId",
                table: "NpcAmbushes",
                type: "INTEGER",
                nullable: true,
                oldClrType: typeof(uint),
                oldType: "INTEGER");

            migrationBuilder.AlterColumn<uint>(
                name: "GoalId",
                table: "NpcAmbushes",
                type: "INTEGER",
                nullable: true,
                oldClrType: typeof(uint),
                oldType: "INTEGER");

            migrationBuilder.AddColumn<float>(
                name: "SpotX",
                table: "NpcAmbushes",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<float>(
                name: "SpotY",
                table: "NpcAmbushes",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<float>(
                name: "SpotZ",
                table: "NpcAmbushes",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<uint>(
                name: "TriggerWorldObjectId",
                table: "NpcAmbushes",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_NpcAmbushes_TriggerWorldObjectId",
                table: "NpcAmbushes",
                column: "TriggerWorldObjectId");

            migrationBuilder.AddForeignKey(
                name: "FK_NpcAmbushes_WorldObjects_TriggerWorldObjectId",
                table: "NpcAmbushes",
                column: "TriggerWorldObjectId",
                principalTable: "WorldObjects",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_NpcAmbushes_WorldObjects_TriggerWorldObjectId",
                table: "NpcAmbushes");

            migrationBuilder.DropIndex(
                name: "IX_NpcAmbushes_TriggerWorldObjectId",
                table: "NpcAmbushes");

            migrationBuilder.DropColumn(
                name: "SpotX",
                table: "NpcAmbushes");

            migrationBuilder.DropColumn(
                name: "SpotY",
                table: "NpcAmbushes");

            migrationBuilder.DropColumn(
                name: "SpotZ",
                table: "NpcAmbushes");

            migrationBuilder.DropColumn(
                name: "TriggerWorldObjectId",
                table: "NpcAmbushes");

            migrationBuilder.AlterColumn<uint>(
                name: "QuestDefinitionId",
                table: "NpcAmbushes",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0u,
                oldClrType: typeof(uint),
                oldType: "INTEGER",
                oldNullable: true);

            migrationBuilder.AlterColumn<uint>(
                name: "GoalId",
                table: "NpcAmbushes",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0u,
                oldClrType: typeof(uint),
                oldType: "INTEGER",
                oldNullable: true);
        }
    }
}
