using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faolan.Core.Database.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class MovementSets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "MovementSets",
                columns: table => new
                {
                    Id = table.Column<uint>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    WalkSpeed = table.Column<float>(type: "REAL", nullable: false),
                    RunSpeed = table.Column<float>(type: "REAL", nullable: false),
                    SprintSpeed = table.Column<float>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MovementSets", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MonsterMovements",
                columns: table => new
                {
                    MonsterDataId = table.Column<uint>(type: "INTEGER", nullable: false),
                    IdleMovementSetId = table.Column<uint>(type: "INTEGER", nullable: false),
                    CombatMovementSetId = table.Column<uint>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MonsterMovements", x => x.MonsterDataId);
                    table.ForeignKey(
                        name: "FK_MonsterMovements_MovementSets_CombatMovementSetId",
                        column: x => x.CombatMovementSetId,
                        principalTable: "MovementSets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_MonsterMovements_MovementSets_IdleMovementSetId",
                        column: x => x.IdleMovementSetId,
                        principalTable: "MovementSets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MonsterMovements_CombatMovementSetId",
                table: "MonsterMovements",
                column: "CombatMovementSetId");

            migrationBuilder.CreateIndex(
                name: "IX_MonsterMovements_IdleMovementSetId",
                table: "MonsterMovements",
                column: "IdleMovementSetId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MonsterMovements");

            migrationBuilder.DropTable(
                name: "MovementSets");
        }
    }
}
