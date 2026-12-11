using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace solvace.prform.infra.Migrations
{
    /// <inheritdoc />
    public partial class ExternalUsage0135 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastInputAt",
                schema: "prform",
                table: "UsageSessions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ExternalUsage",
                schema: "prform",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Hour = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UserExternalId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Channel = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    KeyKind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Area = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Requests = table.Column<int>(type: "integer", nullable: false),
                    Errors = table.Column<int>(type: "integer", nullable: false),
                    TotalMs = table.Column<long>(type: "bigint", nullable: false),
                    FirstAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastPath = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    LastStatus = table.Column<int>(type: "integer", nullable: true),
                    LastUserAgent = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    LastIp = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExternalUsage", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ExternalUsage_Hour_UserExternalId_Channel_KeyKind_Area",
                schema: "prform",
                table: "ExternalUsage",
                columns: new[] { "Hour", "UserExternalId", "Channel", "KeyKind", "Area" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExternalUsage_LastAt",
                schema: "prform",
                table: "ExternalUsage",
                column: "LastAt");

            migrationBuilder.CreateIndex(
                name: "IX_ExternalUsage_UserExternalId_LastAt",
                schema: "prform",
                table: "ExternalUsage",
                columns: new[] { "UserExternalId", "LastAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ExternalUsage",
                schema: "prform");

            migrationBuilder.DropColumn(
                name: "LastInputAt",
                schema: "prform",
                table: "UsageSessions");
        }
    }
}
