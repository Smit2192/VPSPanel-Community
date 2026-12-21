using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VpsDeploymentPanel.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class ProjectIdentityAndDomains : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RuntimeKey",
                table: "Projects",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RedirectHttpToHttps",
                table: "ProjectDomains",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "RedirectToPrimary",
                table: "ProjectDomains",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "SslEnabled",
                table: "ProjectDomains",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.Sql("UPDATE [Projects] SET [RuntimeKey] = [Key]");
            migrationBuilder.Sql("UPDATE d SET d.[SslEnabled] = p.[SslEnabled], d.[RedirectHttpToHttps] = 1 FROM [ProjectDomains] d INNER JOIN [Projects] p ON p.[Id] = d.[ProjectId]");
            migrationBuilder.Sql("UPDATE d SET d.[IsPrimary] = CASE WHEN d.[HostName] = p.[Domain] THEN 1 ELSE 0 END FROM [ProjectDomains] d INNER JOIN [Projects] p ON p.[Id] = d.[ProjectId]");
            migrationBuilder.Sql("INSERT INTO [ProjectDomains] ([Id], [ProjectId], [HostName], [IsPrimary], [SslEnabled], [RedirectToPrimary], [RedirectHttpToHttps]) SELECT NEWID(), p.[Id], p.[Domain], 1, p.[SslEnabled], 0, 1 FROM [Projects] p WHERE NOT EXISTS (SELECT 1 FROM [ProjectDomains] d WHERE d.[HostName] = p.[Domain])");
            migrationBuilder.Sql("INSERT INTO [ProjectDomains] ([Id], [ProjectId], [HostName], [IsPrimary], [SslEnabled], [RedirectToPrimary], [RedirectHttpToHttps]) SELECT NEWID(), p.[Id], p.[ApiSubdomain], 0, p.[SslEnabled], 0, 1 FROM [Projects] p WHERE p.[ApiSubdomain] IS NOT NULL AND NOT EXISTS (SELECT 1 FROM [ProjectDomains] d WHERE d.[HostName] = p.[ApiSubdomain])");

            migrationBuilder.CreateIndex(
                name: "IX_Projects_RuntimeKey",
                table: "Projects",
                column: "RuntimeKey",
                unique: true,
                filter: "[RuntimeKey] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Projects_RuntimeKey",
                table: "Projects");

            migrationBuilder.DropColumn(
                name: "RuntimeKey",
                table: "Projects");

            migrationBuilder.DropColumn(
                name: "RedirectHttpToHttps",
                table: "ProjectDomains");

            migrationBuilder.DropColumn(
                name: "RedirectToPrimary",
                table: "ProjectDomains");

            migrationBuilder.DropColumn(
                name: "SslEnabled",
                table: "ProjectDomains");
        }
    }
}
