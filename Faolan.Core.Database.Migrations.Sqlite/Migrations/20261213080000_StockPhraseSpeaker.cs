using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faolan.Core.Database.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class StockPhraseSpeaker : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_StockPhrases",
                table: "StockPhrases");

            // Every line stored before the speaker was part of the key is Kalanthes's beach speech, spoken by the
            // create intro's Kalanthes (NpcTemplate 2704), so the existing rows become his.
            migrationBuilder.AddColumn<uint>(
                name: "NpcTemplateId",
                table: "StockPhrases",
                type: "INTEGER",
                nullable: false,
                defaultValue: 2704u);

            migrationBuilder.AddPrimaryKey(
                name: "PK_StockPhrases",
                table: "StockPhrases",
                columns: new[] { "NpcTemplateId", "Key" });

            migrationBuilder.AddForeignKey(
                name: "FK_StockPhrases_NpcTemplates_NpcTemplateId",
                table: "StockPhrases",
                column: "NpcTemplateId",
                principalTable: "NpcTemplates",
                principalColumn: "TemplateId",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_StockPhrases_NpcTemplates_NpcTemplateId",
                table: "StockPhrases");

            migrationBuilder.DropPrimaryKey(
                name: "PK_StockPhrases",
                table: "StockPhrases");

            migrationBuilder.DropColumn(
                name: "NpcTemplateId",
                table: "StockPhrases");

            migrationBuilder.AddPrimaryKey(
                name: "PK_StockPhrases",
                table: "StockPhrases",
                column: "Key");
        }
    }
}
