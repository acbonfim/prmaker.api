using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace solvace.executionplans.infra.Migrations
{
    /// <inheritdoc />
    public partial class WorkerVpn0121 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "WorkerVpns",
                schema: "execution",
                columns: table => new
                {
                    WorkerId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Configured = table.Column<bool>(type: "boolean", nullable: false),
                    State = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Via = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    ViaName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Profile = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Message = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ConnectedSince = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReportedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CommandId = table.Column<Guid>(type: "uuid", nullable: true),
                    CommandAction = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    CommandCode = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: true),
                    CommandRequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CommandRequestedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CommandClaimedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkerVpns", x => x.WorkerId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WorkerVpns_OwnerUserId",
                schema: "execution",
                table: "WorkerVpns",
                column: "OwnerUserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WorkerVpns",
                schema: "execution");
        }
    }
}
