using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RMTecnologia.ArgusMetadataCollector.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class OverlayManualReset : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ManualResetUtc",
                table: "OverlayConfigurations",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ManualResetUtc",
                table: "OverlayConfigurations");
        }
    }
}
