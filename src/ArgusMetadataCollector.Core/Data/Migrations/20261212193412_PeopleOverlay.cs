using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RMTecnologia.ArgusMetadataCollector.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class PeopleOverlay : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CameraOverlays",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CameraId = table.Column<int>(type: "INTEGER", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    Template = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Position = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    FontSize = table.Column<int>(type: "INTEGER", nullable: true),
                    TextColor = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    BackgroundColor = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    FirstSlot = table.Column<int>(type: "INTEGER", nullable: false),
                    Identity = table.Column<int>(type: "INTEGER", nullable: true),
                    AppliedText = table.Column<string>(type: "TEXT", nullable: true),
                    AppliedLayout = table.Column<string>(type: "TEXT", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CameraOverlays", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CameraOverlays_Cameras_CameraId",
                        column: x => x.CameraId,
                        principalTable: "Cameras",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "OverlayConfigurations",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    ResetMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OverlayConfigurations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PeopleCounters",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CameraId = table.Column<int>(type: "INTEGER", nullable: false),
                    Device = table.Column<int>(type: "INTEGER", nullable: false),
                    ScenarioKey = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Direction = table.Column<int>(type: "INTEGER", nullable: false),
                    PeriodStartUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    PeriodCount = table.Column<long>(type: "INTEGER", nullable: false),
                    LastEventId = table.Column<long>(type: "INTEGER", nullable: false),
                    LastTotal = table.Column<long>(type: "INTEGER", nullable: true),
                    LastResetUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastCrossingUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PeopleCounters", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PeopleCounters_Cameras_CameraId",
                        column: x => x.CameraId,
                        principalTable: "Cameras",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CameraOverlays_CameraId_Kind",
                table: "CameraOverlays",
                columns: new[] { "CameraId", "Kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PeopleCounters_CameraId_Device_ScenarioKey",
                table: "PeopleCounters",
                columns: new[] { "CameraId", "Device", "ScenarioKey" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CameraOverlays");

            migrationBuilder.DropTable(
                name: "OverlayConfigurations");

            migrationBuilder.DropTable(
                name: "PeopleCounters");
        }
    }
}
