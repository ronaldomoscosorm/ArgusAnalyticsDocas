using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RMTecnologia.ArgusMetadataCollector.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class PhotoUpload : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "UploadPending",
                table: "StayPhotoSets",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "CloudUpload",
                table: "DockPhotoSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_StayPhotoSets_UploadPending",
                table: "StayPhotoSets",
                column: "UploadPending");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_StayPhotoSets_UploadPending",
                table: "StayPhotoSets");

            migrationBuilder.DropColumn(
                name: "UploadPending",
                table: "StayPhotoSets");

            migrationBuilder.DropColumn(
                name: "CloudUpload",
                table: "DockPhotoSettings");
        }
    }
}
