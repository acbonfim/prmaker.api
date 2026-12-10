using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace solvace.executionplans.infra.Migrations
{
    /// <inheritdoc />
    public partial class EvidenceReader0128 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ReadingOfId",
                schema: "execution",
                table: "ExecutionArtifacts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "RemoteSize",
                schema: "execution",
                table: "ExecutionArtifacts",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExecutionArtifacts_ReadingOfId",
                schema: "execution",
                table: "ExecutionArtifacts",
                column: "ReadingOfId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ExecutionArtifacts_ReadingOfId",
                schema: "execution",
                table: "ExecutionArtifacts");

            migrationBuilder.DropColumn(
                name: "ReadingOfId",
                schema: "execution",
                table: "ExecutionArtifacts");

            migrationBuilder.DropColumn(
                name: "RemoteSize",
                schema: "execution",
                table: "ExecutionArtifacts");
        }
    }
}
