using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace ChillerApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InitialSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "chiller");

            migrationBuilder.CreateTable(
                name: "Accounts",
                schema: "chiller",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Username = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    NormalizedUsername = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    PasswordHash = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Accounts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ChillerModels",
                schema: "chiller",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Name = table.Column<string>(type: "nvarchar(180)", maxLength: 180, nullable: false),
                    RatedCapacityTr = table.Column<decimal>(type: "decimal(12,3)", precision: 12, scale: 3, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChillerModels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "FaultTypes",
                schema: "chiller",
                columns: table => new
                {
                    Code = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FaultTypes", x => x.Code);
                });

            migrationBuilder.CreateTable(
                name: "Locations",
                schema: "chiller",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Locations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ModelVersions",
                schema: "chiller",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(48)", maxLength: 48, nullable: false),
                    ManifestJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Active = table.Column<bool>(type: "bit", nullable: false),
                    RegisteredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ModelVersions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SensorDefinitions",
                schema: "chiller",
                columns: table => new
                {
                    Name = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false),
                    Unit = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SensorDefinitions", x => x.Name);
                });

            migrationBuilder.CreateTable(
                name: "AccountRoles",
                schema: "chiller",
                columns: table => new
                {
                    AccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Role = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountRoles", x => new { x.AccountId, x.Role });
                    table.ForeignKey(
                        name: "FK_AccountRoles_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalSchema: "chiller",
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AuditLogs",
                schema: "chiller",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ActorId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    At = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Action = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false),
                    Entity = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Previous = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Result = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    CorrelationId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditLogs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AuditLogs_Accounts_ActorId",
                        column: x => x.ActorId,
                        principalSchema: "chiller",
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AuthSessions",
                schema: "chiller",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RefreshHash = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RevokedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuthSessions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AuthSessions_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalSchema: "chiller",
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SimulationRuns",
                schema: "chiller",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SimulationRuns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SimulationRuns_Accounts_OwnerId",
                        column: x => x.OwnerId,
                        principalSchema: "chiller",
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Chillers",
                schema: "chiller",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    LocationId = table.Column<int>(type: "int", nullable: false),
                    ModelId = table.Column<int>(type: "int", nullable: false),
                    AllowsLive = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Chillers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Chillers_ChillerModels_ModelId",
                        column: x => x.ModelId,
                        principalSchema: "chiller",
                        principalTable: "ChillerModels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Chillers_Locations_LocationId",
                        column: x => x.LocationId,
                        principalSchema: "chiller",
                        principalTable: "Locations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DeviceGrants",
                schema: "chiller",
                columns: table => new
                {
                    AccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DeviceId = table.Column<string>(type: "nvarchar(32)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeviceGrants", x => new { x.AccountId, x.DeviceId });
                    table.ForeignKey(
                        name: "FK_DeviceGrants_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalSchema: "chiller",
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DeviceGrants_Chillers_DeviceId",
                        column: x => x.DeviceId,
                        principalSchema: "chiller",
                        principalTable: "Chillers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FaultEvents",
                schema: "chiller",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    DeviceId = table.Column<string>(type: "nvarchar(32)", nullable: false),
                    FaultCode = table.Column<string>(type: "nvarchar(120)", nullable: false),
                    ExternalId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Source = table.Column<int>(type: "int", nullable: false),
                    RunScope = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    EndedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Verification = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    MetadataJson = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FaultEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FaultEvents_Chillers_DeviceId",
                        column: x => x.DeviceId,
                        principalSchema: "chiller",
                        principalTable: "Chillers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FaultEvents_FaultTypes_FaultCode",
                        column: x => x.FaultCode,
                        principalSchema: "chiller",
                        principalTable: "FaultTypes",
                        principalColumn: "Code",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "HistoricalDevices",
                schema: "chiller",
                columns: table => new
                {
                    RunScope = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DeviceId = table.Column<string>(type: "nvarchar(32)", nullable: false),
                    ReportedModel = table.Column<string>(type: "nvarchar(180)", maxLength: 180, nullable: false),
                    RatedCapacityTr = table.Column<decimal>(type: "decimal(12,3)", precision: 12, scale: 3, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HistoricalDevices", x => new { x.RunScope, x.DeviceId });
                    table.ForeignKey(
                        name: "FK_HistoricalDevices_Chillers_DeviceId",
                        column: x => x.DeviceId,
                        principalSchema: "chiller",
                        principalTable: "Chillers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "OutboxMessages",
                schema: "chiller",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Kind = table.Column<string>(type: "nvarchar(48)", maxLength: 48, nullable: false),
                    DeviceId = table.Column<string>(type: "nvarchar(32)", nullable: false),
                    Source = table.Column<int>(type: "int", nullable: false),
                    RunScope = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EntityId = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    PublishedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LeaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LeaseUntil = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OutboxMessages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_OutboxMessages_Chillers_DeviceId",
                        column: x => x.DeviceId,
                        principalSchema: "chiller",
                        principalTable: "Chillers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SensorReadings",
                schema: "chiller",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    DeviceId = table.Column<string>(type: "nvarchar(32)", nullable: false),
                    Source = table.Column<int>(type: "int", nullable: false),
                    RunScope = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ObservedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    SchemaVersion = table.Column<int>(type: "int", nullable: false),
                    ValuesJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ActualCapacityTr = table.Column<decimal>(type: "decimal(15,6)", precision: 15, scale: 6, nullable: true),
                    ThermalCop = table.Column<decimal>(type: "decimal(15,6)", precision: 15, scale: 6, nullable: true),
                    ChilledDeltaTC = table.Column<decimal>(type: "decimal(15,6)", precision: 15, scale: 6, nullable: true),
                    PayloadHash = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    CorrelationId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    QuarantineReason = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SensorReadings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SensorReadings_Chillers_DeviceId",
                        column: x => x.DeviceId,
                        principalSchema: "chiller",
                        principalTable: "Chillers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PredictionJobs",
                schema: "chiller",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReadingId = table.Column<long>(type: "bigint", nullable: false),
                    ModelVersionId = table.Column<string>(type: "nvarchar(48)", nullable: false),
                    OriginalIngestionJob = table.Column<bool>(type: "bit", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    AvailableAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    QueuedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LeaseUntil = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LeaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    FinishedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastError = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PredictionJobs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PredictionJobs_ModelVersions_ModelVersionId",
                        column: x => x.ModelVersionId,
                        principalSchema: "chiller",
                        principalTable: "ModelVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PredictionJobs_SensorReadings_ReadingId",
                        column: x => x.ReadingId,
                        principalSchema: "chiller",
                        principalTable: "SensorReadings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TrainingAnnotations",
                schema: "chiller",
                columns: table => new
                {
                    ReadingId = table.Column<long>(type: "bigint", nullable: false),
                    FaultEventId = table.Column<long>(type: "bigint", nullable: false),
                    AnomalyLabel = table.Column<int>(type: "int", nullable: false),
                    DegradationLevel = table.Column<decimal>(type: "decimal(20,8)", precision: 20, scale: 8, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TrainingAnnotations", x => x.ReadingId);
                    table.ForeignKey(
                        name: "FK_TrainingAnnotations_FaultEvents_FaultEventId",
                        column: x => x.FaultEventId,
                        principalSchema: "chiller",
                        principalTable: "FaultEvents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TrainingAnnotations_SensorReadings_ReadingId",
                        column: x => x.ReadingId,
                        principalSchema: "chiller",
                        principalTable: "SensorReadings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Predictions",
                schema: "chiller",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    JobId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReadingId = table.Column<long>(type: "bigint", nullable: false),
                    DeviceId = table.Column<string>(type: "nvarchar(32)", nullable: false),
                    Source = table.Column<int>(type: "int", nullable: false),
                    RunScope = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ModelVersionId = table.Column<string>(type: "nvarchar(48)", nullable: false),
                    AnchorAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    WindowStart = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    InputRows = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    TaskType = table.Column<int>(type: "int", nullable: false),
                    HorizonMinutes = table.Column<int>(type: "int", nullable: true),
                    Score = table.Column<decimal>(type: "decimal(9,8)", precision: 9, scale: 8, nullable: true),
                    Probability = table.Column<decimal>(type: "decimal(9,8)", precision: 9, scale: 8, nullable: true),
                    FaultCode = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: true),
                    Detail = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    ModelMilliseconds = table.Column<int>(type: "int", nullable: false),
                    QueueToResultMilliseconds = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Predictions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Predictions_Chillers_DeviceId",
                        column: x => x.DeviceId,
                        principalSchema: "chiller",
                        principalTable: "Chillers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Predictions_ModelVersions_ModelVersionId",
                        column: x => x.ModelVersionId,
                        principalSchema: "chiller",
                        principalTable: "ModelVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Predictions_PredictionJobs_JobId",
                        column: x => x.JobId,
                        principalSchema: "chiller",
                        principalTable: "PredictionJobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Predictions_SensorReadings_ReadingId",
                        column: x => x.ReadingId,
                        principalSchema: "chiller",
                        principalTable: "SensorReadings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Alerts",
                schema: "chiller",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    PredictionId = table.Column<long>(type: "bigint", nullable: false),
                    LatestPredictionId = table.Column<long>(type: "bigint", nullable: false),
                    DeviceId = table.Column<string>(type: "nvarchar(32)", nullable: false),
                    Source = table.Column<int>(type: "int", nullable: false),
                    RunScope = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FaultCode = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    Version = table.Column<int>(type: "int", nullable: false),
                    Occurrences = table.Column<int>(type: "int", nullable: false),
                    OpenedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastSeenAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Alerts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Alerts_Chillers_DeviceId",
                        column: x => x.DeviceId,
                        principalSchema: "chiller",
                        principalTable: "Chillers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Alerts_Predictions_LatestPredictionId",
                        column: x => x.LatestPredictionId,
                        principalSchema: "chiller",
                        principalTable: "Predictions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Alerts_Predictions_PredictionId",
                        column: x => x.PredictionId,
                        principalSchema: "chiller",
                        principalTable: "Predictions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AlertHistory",
                schema: "chiller",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    AlertId = table.Column<long>(type: "bigint", nullable: false),
                    ActorId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    PriorState = table.Column<int>(type: "int", nullable: true),
                    ResultingState = table.Column<int>(type: "int", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    At = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AlertHistory", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AlertHistory_Accounts_ActorId",
                        column: x => x.ActorId,
                        principalSchema: "chiller",
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AlertHistory_Alerts_AlertId",
                        column: x => x.AlertId,
                        principalSchema: "chiller",
                        principalTable: "Alerts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "WorkOrders",
                schema: "chiller",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    DeviceId = table.Column<string>(type: "nvarchar(32)", nullable: false),
                    AlertId = table.Column<long>(type: "bigint", nullable: true),
                    Summary = table.Column<string>(type: "nvarchar(250)", maxLength: 250, nullable: false),
                    AssigneeId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    Version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkOrders", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WorkOrders_Accounts_AssigneeId",
                        column: x => x.AssigneeId,
                        principalSchema: "chiller",
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WorkOrders_Alerts_AlertId",
                        column: x => x.AlertId,
                        principalSchema: "chiller",
                        principalTable: "Alerts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WorkOrders_Chillers_DeviceId",
                        column: x => x.DeviceId,
                        principalSchema: "chiller",
                        principalTable: "Chillers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MaintenanceRecords",
                schema: "chiller",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    WorkOrderId = table.Column<long>(type: "bigint", nullable: false),
                    ActorId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Action = table.Column<int>(type: "int", nullable: false),
                    RecordedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Actions = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    Parts = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Observations = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    InspectionPassed = table.Column<bool>(type: "bit", nullable: true),
                    FaultVerified = table.Column<bool>(type: "bit", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MaintenanceRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MaintenanceRecords_Accounts_ActorId",
                        column: x => x.ActorId,
                        principalSchema: "chiller",
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MaintenanceRecords_WorkOrders_WorkOrderId",
                        column: x => x.WorkOrderId,
                        principalSchema: "chiller",
                        principalTable: "WorkOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                schema: "chiller",
                table: "ModelVersions",
                columns: new[] { "Id", "Active", "ManifestJson", "RegisteredAt" },
                values: new object[,]
                {
                    { "demo-v1", false, "{\"version\":\"demo-v1\",\"format\":\"demo\",\"runtimeVersion\":\"builtin\",\"artifact\":\"\",\"sha256\":\"\",\"features\":[{\"name\":\"chilledDeltaTC\",\"unit\":\"degC\",\"type\":\"float32\",\"offset\":0,\"scale\":1,\"encoding\":null}],\"missingValuePolicy\":\"reject\",\"historyRows\":1,\"sampleMinutes\":5,\"taskType\":\"Detection\",\"horizonMinutes\":null,\"inputName\":\"\",\"outputName\":\"\",\"outputSemantics\":\"score\",\"faultCode\":\"poor-cooling-performance\",\"alertThreshold\":0.6,\"goldenCases\":[]}", new DateTimeOffset(new DateTime(1970, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)) },
                    { "unavailable", false, "{}", new DateTimeOffset(new DateTime(1970, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)) }
                });

            migrationBuilder.InsertData(
                schema: "chiller",
                table: "SensorDefinitions",
                columns: new[] { "Name", "Unit" },
                values: new object[,]
                {
                    { "absorberC", "degC" },
                    { "actualCoolingCapacityTr", "TR" },
                    { "burnerFiringPct", "%" },
                    { "burnerStatus", "state" },
                    { "chilledDeltaTC", "degC" },
                    { "chilledInC", "degC" },
                    { "chilledOutC", "degC" },
                    { "chilledPressureBar", "bar" },
                    { "chilledSpeedHz", "Hz" },
                    { "chilledToLoadDropBar", "bar" },
                    { "coolingPressureBar", "bar" },
                    { "coolingSpeedHz", "Hz" },
                    { "exhaustGasC", "degC" },
                    { "fansSpeedHz", "Hz" },
                    { "gasFlowNm3PerHour", "Nm3/h" },
                    { "gasInletPressureKPa", "kPa" },
                    { "generatorHtgC", "degC" },
                    { "loadPressureBar", "bar" },
                    { "operatingLoadPct", "%" },
                    { "operatingStatus", "state" },
                    { "solutionC", "degC" },
                    { "thermalCop", "ratio" },
                    { "towerAfterC", "degC" },
                    { "towerBeforeC", "degC" },
                    { "vacuumPressureKPaAbs", "kPa abs" }
                });

            migrationBuilder.CreateIndex(
                name: "IX_Accounts_NormalizedUsername",
                schema: "chiller",
                table: "Accounts",
                column: "NormalizedUsername",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AlertHistory_ActorId",
                schema: "chiller",
                table: "AlertHistory",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_AlertHistory_AlertId",
                schema: "chiller",
                table: "AlertHistory",
                column: "AlertId");

            migrationBuilder.CreateIndex(
                name: "IX_Alerts_DeviceId",
                schema: "chiller",
                table: "Alerts",
                column: "DeviceId");

            migrationBuilder.CreateIndex(
                name: "IX_Alerts_LatestPredictionId",
                schema: "chiller",
                table: "Alerts",
                column: "LatestPredictionId");

            migrationBuilder.CreateIndex(
                name: "IX_Alerts_PredictionId",
                schema: "chiller",
                table: "Alerts",
                column: "PredictionId");

            migrationBuilder.CreateIndex(
                name: "IX_Alerts_Source_RunScope_DeviceId_FaultCode",
                schema: "chiller",
                table: "Alerts",
                columns: new[] { "Source", "RunScope", "DeviceId", "FaultCode" },
                unique: true,
                filter: "[State] < 2");

            migrationBuilder.CreateIndex(
                name: "IX_Alerts_Source_RunScope_OpenedAt",
                schema: "chiller",
                table: "Alerts",
                columns: new[] { "Source", "RunScope", "OpenedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditLogs_ActorId",
                schema: "chiller",
                table: "AuditLogs",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditLogs_At",
                schema: "chiller",
                table: "AuditLogs",
                column: "At");

            migrationBuilder.CreateIndex(
                name: "IX_AuthSessions_AccountId",
                schema: "chiller",
                table: "AuthSessions",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_AuthSessions_RefreshHash",
                schema: "chiller",
                table: "AuthSessions",
                column: "RefreshHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ChillerModels_Name_RatedCapacityTr",
                schema: "chiller",
                table: "ChillerModels",
                columns: new[] { "Name", "RatedCapacityTr" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Chillers_LocationId",
                schema: "chiller",
                table: "Chillers",
                column: "LocationId");

            migrationBuilder.CreateIndex(
                name: "IX_Chillers_ModelId",
                schema: "chiller",
                table: "Chillers",
                column: "ModelId");

            migrationBuilder.CreateIndex(
                name: "IX_DeviceGrants_DeviceId",
                schema: "chiller",
                table: "DeviceGrants",
                column: "DeviceId");

            migrationBuilder.CreateIndex(
                name: "IX_FaultEvents_DeviceId",
                schema: "chiller",
                table: "FaultEvents",
                column: "DeviceId");

            migrationBuilder.CreateIndex(
                name: "IX_FaultEvents_FaultCode",
                schema: "chiller",
                table: "FaultEvents",
                column: "FaultCode");

            migrationBuilder.CreateIndex(
                name: "IX_FaultEvents_Source_RunScope_DeviceId_ExternalId",
                schema: "chiller",
                table: "FaultEvents",
                columns: new[] { "Source", "RunScope", "DeviceId", "ExternalId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FaultEvents_Source_RunScope_StartedAt",
                schema: "chiller",
                table: "FaultEvents",
                columns: new[] { "Source", "RunScope", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_HistoricalDevices_DeviceId",
                schema: "chiller",
                table: "HistoricalDevices",
                column: "DeviceId");

            migrationBuilder.CreateIndex(
                name: "IX_Locations_Name",
                schema: "chiller",
                table: "Locations",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MaintenanceRecords_ActorId",
                schema: "chiller",
                table: "MaintenanceRecords",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_MaintenanceRecords_WorkOrderId",
                schema: "chiller",
                table: "MaintenanceRecords",
                column: "WorkOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_ModelVersions_Active",
                schema: "chiller",
                table: "ModelVersions",
                column: "Active",
                unique: true,
                filter: "[Active] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMessages_DeviceId",
                schema: "chiller",
                table: "OutboxMessages",
                column: "DeviceId");

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMessages_PublishedAt_Id",
                schema: "chiller",
                table: "OutboxMessages",
                columns: new[] { "PublishedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_PredictionJobs_ModelVersionId",
                schema: "chiller",
                table: "PredictionJobs",
                column: "ModelVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_PredictionJobs_ReadingId",
                schema: "chiller",
                table: "PredictionJobs",
                column: "ReadingId",
                unique: true,
                filter: "[OriginalIngestionJob] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_PredictionJobs_ReadingId_ModelVersionId",
                schema: "chiller",
                table: "PredictionJobs",
                columns: new[] { "ReadingId", "ModelVersionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PredictionJobs_State_AvailableAt",
                schema: "chiller",
                table: "PredictionJobs",
                columns: new[] { "State", "AvailableAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PredictionJobs_State_LeaseUntil",
                schema: "chiller",
                table: "PredictionJobs",
                columns: new[] { "State", "LeaseUntil" });

            migrationBuilder.CreateIndex(
                name: "IX_Predictions_DeviceId",
                schema: "chiller",
                table: "Predictions",
                column: "DeviceId");

            migrationBuilder.CreateIndex(
                name: "IX_Predictions_JobId",
                schema: "chiller",
                table: "Predictions",
                column: "JobId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Predictions_ModelVersionId",
                schema: "chiller",
                table: "Predictions",
                column: "ModelVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_Predictions_ReadingId",
                schema: "chiller",
                table: "Predictions",
                column: "ReadingId");

            migrationBuilder.CreateIndex(
                name: "IX_Predictions_Source_RunScope_DeviceId_AnchorAt_Id",
                schema: "chiller",
                table: "Predictions",
                columns: new[] { "Source", "RunScope", "DeviceId", "AnchorAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_SensorReadings_DeviceId",
                schema: "chiller",
                table: "SensorReadings",
                column: "DeviceId");

            migrationBuilder.CreateIndex(
                name: "IX_SensorReadings_Source_RunScope_DeviceId_ObservedAt",
                schema: "chiller",
                table: "SensorReadings",
                columns: new[] { "Source", "RunScope", "DeviceId", "ObservedAt" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SensorReadings_Source_RunScope_ObservedAt",
                schema: "chiller",
                table: "SensorReadings",
                columns: new[] { "Source", "RunScope", "ObservedAt" })
                .Annotation("SqlServer:Include", new[] { "DeviceId", "ActualCapacityTr", "ThermalCop", "ChilledDeltaTC", "QuarantineReason" });

            migrationBuilder.CreateIndex(
                name: "IX_SimulationRuns_OwnerId",
                schema: "chiller",
                table: "SimulationRuns",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_TrainingAnnotations_FaultEventId",
                schema: "chiller",
                table: "TrainingAnnotations",
                column: "FaultEventId");

            migrationBuilder.CreateIndex(
                name: "IX_WorkOrders_AlertId",
                schema: "chiller",
                table: "WorkOrders",
                column: "AlertId",
                unique: true,
                filter: "[AlertId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_WorkOrders_AssigneeId_Id",
                schema: "chiller",
                table: "WorkOrders",
                columns: new[] { "AssigneeId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkOrders_DeviceId",
                schema: "chiller",
                table: "WorkOrders",
                column: "DeviceId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AccountRoles",
                schema: "chiller");

            migrationBuilder.DropTable(
                name: "AlertHistory",
                schema: "chiller");

            migrationBuilder.DropTable(
                name: "AuditLogs",
                schema: "chiller");

            migrationBuilder.DropTable(
                name: "AuthSessions",
                schema: "chiller");

            migrationBuilder.DropTable(
                name: "DeviceGrants",
                schema: "chiller");

            migrationBuilder.DropTable(
                name: "HistoricalDevices",
                schema: "chiller");

            migrationBuilder.DropTable(
                name: "MaintenanceRecords",
                schema: "chiller");

            migrationBuilder.DropTable(
                name: "OutboxMessages",
                schema: "chiller");

            migrationBuilder.DropTable(
                name: "SensorDefinitions",
                schema: "chiller");

            migrationBuilder.DropTable(
                name: "SimulationRuns",
                schema: "chiller");

            migrationBuilder.DropTable(
                name: "TrainingAnnotations",
                schema: "chiller");

            migrationBuilder.DropTable(
                name: "WorkOrders",
                schema: "chiller");

            migrationBuilder.DropTable(
                name: "FaultEvents",
                schema: "chiller");

            migrationBuilder.DropTable(
                name: "Accounts",
                schema: "chiller");

            migrationBuilder.DropTable(
                name: "Alerts",
                schema: "chiller");

            migrationBuilder.DropTable(
                name: "FaultTypes",
                schema: "chiller");

            migrationBuilder.DropTable(
                name: "Predictions",
                schema: "chiller");

            migrationBuilder.DropTable(
                name: "PredictionJobs",
                schema: "chiller");

            migrationBuilder.DropTable(
                name: "ModelVersions",
                schema: "chiller");

            migrationBuilder.DropTable(
                name: "SensorReadings",
                schema: "chiller");

            migrationBuilder.DropTable(
                name: "Chillers",
                schema: "chiller");

            migrationBuilder.DropTable(
                name: "ChillerModels",
                schema: "chiller");

            migrationBuilder.DropTable(
                name: "Locations",
                schema: "chiller");
        }
    }
}
