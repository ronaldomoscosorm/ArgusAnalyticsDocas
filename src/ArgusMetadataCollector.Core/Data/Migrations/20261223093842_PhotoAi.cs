using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RMTecnologia.ArgusMetadataCollector.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class PhotoAi : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AiReason",
                table: "StayPhotoSets",
                type: "TEXT",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AiVerdict",
                table: "StayPhotoSets",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ByAi",
                table: "DockPresenceProofs",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "AiCheck",
                table: "DockPhotoSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "PhotoAiKeys",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ProtectedApiKey = table.Column<byte[]>(type: "BLOB", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PhotoAiKeys", x => x.Id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PhotoAiKeys");

            migrationBuilder.DropColumn(
                name: "AiReason",
                table: "StayPhotoSets");

            migrationBuilder.DropColumn(
                name: "AiVerdict",
                table: "StayPhotoSets");

            migrationBuilder.DropColumn(
                name: "ByAi",
                table: "DockPresenceProofs");

            migrationBuilder.DropColumn(
                name: "AiCheck",
                table: "DockPhotoSettings");
        }
    }
}
