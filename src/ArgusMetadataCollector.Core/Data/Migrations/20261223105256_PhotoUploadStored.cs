using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RMTecnologia.ArgusMetadataCollector.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class PhotoUploadStored : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "UploadedAtUtc",
                table: "StayPhotoSets",
                type: "TEXT",
                nullable: true);

            // Fotos guardadas antes: entram na fila. O envio descarta as de docas com a opção desligada.
            migrationBuilder.Sql("UPDATE StayPhotoSets SET UploadPending = 1 WHERE FinalizedAtUtc IS NOT NULL AND Level IS NOT NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "UploadedAtUtc",
                table: "StayPhotoSets");
        }
    }
}
