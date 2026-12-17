using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RMTecnologia.ArgusMetadataCollector.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class PlateReads : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "LastPlateReadId",
                table: "ReplicationTargets",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateTable(
                name: "PlateDockLinks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CameraId = table.Column<int>(type: "INTEGER", nullable: false),
                    Area = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    DockCode = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    StartCapture = table.Column<bool>(type: "INTEGER", nullable: false),
                    ValidFromUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ValidToUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlateDockLinks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PlateDockLinks_Cameras_CameraId",
                        column: x => x.CameraId,
                        principalTable: "Cameras",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PlateReads",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RawMessageId = table.Column<long>(type: "INTEGER", nullable: false),
                    NotificationIndex = table.Column<int>(type: "INTEGER", nullable: false),
                    CameraId = table.Column<int>(type: "INTEGER", nullable: true),
                    CaptureSessionId = table.Column<int>(type: "INTEGER", nullable: true),
                    TimeUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ReceivedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Topic = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    Plate = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    PlateNormalized = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    EventType = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    Country = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    Region = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    Area = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    Direction = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    ListName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    Confidence = table.Column<double>(type: "REAL", nullable: true),
                    VehicleId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    DockCode = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    PlateDockLinkId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlateReads", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PlateDockLinks_CameraId_ValidFromUtc",
                table: "PlateDockLinks",
                columns: new[] { "CameraId", "ValidFromUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_PlateReads_DockCode_TimeUtc",
                table: "PlateReads",
                columns: new[] { "DockCode", "TimeUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_PlateReads_PlateNormalized",
                table: "PlateReads",
                column: "PlateNormalized");

            migrationBuilder.CreateIndex(
                name: "IX_PlateReads_RawMessageId_NotificationIndex",
                table: "PlateReads",
                columns: new[] { "RawMessageId", "NotificationIndex" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PlateReads_TimeUtc",
                table: "PlateReads",
                column: "TimeUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PlateDockLinks");

            migrationBuilder.DropTable(
                name: "PlateReads");

            migrationBuilder.DropColumn(
                name: "LastPlateReadId",
                table: "ReplicationTargets");
        }
    }
}
