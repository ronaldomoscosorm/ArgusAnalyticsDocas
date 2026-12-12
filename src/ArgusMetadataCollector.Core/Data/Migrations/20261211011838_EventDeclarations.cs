using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RMTecnologia.ArgusMetadataCollector.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class EventDeclarations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "EventDeclarationSnapshots",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CameraId = table.Column<int>(type: "INTEGER", nullable: false),
                    DiscoveredAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastConfirmedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    TopicCount = table.Column<int>(type: "INTEGER", nullable: false),
                    RawResponse = table.Column<byte[]>(type: "BLOB", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EventDeclarationSnapshots", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EventDeclarationSnapshots_Cameras_CameraId",
                        column: x => x.CameraId,
                        principalTable: "Cameras",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_EventDeclarationSnapshots_CameraId_DiscoveredAtUtc",
                table: "EventDeclarationSnapshots",
                columns: new[] { "CameraId", "DiscoveredAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EventDeclarationSnapshots");
        }
    }
}
