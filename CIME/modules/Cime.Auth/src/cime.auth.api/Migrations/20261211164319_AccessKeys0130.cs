using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace cime.auth.api.Migrations
{
    /// <inheritdoc />
    public partial class AccessKeys0130 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Attempts",
                schema: "auth",
                table: "UserForgetCodes",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "AccessKeys",
                schema: "auth",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    UserExternalId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Scopes = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedIp = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    LastUsedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastUsedIp = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    LastUsedOrigin = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    RevokedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RevokedBy = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    RevokeReason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    WorkerId = table.Column<Guid>(type: "uuid", nullable: true),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: true),
                    Machine = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccessKeys", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "LegacyKeyUsages",
                schema: "auth",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TokenHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Origin = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    UserName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    UserExternalId = table.Column<Guid>(type: "uuid", nullable: true),
                    FirstSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Count = table.Column<long>(type: "bigint", nullable: false),
                    LastIp = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    UserAgent = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LegacyKeyUsages", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SecuritySettings",
                schema: "auth",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    LegacyKeysUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SessionKeyHours = table.Column<int>(type: "integer", nullable: false),
                    PersonalKeyDefaultDays = table.Column<int>(type: "integer", nullable: false),
                    PersonalKeyMaxDays = table.Column<int>(type: "integer", nullable: false),
                    ExecutorKeyDays = table.Column<int>(type: "integer", nullable: false),
                    JobKeyMaxHours = table.Column<int>(type: "integer", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SecuritySettings", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AccessKeys_ExpiresAt",
                schema: "auth",
                table: "AccessKeys",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_AccessKeys_RequestId",
                schema: "auth",
                table: "AccessKeys",
                column: "RequestId");

            migrationBuilder.CreateIndex(
                name: "IX_AccessKeys_UserId_Kind",
                schema: "auth",
                table: "AccessKeys",
                columns: new[] { "UserId", "Kind" });

            migrationBuilder.CreateIndex(
                name: "IX_AccessKeys_WorkerId",
                schema: "auth",
                table: "AccessKeys",
                column: "WorkerId");

            migrationBuilder.CreateIndex(
                name: "IX_LegacyKeyUsages_LastSeenAt",
                schema: "auth",
                table: "LegacyKeyUsages",
                column: "LastSeenAt");

            migrationBuilder.CreateIndex(
                name: "IX_LegacyKeyUsages_TokenHash_Origin",
                schema: "auth",
                table: "LegacyKeyUsages",
                columns: new[] { "TokenHash", "Origin" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AccessKeys",
                schema: "auth");

            migrationBuilder.DropTable(
                name: "LegacyKeyUsages",
                schema: "auth");

            migrationBuilder.DropTable(
                name: "SecuritySettings",
                schema: "auth");

            migrationBuilder.DropColumn(
                name: "Attempts",
                schema: "auth",
                table: "UserForgetCodes");
        }
    }
}
