using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace solvace.executionplans.infra.Migrations
{
    /// <inheritdoc />
    public partial class Mako0133 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "GitHubLogin",
                schema: "execution",
                table: "MakoProfiles",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Roles",
                schema: "execution",
                table: "MakoProfiles",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SweptAt",
                schema: "execution",
                table: "MakoProfiles",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "GitHubLogin",
                schema: "execution",
                table: "MakoProfiles");

            migrationBuilder.DropColumn(
                name: "Roles",
                schema: "execution",
                table: "MakoProfiles");

            migrationBuilder.DropColumn(
                name: "SweptAt",
                schema: "execution",
                table: "MakoProfiles");
        }
    }
}
