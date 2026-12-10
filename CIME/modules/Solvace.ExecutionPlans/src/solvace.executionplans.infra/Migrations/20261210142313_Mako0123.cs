using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace solvace.executionplans.infra.Migrations
{
    /// <inheritdoc />
    public partial class Mako0123 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Route",
                schema: "execution",
                table: "ExecutionRequests",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "MakoConnectors",
                schema: "execution",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastUsedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MakoConnectors", x => new { x.UserId, x.Key });
                });

            migrationBuilder.CreateTable(
                name: "MakoDevicePermissions",
                schema: "execution",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Device = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Scope = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Label = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Permissions = table.Column<string>(type: "jsonb", nullable: false),
                    SeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MakoDevicePermissions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MakoFeedItems",
                schema: "execution",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Icon = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Body = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Card = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Link = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Widget = table.Column<string>(type: "jsonb", nullable: true),
                    Liked = table.Column<bool>(type: "boolean", nullable: false),
                    ReadAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Action = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    TaskId = table.Column<Guid>(type: "uuid", nullable: true),
                    RunId = table.Column<long>(type: "bigint", nullable: true),
                    Signature = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Priority = table.Column<int>(type: "integer", nullable: false),
                    BumpedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Bumps = table.Column<int>(type: "integer", nullable: false),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DismissedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MakoFeedItems", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MakoMemories",
                schema: "execution",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Pinned = table.Column<bool>(type: "boolean", nullable: false),
                    Source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MakoMemories", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MakoProfiles",
                schema: "execution",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    IntroducedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FeedSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CardsDigestAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MakoProfiles", x => x.UserId);
                });

            migrationBuilder.CreateTable(
                name: "MakoTaskRuns",
                schema: "execution",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TaskId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    TaskTitle = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Trigger = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Summary = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Findings = table.Column<int>(type: "integer", nullable: false),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: true),
                    Model = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    CostUsd = table.Column<decimal>(type: "numeric(12,6)", precision: 12, scale: 6, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MakoTaskRuns", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MakoTasks",
                schema: "execution",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Instruction = table.Column<string>(type: "text", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Every = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Time = table.Column<string>(type: "character varying(5)", maxLength: 5, nullable: true),
                    Weekdays = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Hours = table.Column<int>(type: "integer", nullable: true),
                    Level = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    SkipNext = table.Column<bool>(type: "boolean", nullable: false),
                    NextRunAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastRunAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    RunCount = table.Column<int>(type: "integer", nullable: false),
                    TemplateKey = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    Seen = table.Column<string>(type: "text", nullable: true),
                    ActiveRequestId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MakoTasks", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MakoDevicePermissions_UserId_Device",
                schema: "execution",
                table: "MakoDevicePermissions",
                columns: new[] { "UserId", "Device" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MakoFeedItems_TaskId",
                schema: "execution",
                table: "MakoFeedItems",
                column: "TaskId");

            migrationBuilder.CreateIndex(
                name: "IX_MakoFeedItems_UserId_BumpedAt",
                schema: "execution",
                table: "MakoFeedItems",
                columns: new[] { "UserId", "BumpedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_MakoFeedItems_UserId_Signature",
                schema: "execution",
                table: "MakoFeedItems",
                columns: new[] { "UserId", "Signature" });

            migrationBuilder.CreateIndex(
                name: "IX_MakoMemories_UserId_UpdatedAt",
                schema: "execution",
                table: "MakoMemories",
                columns: new[] { "UserId", "UpdatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_MakoTaskRuns_RequestId",
                schema: "execution",
                table: "MakoTaskRuns",
                column: "RequestId");

            migrationBuilder.CreateIndex(
                name: "IX_MakoTaskRuns_TaskId",
                schema: "execution",
                table: "MakoTaskRuns",
                column: "TaskId");

            migrationBuilder.CreateIndex(
                name: "IX_MakoTaskRuns_UserId_Id",
                schema: "execution",
                table: "MakoTaskRuns",
                columns: new[] { "UserId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_MakoTasks_Enabled_NextRunAt",
                schema: "execution",
                table: "MakoTasks",
                columns: new[] { "Enabled", "NextRunAt" });

            migrationBuilder.CreateIndex(
                name: "IX_MakoTasks_UserId",
                schema: "execution",
                table: "MakoTasks",
                column: "UserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MakoConnectors",
                schema: "execution");

            migrationBuilder.DropTable(
                name: "MakoDevicePermissions",
                schema: "execution");

            migrationBuilder.DropTable(
                name: "MakoFeedItems",
                schema: "execution");

            migrationBuilder.DropTable(
                name: "MakoMemories",
                schema: "execution");

            migrationBuilder.DropTable(
                name: "MakoProfiles",
                schema: "execution");

            migrationBuilder.DropTable(
                name: "MakoTaskRuns",
                schema: "execution");

            migrationBuilder.DropTable(
                name: "MakoTasks",
                schema: "execution");

            migrationBuilder.DropColumn(
                name: "Route",
                schema: "execution",
                table: "ExecutionRequests");
        }
    }
}
