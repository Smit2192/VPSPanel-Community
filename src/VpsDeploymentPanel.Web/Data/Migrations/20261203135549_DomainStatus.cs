using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VpsDeploymentPanel.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class DomainStatus : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "HealthStatus",
                table: "ProjectDomains",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "Unchecked");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastHealthCheckAt",
                table: "ProjectDomains",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LastHttpStatusCode",
                table: "ProjectDomains",
                type: "int",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "HealthStatus",
                table: "ProjectDomains");

            migrationBuilder.DropColumn(
                name: "LastHealthCheckAt",
                table: "ProjectDomains");

            migrationBuilder.DropColumn(
                name: "LastHttpStatusCode",
                table: "ProjectDomains");
        }
    }
}
