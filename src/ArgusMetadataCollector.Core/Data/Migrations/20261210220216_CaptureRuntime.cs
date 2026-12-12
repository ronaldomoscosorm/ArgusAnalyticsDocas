using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RMTecnologia.ArgusMetadataCollector.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class CaptureRuntime : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CredentialTarget",
                table: "Cameras");

            migrationBuilder.AddColumn<int>(
                name: "Health",
                table: "CaptureSessions",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "HealthMessage",
                table: "CaptureSessions",
                type: "TEXT",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "MessagesExcluded",
                table: "CaptureSessions",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "MessagesLost",
                table: "CaptureSessions",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<DateTime>(
                name: "StopRequestedAtUtc",
                table: "CaptureSessions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CameraCredentials",
                columns: table => new
                {
                    CameraId = table.Column<int>(type: "INTEGER", nullable: false),
                    UserName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    ProtectedSecret = table.Column<byte[]>(type: "BLOB", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CameraCredentials", x => x.CameraId);
                    table.ForeignKey(
                        name: "FK_CameraCredentials_Cameras_CameraId",
                        column: x => x.CameraId,
                        principalTable: "Cameras",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CameraCredentials");

            migrationBuilder.DropColumn(
                name: "Health",
                table: "CaptureSessions");

            migrationBuilder.DropColumn(
                name: "HealthMessage",
                table: "CaptureSessions");

            migrationBuilder.DropColumn(
                name: "MessagesExcluded",
                table: "CaptureSessions");

            migrationBuilder.DropColumn(
                name: "MessagesLost",
                table: "CaptureSessions");

            migrationBuilder.DropColumn(
                name: "StopRequestedAtUtc",
                table: "CaptureSessions");

            migrationBuilder.AddColumn<string>(
                name: "CredentialTarget",
                table: "Cameras",
                type: "TEXT",
                maxLength: 255,
                nullable: true);
        }
    }
}
