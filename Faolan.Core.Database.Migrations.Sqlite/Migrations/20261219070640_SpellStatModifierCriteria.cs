using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faolan.Core.Database.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class SpellStatModifierCriteria : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SpellSpellStatModifierCriteria",
                columns: table => new
                {
                    SpellId = table.Column<uint>(type: "INTEGER", nullable: false),
                    Sequence = table.Column<int>(type: "INTEGER", nullable: false),
                    Pos = table.Column<uint>(type: "INTEGER", nullable: false),
                    CriterionId = table.Column<uint>(type: "INTEGER", nullable: false),
                    Value = table.Column<uint>(type: "INTEGER", nullable: false),
                    Operator = table.Column<uint>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SpellSpellStatModifierCriteria", x => new { x.SpellId, x.Sequence, x.Pos });
                    table.ForeignKey(
                        name: "FK_SpellSpellStatModifierCriteria_SpellSpellStatModifiers_SpellId_Sequence",
                        columns: x => new { x.SpellId, x.Sequence },
                        principalTable: "SpellSpellStatModifiers",
                        principalColumns: new[] { "SpellId", "Sequence" },
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SpellSpellStatModifierCriteria");
        }
    }
}
