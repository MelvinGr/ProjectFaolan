using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faolan.Core.Database.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddSpellProcs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SpellProcs",
                columns: table => new
                {
                    SpellId = table.Column<uint>(type: "INTEGER", nullable: false),
                    Sequence = table.Column<int>(type: "INTEGER", nullable: false),
                    SelfSpellId = table.Column<uint>(type: "INTEGER", nullable: true),
                    TargetSpellId = table.Column<uint>(type: "INTEGER", nullable: true),
                    Trigger = table.Column<uint>(type: "INTEGER", nullable: false),
                    Flags = table.Column<uint>(type: "INTEGER", nullable: false),
                    ProcsPerMinute = table.Column<int>(type: "INTEGER", nullable: false),
                    Getting = table.Column<bool>(type: "INTEGER", nullable: false),
                    RequiredFeatId = table.Column<uint>(type: "INTEGER", nullable: true),
                    ExcludedFeatId = table.Column<uint>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SpellProcs", x => new { x.SpellId, x.Sequence });
                    table.ForeignKey(
                        name: "FK_SpellProcs_Spells_SpellId",
                        column: x => x.SpellId,
                        principalTable: "Spells",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SpellProcs");
        }
    }
}
