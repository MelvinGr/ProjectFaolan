using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faolan.Core.Database.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class SkillBooksAndGrantConditions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<uint>(
                name: "TrainsFeatId",
                table: "Items",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<uint>(
                name: "CriterionOperator",
                table: "FeatAbilityGrants",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<uint>(
                name: "CriterionStat",
                table: "FeatAbilityGrants",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<uint>(
                name: "CriterionValue",
                table: "FeatAbilityGrants",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TrainsFeatId",
                table: "Items");

            migrationBuilder.DropColumn(
                name: "CriterionOperator",
                table: "FeatAbilityGrants");

            migrationBuilder.DropColumn(
                name: "CriterionStat",
                table: "FeatAbilityGrants");

            migrationBuilder.DropColumn(
                name: "CriterionValue",
                table: "FeatAbilityGrants");
        }
    }
}
