using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuranAudioManager.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Jobs",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    HangfireJobId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    Type = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    RequestedReciterName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    TotalCount = table.Column<int>(type: "int", nullable: false),
                    SucceededCount = table.Column<int>(type: "int", nullable: false),
                    SkippedCount = table.Column<int>(type: "int", nullable: false),
                    FailedCount = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    StartedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    CompletedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ErrorMessage = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Jobs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Reciters",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SourceSiteId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    DisplayName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    NormalizedName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    SourcePageUrl = table.Column<string>(type: "nvarchar(1024)", maxLength: 1024, nullable: false),
                    CollectionKind = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    DiscoveredSurahCount = table.Column<int>(type: "int", nullable: false),
                    FirstSeenAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastSeenAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Reciters", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RemoteObjects",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    BucketName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Key = table.Column<string>(type: "nvarchar(1024)", maxLength: 1024, nullable: false),
                    KeyPrefix = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    ParsedReciterName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    ParsedSurahNumber = table.Column<int>(type: "int", nullable: true),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    ETag = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    LastModifiedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    InventorySeenAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ParseStatus = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RemoteObjects", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "JobEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    JobId = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Severity = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Message = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: false),
                    RelatedReciterName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    RelatedSurahNumber = table.Column<int>(type: "int", nullable: true),
                    RelatedFileId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JobEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_JobEvents_Jobs_JobId",
                        column: x => x.JobId,
                        principalTable: "Jobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "RecitationFiles",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ReciterId = table.Column<long>(type: "bigint", nullable: false),
                    SurahNumber = table.Column<int>(type: "int", nullable: false),
                    SurahName = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    DurationText = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    SourceDownloadUrl = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: false),
                    SourceExtension = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    LocalPath = table.Column<string>(type: "nvarchar(1024)", maxLength: 1024, nullable: true),
                    LocalStatus = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ValidationStatus = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    RemoteStatus = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    LastDownloadedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastValidatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastUploadedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ErrorMessage = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecitationFiles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RecitationFiles_Reciters_ReciterId",
                        column: x => x.ReciterId,
                        principalTable: "Reciters",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_JobEvents_JobId_CreatedAtUtc",
                table: "JobEvents",
                columns: new[] { "JobId", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Jobs_HangfireJobId",
                table: "Jobs",
                column: "HangfireJobId");

            migrationBuilder.CreateIndex(
                name: "IX_RecitationFiles_ReciterId_SurahNumber_SourceDownloadUrl",
                table: "RecitationFiles",
                columns: new[] { "ReciterId", "SurahNumber", "SourceDownloadUrl" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Reciters_NormalizedName",
                table: "Reciters",
                column: "NormalizedName");

            migrationBuilder.CreateIndex(
                name: "IX_Reciters_SourceSiteId",
                table: "Reciters",
                column: "SourceSiteId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RemoteObjects_BucketName_Key",
                table: "RemoteObjects",
                columns: new[] { "BucketName", "Key" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "JobEvents");

            migrationBuilder.DropTable(
                name: "RecitationFiles");

            migrationBuilder.DropTable(
                name: "RemoteObjects");

            migrationBuilder.DropTable(
                name: "Jobs");

            migrationBuilder.DropTable(
                name: "Reciters");
        }
    }
}
