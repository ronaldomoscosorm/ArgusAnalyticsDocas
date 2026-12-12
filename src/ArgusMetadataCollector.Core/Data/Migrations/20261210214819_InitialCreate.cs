using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RMTecnologia.ArgusMetadataCollector.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Cameras",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Host = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                    RtspPort = table.Column<int>(type: "INTEGER", nullable: false),
                    HttpsPort = table.Column<int>(type: "INTEGER", nullable: false),
                    CredentialTarget = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    TrustedCertificatePem = table.Column<string>(type: "TEXT", nullable: true),
                    IgnoreCertificateValidation = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastConfirmedContactUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Cameras", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CaptureSessions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CameraId = table.Column<int>(type: "INTEGER", nullable: false),
                    Profile = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    FiltersJson = table.Column<string>(type: "TEXT", nullable: false),
                    DurationMode = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    StartedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    EndsAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    FinishedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    RetentionDays = table.Column<int>(type: "INTEGER", nullable: true),
                    State = table.Column<int>(type: "INTEGER", nullable: false),
                    StateReason = table.Column<string>(type: "TEXT", nullable: true),
                    MessagesReceived = table.Column<long>(type: "INTEGER", nullable: false),
                    MessagesPersisted = table.Column<long>(type: "INTEGER", nullable: false),
                    EventsNormalized = table.Column<long>(type: "INTEGER", nullable: false),
                    ParseFailures = table.Column<long>(type: "INTEGER", nullable: false),
                    Reconnections = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaptureSessions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaptureSessions_Cameras_CameraId",
                        column: x => x.CameraId,
                        principalTable: "Cameras",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ConfigurationSnapshots",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CameraId = table.Column<int>(type: "INTEGER", nullable: true),
                    ApiVersion = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    Source = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    CapturedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    RawJson = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConfigurationSnapshots", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ConfigurationSnapshots_Cameras_CameraId",
                        column: x => x.CameraId,
                        principalTable: "Cameras",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DockMappings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CameraId = table.Column<int>(type: "INTEGER", nullable: false),
                    ScenarioKey = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    DockCode = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    ValidFromUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ValidToUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DockMappings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DockMappings_Cameras_CameraId",
                        column: x => x.CameraId,
                        principalTable: "Cameras",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ImportedFiles",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    FileName = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SizeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    ImportedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CameraId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportedFiles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ImportedFiles_Cameras_CameraId",
                        column: x => x.CameraId,
                        principalTable: "Cameras",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CaptureIncidents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CaptureSessionId = table.Column<int>(type: "INTEGER", nullable: false),
                    ConnectionSegmentId = table.Column<long>(type: "INTEGER", nullable: true),
                    Type = table.Column<int>(type: "INTEGER", nullable: false),
                    StartedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    EndedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Reason = table.Column<string>(type: "TEXT", nullable: true),
                    AffectedRecords = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaptureIncidents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaptureIncidents_CaptureSessions_CaptureSessionId",
                        column: x => x.CaptureSessionId,
                        principalTable: "CaptureSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ConnectionSegments",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CaptureSessionId = table.Column<int>(type: "INTEGER", nullable: false),
                    ConnectedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    DisconnectedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    DisconnectReason = table.Column<string>(type: "TEXT", nullable: true),
                    LastVerifiedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConnectionSegments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ConnectionSegments_CaptureSessions_CaptureSessionId",
                        column: x => x.CaptureSessionId,
                        principalTable: "CaptureSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RawMessages",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Origin = table.Column<int>(type: "INTEGER", nullable: false),
                    CameraId = table.Column<int>(type: "INTEGER", nullable: true),
                    CaptureSessionId = table.Column<int>(type: "INTEGER", nullable: true),
                    ConnectionSegmentId = table.Column<long>(type: "INTEGER", nullable: true),
                    ImportedFileId = table.Column<int>(type: "INTEGER", nullable: true),
                    ReceivedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CaptureTimeKnown = table.Column<bool>(type: "INTEGER", nullable: false),
                    Format = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    Payload = table.Column<byte[]>(type: "BLOB", nullable: false),
                    PayloadSize = table.Column<long>(type: "INTEGER", nullable: false),
                    PayloadSha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    ParseStatus = table.Column<int>(type: "INTEGER", nullable: false),
                    ParseError = table.Column<string>(type: "TEXT", nullable: true),
                    ParsedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ParserVersion = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RawMessages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RawMessages_Cameras_CameraId",
                        column: x => x.CameraId,
                        principalTable: "Cameras",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RawMessages_CaptureSessions_CaptureSessionId",
                        column: x => x.CaptureSessionId,
                        principalTable: "CaptureSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RawMessages_ConnectionSegments_ConnectionSegmentId",
                        column: x => x.ConnectionSegmentId,
                        principalTable: "ConnectionSegments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RawMessages_ImportedFiles_ImportedFileId",
                        column: x => x.ImportedFileId,
                        principalTable: "ImportedFiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MetadataEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RawMessageId = table.Column<long>(type: "INTEGER", nullable: false),
                    NotificationIndex = table.Column<int>(type: "INTEGER", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    CameraId = table.Column<int>(type: "INTEGER", nullable: true),
                    CaptureSessionId = table.Column<int>(type: "INTEGER", nullable: true),
                    ReceivedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CameraTimeRaw = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    CameraTimeUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    TopicRaw = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    Topic = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    TopicDialect = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    ProducerReference = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    OperationRaw = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    Operation = table.Column<int>(type: "INTEGER", nullable: false),
                    AnalyticsDevice = table.Column<int>(type: "INTEGER", nullable: true),
                    ScenarioKey = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    AnalyticsEventType = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MetadataEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MetadataEvents_RawMessages_RawMessageId",
                        column: x => x.RawMessageId,
                        principalTable: "RawMessages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MetadataEventItems",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    MetadataEventId = table.Column<long>(type: "INTEGER", nullable: false),
                    Group = table.Column<int>(type: "INTEGER", nullable: false),
                    Ordinal = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Value = table.Column<string>(type: "TEXT", nullable: true),
                    IsElementItem = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MetadataEventItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MetadataEventItems_MetadataEvents_MetadataEventId",
                        column: x => x.MetadataEventId,
                        principalTable: "MetadataEvents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Cameras_Name",
                table: "Cameras",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CaptureIncidents_CaptureSessionId_StartedAtUtc",
                table: "CaptureIncidents",
                columns: new[] { "CaptureSessionId", "StartedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_CaptureSessions_CameraId_State",
                table: "CaptureSessions",
                columns: new[] { "CameraId", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_ConfigurationSnapshots_CameraId_CapturedAtUtc",
                table: "ConfigurationSnapshots",
                columns: new[] { "CameraId", "CapturedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ConfigurationSnapshots_Sha256",
                table: "ConfigurationSnapshots",
                column: "Sha256");

            migrationBuilder.CreateIndex(
                name: "IX_ConnectionSegments_CaptureSessionId_ConnectedAtUtc",
                table: "ConnectionSegments",
                columns: new[] { "CaptureSessionId", "ConnectedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_DockMappings_CameraId_ScenarioKey_ValidFromUtc",
                table: "DockMappings",
                columns: new[] { "CameraId", "ScenarioKey", "ValidFromUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ImportedFiles_CameraId",
                table: "ImportedFiles",
                column: "CameraId");

            migrationBuilder.CreateIndex(
                name: "IX_ImportedFiles_Sha256",
                table: "ImportedFiles",
                column: "Sha256",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MetadataEventItems_MetadataEventId_Group_Ordinal",
                table: "MetadataEventItems",
                columns: new[] { "MetadataEventId", "Group", "Ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MetadataEventItems_Name",
                table: "MetadataEventItems",
                column: "Name");

            migrationBuilder.CreateIndex(
                name: "IX_MetadataEvents_CameraId_ReceivedAtUtc",
                table: "MetadataEvents",
                columns: new[] { "CameraId", "ReceivedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_MetadataEvents_CaptureSessionId",
                table: "MetadataEvents",
                column: "CaptureSessionId");

            migrationBuilder.CreateIndex(
                name: "IX_MetadataEvents_RawMessageId_NotificationIndex",
                table: "MetadataEvents",
                columns: new[] { "RawMessageId", "NotificationIndex" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MetadataEvents_ReceivedAtUtc",
                table: "MetadataEvents",
                column: "ReceivedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_MetadataEvents_ScenarioKey_CameraTimeUtc",
                table: "MetadataEvents",
                columns: new[] { "ScenarioKey", "CameraTimeUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_MetadataEvents_Topic",
                table: "MetadataEvents",
                column: "Topic");

            migrationBuilder.CreateIndex(
                name: "IX_RawMessages_CameraId_ReceivedAtUtc",
                table: "RawMessages",
                columns: new[] { "CameraId", "ReceivedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_RawMessages_CaptureSessionId",
                table: "RawMessages",
                column: "CaptureSessionId");

            migrationBuilder.CreateIndex(
                name: "IX_RawMessages_ConnectionSegmentId",
                table: "RawMessages",
                column: "ConnectionSegmentId");

            migrationBuilder.CreateIndex(
                name: "IX_RawMessages_ImportedFileId",
                table: "RawMessages",
                column: "ImportedFileId");

            migrationBuilder.CreateIndex(
                name: "IX_RawMessages_ParseStatus",
                table: "RawMessages",
                column: "ParseStatus");

            migrationBuilder.CreateIndex(
                name: "IX_RawMessages_ReceivedAtUtc",
                table: "RawMessages",
                column: "ReceivedAtUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CaptureIncidents");

            migrationBuilder.DropTable(
                name: "ConfigurationSnapshots");

            migrationBuilder.DropTable(
                name: "DockMappings");

            migrationBuilder.DropTable(
                name: "MetadataEventItems");

            migrationBuilder.DropTable(
                name: "MetadataEvents");

            migrationBuilder.DropTable(
                name: "RawMessages");

            migrationBuilder.DropTable(
                name: "ConnectionSegments");

            migrationBuilder.DropTable(
                name: "ImportedFiles");

            migrationBuilder.DropTable(
                name: "CaptureSessions");

            migrationBuilder.DropTable(
                name: "Cameras");
        }
    }
}
