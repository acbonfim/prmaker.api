using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace solvace.executionplans.infra.Migrations
{
    /// <inheritdoc />
    public partial class WorkerCredentialGrace0130 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "PreviousCredentialId",
                schema: "execution",
                table: "ExecutionWorkers",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PreviousCredentialUntil",
                schema: "execution",
                table: "ExecutionWorkers",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PreviousCredentialId",
                schema: "execution",
                table: "ExecutionWorkers");

            migrationBuilder.DropColumn(
                name: "PreviousCredentialUntil",
                schema: "execution",
                table: "ExecutionWorkers");
        }
    }
}
