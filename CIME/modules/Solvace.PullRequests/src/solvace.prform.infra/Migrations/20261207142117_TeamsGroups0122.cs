using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace solvace.prform.infra.Migrations
{
    /// <summary>0122: grupos do Teams, modelos de mensagem e histórico dos envios (+ sugestões, em TeamsGroups0122.Seed.cs).</summary>
    public partial class TeamsGroups0122 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TeamsGroups",
                schema: "prform",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    WebhookUrl = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    Suggested = table.Column<bool>(type: "boolean", nullable: false),
                    DefaultTemplateId = table.Column<int>(type: "integer", nullable: true),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastSentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastError = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TeamsGroups", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TeamsMessageLogs",
                schema: "prform",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    GroupId = table.Column<int>(type: "integer", nullable: true),
                    GroupName = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    TemplateKey = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    TemplateName = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    Title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    CardNumber = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    ItemNumber = table.Column<long>(type: "bigint", nullable: true),
                    TaskNumber = table.Column<long>(type: "bigint", nullable: true),
                    SentById = table.Column<Guid>(type: "uuid", nullable: true),
                    SentByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    SentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Success = table.Column<bool>(type: "boolean", nullable: false),
                    Error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TeamsMessageLogs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TeamsMessageTemplates",
                schema: "prform",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Body = table.Column<string>(type: "character varying(6000)", maxLength: 6000, nullable: false),
                    ButtonText = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    ButtonUrl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    TitleColor = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    Suggested = table.Column<bool>(type: "boolean", nullable: false),
                    GroupIds = table.Column<List<int>>(type: "integer[]", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TeamsMessageTemplates", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TeamsGroups_IsDeleted",
                schema: "prform",
                table: "TeamsGroups",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_TeamsMessageLogs_CardNumber_SentAt",
                schema: "prform",
                table: "TeamsMessageLogs",
                columns: new[] { "CardNumber", "SentAt" });

            migrationBuilder.CreateIndex(
                name: "IX_TeamsMessageLogs_GroupId_SentAt",
                schema: "prform",
                table: "TeamsMessageLogs",
                columns: new[] { "GroupId", "SentAt" });

            // Sugestões: grupos, modelos, envio automático, tipo de sub-tarefa e Ferramentas (ver TeamsGroups0122.Seed.cs).
            migrationBuilder.Sql(SeedSql());
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(UnseedSql());

            migrationBuilder.DropTable(
                name: "TeamsGroups",
                schema: "prform");

            migrationBuilder.DropTable(
                name: "TeamsMessageLogs",
                schema: "prform");

            migrationBuilder.DropTable(
                name: "TeamsMessageTemplates",
                schema: "prform");
        }
    }
}
