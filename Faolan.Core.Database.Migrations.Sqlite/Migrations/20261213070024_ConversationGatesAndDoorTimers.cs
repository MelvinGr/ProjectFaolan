using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faolan.Core.Database.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class ConversationGatesAndDoorTimers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<float>(
                name: "OpenSeconds",
                table: "WorldObjects",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<float>(
                name: "OpeningSeconds",
                table: "WorldObjects",
                type: "REAL",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ConversationOptionRequirements",
                columns: table => new
                {
                    NpcTemplateId = table.Column<uint>(type: "INTEGER", nullable: false),
                    OptionId = table.Column<uint>(type: "INTEGER", nullable: false),
                    QuestId = table.Column<uint>(type: "INTEGER", nullable: false),
                    AfterFirstGoal = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConversationOptionRequirements", x => new { x.NpcTemplateId, x.OptionId, x.QuestId });
                    table.ForeignKey(
                        name: "FK_ConversationOptionRequirements_NpcTemplates_NpcTemplateId",
                        column: x => x.NpcTemplateId,
                        principalTable: "NpcTemplates",
                        principalColumn: "TemplateId",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ConversationOptionRequirements_QuestDefinitions_QuestId",
                        column: x => x.QuestId,
                        principalTable: "QuestDefinitions",
                        principalColumn: "QuestId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ConversationOptionWithdrawals",
                columns: table => new
                {
                    NpcTemplateId = table.Column<uint>(type: "INTEGER", nullable: false),
                    OptionId = table.Column<uint>(type: "INTEGER", nullable: false),
                    QuestId = table.Column<uint>(type: "INTEGER", nullable: false),
                    QuestState = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConversationOptionWithdrawals", x => new { x.NpcTemplateId, x.OptionId, x.QuestId });
                    table.CheckConstraint("CK_ConversationOptionWithdrawal_QuestState", "QuestState IN (0, 1)");
                    table.ForeignKey(
                        name: "FK_ConversationOptionWithdrawals_NpcTemplates_NpcTemplateId",
                        column: x => x.NpcTemplateId,
                        principalTable: "NpcTemplates",
                        principalColumn: "TemplateId",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ConversationOptionWithdrawals_QuestDefinitions_QuestId",
                        column: x => x.QuestId,
                        principalTable: "QuestDefinitions",
                        principalColumn: "QuestId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "RotatingGreetings",
                columns: table => new
                {
                    NpcTemplateId = table.Column<uint>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RotatingGreetings", x => x.NpcTemplateId);
                    table.ForeignKey(
                        name: "FK_RotatingGreetings_NpcTemplates_NpcTemplateId",
                        column: x => x.NpcTemplateId,
                        principalTable: "NpcTemplates",
                        principalColumn: "TemplateId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ConversationOptionRequirements_QuestId",
                table: "ConversationOptionRequirements",
                column: "QuestId");

            migrationBuilder.CreateIndex(
                name: "IX_ConversationOptionWithdrawals_QuestId",
                table: "ConversationOptionWithdrawals",
                column: "QuestId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ConversationOptionRequirements");

            migrationBuilder.DropTable(
                name: "ConversationOptionWithdrawals");

            migrationBuilder.DropTable(
                name: "RotatingGreetings");

            migrationBuilder.DropColumn(
                name: "OpenSeconds",
                table: "WorldObjects");

            migrationBuilder.DropColumn(
                name: "OpeningSeconds",
                table: "WorldObjects");
        }
    }
}
