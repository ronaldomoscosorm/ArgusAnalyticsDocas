using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RMTecnologia.ArgusMetadataCollector.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class StaySwaps : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "SwapsChecked",
                table: "StayPhotoSets",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "StaySwaps",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    StayPhotoSetId = table.Column<int>(type: "INTEGER", nullable: false),
                    FromUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ToUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    BeforePhotoId = table.Column<long>(type: "INTEGER", nullable: true),
                    AfterPhotoId = table.Column<long>(type: "INTEGER", nullable: true),
                    ColorScore = table.Column<double>(type: "REAL", nullable: true),
                    State = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Automatic = table.Column<bool>(type: "INTEGER", nullable: false),
                    DecidedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Pending = table.Column<bool>(type: "INTEGER", nullable: false),
                    Error = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    AiVerdict = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    AiReason = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StaySwaps", x => x.Id);
                    table.ForeignKey(
                        name: "FK_StaySwaps_StayPhotoSets_StayPhotoSetId",
                        column: x => x.StayPhotoSetId,
                        principalTable: "StayPhotoSets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_StaySwaps_Pending",
                table: "StaySwaps",
                column: "Pending");

            migrationBuilder.CreateIndex(
                name: "IX_StaySwaps_StayPhotoSetId",
                table: "StaySwaps",
                column: "StayPhotoSetId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "StaySwaps");

            migrationBuilder.DropColumn(
                name: "SwapsChecked",
                table: "StayPhotoSets");
        }
    }
}
