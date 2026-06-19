using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuranAudioManager.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DropRemoteObjectsAndLegacyMoveJobs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE [JobEvents]
                WHERE [JobId] IN (
                    SELECT [Id]
                    FROM [Jobs]
                    WHERE [Type] = N'R2LegacyPrefixMove'
                );
                """);

            migrationBuilder.Sql("""
                DELETE [Jobs]
                WHERE [Type] = N'R2LegacyPrefixMove';
                """);

            migrationBuilder.DropTable(
                name: "RemoteObjects");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RemoteObjects",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    BucketName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    ETag = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    InventorySeenAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Key = table.Column<string>(type: "nvarchar(1024)", maxLength: 1024, nullable: false),
                    KeyPrefix = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    LastModifiedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ParseStatus = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ParsedReciterName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    ParsedSurahNumber = table.Column<int>(type: "int", nullable: true),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RemoteObjects", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RemoteObjects_BucketName_Key",
                table: "RemoteObjects",
                columns: new[] { "BucketName", "Key" },
                unique: true);
        }
    }
}
