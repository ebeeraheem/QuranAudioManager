using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuranAudioManager.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddR2StructureScansAndSimplifyRemoteStatus : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE [RecitationFiles]
                SET [RemoteStatus] = N'MissingFromR2'
                WHERE [RemoteStatus] = N'UploadReady'
                """);

            migrationBuilder.CreateTable(
                name: "R2StructureScans",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    JobId = table.Column<long>(type: "bigint", nullable: true),
                    ScannedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    BucketName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    TotalObjectCount = table.Column<int>(type: "int", nullable: false),
                    MetadataObjectCount = table.Column<int>(type: "int", nullable: false),
                    AudioObjectCount = table.Column<int>(type: "int", nullable: false),
                    PhotoObjectCount = table.Column<int>(type: "int", nullable: false),
                    LegacyObjectCount = table.Column<int>(type: "int", nullable: false),
                    OtherObjectCount = table.Column<int>(type: "int", nullable: false),
                    ResultJson = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_R2StructureScans", x => x.Id);
                    table.ForeignKey(
                        name: "FK_R2StructureScans_Jobs_JobId",
                        column: x => x.JobId,
                        principalTable: "Jobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_R2StructureScans_JobId",
                table: "R2StructureScans",
                column: "JobId");

            migrationBuilder.CreateIndex(
                name: "IX_R2StructureScans_ScannedAtUtc",
                table: "R2StructureScans",
                column: "ScannedAtUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "R2StructureScans");
        }
    }
}
