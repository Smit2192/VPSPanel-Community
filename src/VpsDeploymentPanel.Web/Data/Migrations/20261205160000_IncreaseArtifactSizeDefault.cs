using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace VpsDeploymentPanel.Web.Data.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261205160000_IncreaseArtifactSizeDefault")]
public sealed class IncreaseArtifactSizeDefault : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
        "UPDATE [MonitoringConfigurations] SET [MaxArtifactMiB] = 2000 WHERE [MaxArtifactMiB] = 256;");

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        UPDATE [MonitoringConfigurations] SET [MaxArtifactMiB] = 256 WHERE [MaxArtifactMiB] = 2000;
        UPDATE [MonitoringConfigurations] SET [MaxArtifactMiB] = 512 WHERE [MaxArtifactMiB] > 512;
        """);
}
