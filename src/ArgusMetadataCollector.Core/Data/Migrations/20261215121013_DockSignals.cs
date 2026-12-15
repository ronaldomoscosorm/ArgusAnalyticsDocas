using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RMTecnologia.ArgusMetadataCollector.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class DockSignals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DockSignals",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    DockCode = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    CameraId = table.Column<int>(type: "INTEGER", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    FreeProfile = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    NoDataProfile = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    LevelProfiles = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    AppliedProfile = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    AppliedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DockSignals", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DockSignals_Cameras_CameraId",
                        column: x => x.CameraId,
                        principalTable: "Cameras",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DockSignals_CameraId",
                table: "DockSignals",
                column: "CameraId");

            migrationBuilder.CreateIndex(
                name: "IX_DockSignals_DockCode",
                table: "DockSignals",
                column: "DockCode",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DockSignals");
        }
    }
}
