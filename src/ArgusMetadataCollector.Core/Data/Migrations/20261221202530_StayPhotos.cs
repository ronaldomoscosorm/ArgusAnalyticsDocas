using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RMTecnologia.ArgusMetadataCollector.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class StayPhotos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DockPhotoSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    DockCode = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    CameraId = table.Column<int>(type: "INTEGER", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DockPhotoSettings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DockPhotoSettings_Cameras_CameraId",
                        column: x => x.CameraId,
                        principalTable: "Cameras",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "StayPhotoSets",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    DockCode = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    CameraId = table.Column<int>(type: "INTEGER", nullable: false),
                    StayStartUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    StayEndUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    DurationSeconds = table.Column<double>(type: "REAL", nullable: true),
                    Level = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true),
                    Suspect = table.Column<bool>(type: "INTEGER", nullable: false),
                    Reasons = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    LastCaptureUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ClosedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    FinalizedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StayPhotoSets", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "StayPhotos",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    StayPhotoSetId = table.Column<int>(type: "INTEGER", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    CapturedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    FileName = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    Bytes = table.Column<int>(type: "INTEGER", nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StayPhotos", x => x.Id);
                    table.ForeignKey(
                        name: "FK_StayPhotos_StayPhotoSets_StayPhotoSetId",
                        column: x => x.StayPhotoSetId,
                        principalTable: "StayPhotoSets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DockPhotoSettings_CameraId",
                table: "DockPhotoSettings",
                column: "CameraId");

            migrationBuilder.CreateIndex(
                name: "IX_DockPhotoSettings_DockCode",
                table: "DockPhotoSettings",
                column: "DockCode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StayPhotos_StayPhotoSetId_CapturedAtUtc",
                table: "StayPhotos",
                columns: new[] { "StayPhotoSetId", "CapturedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_StayPhotoSets_DockCode_StayStartUtc",
                table: "StayPhotoSets",
                columns: new[] { "DockCode", "StayStartUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_StayPhotoSets_FinalizedAtUtc",
                table: "StayPhotoSets",
                column: "FinalizedAtUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DockPhotoSettings");

            migrationBuilder.DropTable(
                name: "StayPhotos");

            migrationBuilder.DropTable(
                name: "StayPhotoSets");
        }
    }
}
