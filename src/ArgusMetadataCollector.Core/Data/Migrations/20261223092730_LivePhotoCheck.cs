using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RMTecnologia.ArgusMetadataCollector.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class LivePhotoCheck : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // As docas que já tiram fotos passam a conferir antes de liberar; dá para desligar na tela Fotos.
            migrationBuilder.AddColumn<bool>(
                name: "LiveCheck",
                table: "DockPhotoSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.CreateTable(
                name: "DockPresenceProofs",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    DockCode = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    AtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Score = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DockPresenceProofs", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DockPresenceProofs_AtUtc",
                table: "DockPresenceProofs",
                column: "AtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_DockPresenceProofs_DockCode_AtUtc",
                table: "DockPresenceProofs",
                columns: new[] { "DockCode", "AtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DockPresenceProofs");

            migrationBuilder.DropColumn(
                name: "LiveCheck",
                table: "DockPhotoSettings");
        }
    }
}
