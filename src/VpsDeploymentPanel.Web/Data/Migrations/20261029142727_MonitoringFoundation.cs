using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VpsDeploymentPanel.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class MonitoringFoundation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "MonitoringAlerts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AlertKey = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Category = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    Severity = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Summary = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    AcknowledgedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MonitoringAlerts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MonitoringAlerts_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MonitoringAuditLogs",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ActorUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Action = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    Details = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    OccurredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MonitoringAuditLogs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MonitoringConfigurations",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CollectionIntervalSeconds = table.Column<int>(type: "int", nullable: false),
                    HealthCheckIntervalSeconds = table.Column<int>(type: "int", nullable: false),
                    DashboardRefreshSeconds = table.Column<int>(type: "int", nullable: false),
                    HistoryRetentionDays = table.Column<int>(type: "int", nullable: false),
                    CpuWarningPercent = table.Column<int>(type: "int", nullable: false),
                    MemoryWarningPercent = table.Column<int>(type: "int", nullable: false),
                    DiskWarningPercent = table.Column<int>(type: "int", nullable: false),
                    DiskCriticalPercent = table.Column<int>(type: "int", nullable: false),
                    HealthFailureThreshold = table.Column<int>(type: "int", nullable: false),
                    LastSystemCollectionAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastHealthCheckAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastCollectorError = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MonitoringConfigurations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ProjectHealthChecks",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ComponentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CheckedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    HttpStatusCode = table.Column<int>(type: "int", nullable: true),
                    ResponseTimeMilliseconds = table.Column<int>(type: "int", nullable: true),
                    HealthCheckUrl = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true),
                    SafeError = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectHealthChecks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProjectHealthChecks_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProjectMetricSnapshots",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ComponentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CollectedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CpuUsagePercent = table.Column<double>(type: "float", nullable: true),
                    MemoryUsedBytes = table.Column<long>(type: "bigint", nullable: true),
                    ProcessId = table.Column<int>(type: "int", nullable: true),
                    RestartCount = table.Column<int>(type: "int", nullable: true),
                    MeasurementStatus = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectMetricSnapshots", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProjectMetricSnapshots_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProjectServiceStatuses",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ComponentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ServiceName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    ProcessId = table.Column<int>(type: "int", nullable: true),
                    RestartCount = table.Column<int>(type: "int", nullable: true),
                    CheckedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    SafeDetails = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectServiceStatuses", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProjectServiceStatuses_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SystemMetricSnapshots",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CollectedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CpuUsagePercent = table.Column<double>(type: "float", nullable: true),
                    MemoryUsedBytes = table.Column<long>(type: "bigint", nullable: true),
                    MemoryTotalBytes = table.Column<long>(type: "bigint", nullable: true),
                    DiskUsedBytes = table.Column<long>(type: "bigint", nullable: true),
                    DiskAvailableBytes = table.Column<long>(type: "bigint", nullable: true),
                    DiskTotalBytes = table.Column<long>(type: "bigint", nullable: true),
                    DiskUsagePercent = table.Column<double>(type: "float", nullable: true),
                    DiskReadBytesPerSecond = table.Column<double>(type: "float", nullable: true),
                    DiskWriteBytesPerSecond = table.Column<double>(type: "float", nullable: true),
                    DiskUtilizationPercent = table.Column<double>(type: "float", nullable: true),
                    NetworkReceiveBytesPerSecond = table.Column<double>(type: "float", nullable: true),
                    NetworkSendBytesPerSecond = table.Column<double>(type: "float", nullable: true),
                    UptimeSeconds = table.Column<long>(type: "bigint", nullable: true),
                    LoadAverage1 = table.Column<double>(type: "float", nullable: true),
                    LoadAverage5 = table.Column<double>(type: "float", nullable: true),
                    LoadAverage15 = table.Column<double>(type: "float", nullable: true),
                    CollectionError = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SystemMetricSnapshots", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MonitoringAlertEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    AlertId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EventType = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Details = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    OccurredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MonitoringAlertEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MonitoringAlertEvents_MonitoringAlerts_AlertId",
                        column: x => x.AlertId,
                        principalTable: "MonitoringAlerts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MonitoringAlertEvents_AlertId_OccurredAt",
                table: "MonitoringAlertEvents",
                columns: new[] { "AlertId", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_MonitoringAlerts_AlertKey_Status",
                table: "MonitoringAlerts",
                columns: new[] { "AlertKey", "Status" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MonitoringAlerts_ProjectId",
                table: "MonitoringAlerts",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_MonitoringAuditLogs_OccurredAt",
                table: "MonitoringAuditLogs",
                column: "OccurredAt");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectHealthChecks_ProjectId_CheckedAt",
                table: "ProjectHealthChecks",
                columns: new[] { "ProjectId", "CheckedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ProjectMetricSnapshots_ProjectId_CollectedAt",
                table: "ProjectMetricSnapshots",
                columns: new[] { "ProjectId", "CollectedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ProjectServiceStatuses_ProjectId_CheckedAt",
                table: "ProjectServiceStatuses",
                columns: new[] { "ProjectId", "CheckedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_SystemMetricSnapshots_CollectedAt",
                table: "SystemMetricSnapshots",
                column: "CollectedAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MonitoringAlertEvents");

            migrationBuilder.DropTable(
                name: "MonitoringAuditLogs");

            migrationBuilder.DropTable(
                name: "MonitoringConfigurations");

            migrationBuilder.DropTable(
                name: "ProjectHealthChecks");

            migrationBuilder.DropTable(
                name: "ProjectMetricSnapshots");

            migrationBuilder.DropTable(
                name: "ProjectServiceStatuses");

            migrationBuilder.DropTable(
                name: "SystemMetricSnapshots");

            migrationBuilder.DropTable(
                name: "MonitoringAlerts");
        }
    }
}
