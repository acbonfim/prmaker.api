using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace cime.auth.api.Migrations
{
    /// <inheritdoc />
    public partial class ClaudeOAuth0131 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ClaimsJson",
                schema: "auth",
                table: "AccessKeys",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ClientId",
                schema: "auth",
                table: "AccessKeys",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RefreshGeneration",
                schema: "auth",
                table: "AccessKeys",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "RefreshedAt",
                schema: "auth",
                table: "AccessKeys",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ClaimsJson",
                schema: "auth",
                table: "AccessKeys");

            migrationBuilder.DropColumn(
                name: "ClientId",
                schema: "auth",
                table: "AccessKeys");

            migrationBuilder.DropColumn(
                name: "RefreshGeneration",
                schema: "auth",
                table: "AccessKeys");

            migrationBuilder.DropColumn(
                name: "RefreshedAt",
                schema: "auth",
                table: "AccessKeys");
        }
    }
}
