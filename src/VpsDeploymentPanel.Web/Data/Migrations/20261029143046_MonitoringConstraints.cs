using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VpsDeploymentPanel.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class MonitoringConstraints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_MonitoringAlerts_AlertKey_Status",
                table: "MonitoringAlerts");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectServiceStatuses_ComponentId",
                table: "ProjectServiceStatuses",
                column: "ComponentId");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectMetricSnapshots_ComponentId",
                table: "ProjectMetricSnapshots",
                column: "ComponentId");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectHealthChecks_ComponentId",
                table: "ProjectHealthChecks",
                column: "ComponentId");

            migrationBuilder.CreateIndex(
                name: "IX_MonitoringAuditLogs_ProjectId",
                table: "MonitoringAuditLogs",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_MonitoringAlerts_AlertKey",
                table: "MonitoringAlerts",
                column: "AlertKey",
                unique: true,
                filter: "[Status] = N'Active'");

            migrationBuilder.AddForeignKey(
                name: "FK_MonitoringAuditLogs_Projects_ProjectId",
                table: "MonitoringAuditLogs",
                column: "ProjectId",
                principalTable: "Projects",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_ProjectHealthChecks_Components_ComponentId",
                table: "ProjectHealthChecks",
                column: "ComponentId",
                principalTable: "Components",
                principalColumn: "Id",
                onDelete: ReferentialAction.NoAction);

            migrationBuilder.AddForeignKey(
                name: "FK_ProjectMetricSnapshots_Components_ComponentId",
                table: "ProjectMetricSnapshots",
                column: "ComponentId",
                principalTable: "Components",
                principalColumn: "Id",
                onDelete: ReferentialAction.NoAction);

            migrationBuilder.AddForeignKey(
                name: "FK_ProjectServiceStatuses_Components_ComponentId",
                table: "ProjectServiceStatuses",
                column: "ComponentId",
                principalTable: "Components",
                principalColumn: "Id",
                onDelete: ReferentialAction.NoAction);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_MonitoringAuditLogs_Projects_ProjectId",
                table: "MonitoringAuditLogs");

            migrationBuilder.DropForeignKey(
                name: "FK_ProjectHealthChecks_Components_ComponentId",
                table: "ProjectHealthChecks");

            migrationBuilder.DropForeignKey(
                name: "FK_ProjectMetricSnapshots_Components_ComponentId",
                table: "ProjectMetricSnapshots");

            migrationBuilder.DropForeignKey(
                name: "FK_ProjectServiceStatuses_Components_ComponentId",
                table: "ProjectServiceStatuses");

            migrationBuilder.DropIndex(
                name: "IX_ProjectServiceStatuses_ComponentId",
                table: "ProjectServiceStatuses");

            migrationBuilder.DropIndex(
                name: "IX_ProjectMetricSnapshots_ComponentId",
                table: "ProjectMetricSnapshots");

            migrationBuilder.DropIndex(
                name: "IX_ProjectHealthChecks_ComponentId",
                table: "ProjectHealthChecks");

            migrationBuilder.DropIndex(
                name: "IX_MonitoringAuditLogs_ProjectId",
                table: "MonitoringAuditLogs");

            migrationBuilder.DropIndex(
                name: "IX_MonitoringAlerts_AlertKey",
                table: "MonitoringAlerts");

            migrationBuilder.CreateIndex(
                name: "IX_MonitoringAlerts_AlertKey_Status",
                table: "MonitoringAlerts",
                columns: new[] { "AlertKey", "Status" },
                unique: true);
        }
    }
}
