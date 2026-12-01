using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace solvace.executionplans.infra.Migrations
{
    /// <inheritdoc />
    public partial class WorkItemRecurrence0114 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "RecurrenceAnchor",
                schema: "execution",
                table: "WorkItems",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RecurrenceDays",
                schema: "execution",
                table: "WorkItems",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "RecurrenceEndedAt",
                schema: "execution",
                table: "WorkItems",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RecurrenceEndedBy",
                schema: "execution",
                table: "WorkItems",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RecurrenceEvery",
                schema: "execution",
                table: "WorkItems",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "RecurrenceMaxRuns",
                schema: "execution",
                table: "WorkItems",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RecurrenceRunCount",
                schema: "execution",
                table: "WorkItems",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "RecurrenceUnit",
                schema: "execution",
                table: "WorkItems",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "RecurrenceUntil",
                schema: "execution",
                table: "WorkItems",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RunActor",
                schema: "execution",
                table: "WorkItems",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "RunScheduledFor",
                schema: "execution",
                table: "WorkItems",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "RunStartedAt",
                schema: "execution",
                table: "WorkItems",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RunTrigger",
                schema: "execution",
                table: "WorkItems",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "WorkItemRuns",
                schema: "execution",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    WorkItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Trigger = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ScheduledFor = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Actor = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Summary = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Tasks = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'[]'::jsonb")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkItemRuns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WorkItemRuns_WorkItems_WorkItemId",
                        column: x => x.WorkItemId,
                        principalSchema: "execution",
                        principalTable: "WorkItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WorkItemRuns_WorkItemId_Id",
                schema: "execution",
                table: "WorkItemRuns",
                columns: new[] { "WorkItemId", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WorkItemRuns",
                schema: "execution");

            migrationBuilder.DropColumn(
                name: "RecurrenceAnchor",
                schema: "execution",
                table: "WorkItems");

            migrationBuilder.DropColumn(
                name: "RecurrenceDays",
                schema: "execution",
                table: "WorkItems");

            migrationBuilder.DropColumn(
                name: "RecurrenceEndedAt",
                schema: "execution",
                table: "WorkItems");

            migrationBuilder.DropColumn(
                name: "RecurrenceEndedBy",
                schema: "execution",
                table: "WorkItems");

            migrationBuilder.DropColumn(
                name: "RecurrenceEvery",
                schema: "execution",
                table: "WorkItems");

            migrationBuilder.DropColumn(
                name: "RecurrenceMaxRuns",
                schema: "execution",
                table: "WorkItems");

            migrationBuilder.DropColumn(
                name: "RecurrenceRunCount",
                schema: "execution",
                table: "WorkItems");

            migrationBuilder.DropColumn(
                name: "RecurrenceUnit",
                schema: "execution",
                table: "WorkItems");

            migrationBuilder.DropColumn(
                name: "RecurrenceUntil",
                schema: "execution",
                table: "WorkItems");

            migrationBuilder.DropColumn(
                name: "RunActor",
                schema: "execution",
                table: "WorkItems");

            migrationBuilder.DropColumn(
                name: "RunScheduledFor",
                schema: "execution",
                table: "WorkItems");

            migrationBuilder.DropColumn(
                name: "RunStartedAt",
                schema: "execution",
                table: "WorkItems");

            migrationBuilder.DropColumn(
                name: "RunTrigger",
                schema: "execution",
                table: "WorkItems");
        }
    }
}
