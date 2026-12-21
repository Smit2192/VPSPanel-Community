using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VpsDeploymentPanel.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class ComponentRepositories : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ComponentId",
                table: "DeploymentReleases",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Branch",
                table: "Components",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RepositoryUrl",
                table: "Components",
                type: "nvarchar(2048)",
                maxLength: 2048,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ComponentId",
                table: "DeploymentReleases");

            migrationBuilder.DropColumn(
                name: "Branch",
                table: "Components");

            migrationBuilder.DropColumn(
                name: "RepositoryUrl",
                table: "Components");
        }
    }
}
