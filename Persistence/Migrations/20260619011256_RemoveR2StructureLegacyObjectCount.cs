using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuranAudioManager.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RemoveR2StructureLegacyObjectCount : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LegacyObjectCount",
                table: "R2StructureScans");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "LegacyObjectCount",
                table: "R2StructureScans",
                type: "int",
                nullable: false,
                defaultValue: 0);
        }
    }
}
