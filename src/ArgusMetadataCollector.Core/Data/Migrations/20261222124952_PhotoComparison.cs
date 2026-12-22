using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RMTecnologia.ArgusMetadataCollector.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class PhotoComparison : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "AlreadyPhotoId",
                table: "StayPhotoSets",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "AlreadyScore",
                table: "StayPhotoSets",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "AlreadySinceUtc",
                table: "StayPhotoSets",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DecidedAtUtc",
                table: "StayPhotoSets",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Decision",
                table: "StayPhotoSets",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "None");

            migrationBuilder.AddColumn<bool>(
                name: "DecisionAutomatic",
                table: "StayPhotoSets",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "DecisionError",
                table: "StayPhotoSets",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "DecisionPending",
                table: "StayPhotoSets",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "PreviousEndUtc",
                table: "StayPhotoSets",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "SameTruckScore",
                table: "StayPhotoSets",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SameTruckSetId",
                table: "StayPhotoSets",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StayCameraId",
                table: "StayPhotoSets",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AutoJoin",
                table: "DockPhotoSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<double>(
                name: "AutoJoinThreshold",
                table: "DockPhotoSettings",
                type: "REAL",
                nullable: false,
                defaultValue: 0.85);

            migrationBuilder.AddColumn<double>(
                name: "RegionHeight",
                table: "DockPhotoSettings",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "RegionWidth",
                table: "DockPhotoSettings",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "RegionX",
                table: "DockPhotoSettings",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "RegionY",
                table: "DockPhotoSettings",
                type: "REAL",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_StayPhotoSets_DecisionPending",
                table: "StayPhotoSets",
                column: "DecisionPending");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_StayPhotoSets_DecisionPending",
                table: "StayPhotoSets");

            migrationBuilder.DropColumn(
                name: "AlreadyPhotoId",
                table: "StayPhotoSets");

            migrationBuilder.DropColumn(
                name: "AlreadyScore",
                table: "StayPhotoSets");

            migrationBuilder.DropColumn(
                name: "AlreadySinceUtc",
                table: "StayPhotoSets");

            migrationBuilder.DropColumn(
                name: "DecidedAtUtc",
                table: "StayPhotoSets");

            migrationBuilder.DropColumn(
                name: "Decision",
                table: "StayPhotoSets");

            migrationBuilder.DropColumn(
                name: "DecisionAutomatic",
                table: "StayPhotoSets");

            migrationBuilder.DropColumn(
                name: "DecisionError",
                table: "StayPhotoSets");

            migrationBuilder.DropColumn(
                name: "DecisionPending",
                table: "StayPhotoSets");

            migrationBuilder.DropColumn(
                name: "PreviousEndUtc",
                table: "StayPhotoSets");

            migrationBuilder.DropColumn(
                name: "SameTruckScore",
                table: "StayPhotoSets");

            migrationBuilder.DropColumn(
                name: "SameTruckSetId",
                table: "StayPhotoSets");

            migrationBuilder.DropColumn(
                name: "StayCameraId",
                table: "StayPhotoSets");

            migrationBuilder.DropColumn(
                name: "AutoJoin",
                table: "DockPhotoSettings");

            migrationBuilder.DropColumn(
                name: "AutoJoinThreshold",
                table: "DockPhotoSettings");

            migrationBuilder.DropColumn(
                name: "RegionHeight",
                table: "DockPhotoSettings");

            migrationBuilder.DropColumn(
                name: "RegionWidth",
                table: "DockPhotoSettings");

            migrationBuilder.DropColumn(
                name: "RegionX",
                table: "DockPhotoSettings");

            migrationBuilder.DropColumn(
                name: "RegionY",
                table: "DockPhotoSettings");
        }
    }
}
