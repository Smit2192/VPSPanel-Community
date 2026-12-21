using Microsoft.EntityFrameworkCore.Migrations;

namespace VpsDeploymentPanel.Web.Data.Migrations;

public partial class ArtifactLimitSetting : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.AddColumn<int>(
        name: "MaxArtifactMiB", table: "MonitoringConfigurations", type: "int", nullable: false, defaultValue: 256);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropColumn(
        name: "MaxArtifactMiB", table: "MonitoringConfigurations");
}
