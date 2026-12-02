using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace solvace.executionplans.infra.Migrations
{
    /// <summary>
    /// 0117 (card 79155): tratamento do card sem plano — registro <c>CardHandlings</c> (quem começou, publicar a situação,
    /// comentário da situação) e sugestão sem plano (<c>ExecutionSuggestions.PlanId</c> opcional). Down apaga as sugestões sem
    /// plano antes de voltar a coluna a obrigatória.
    /// </summary>
    public partial class CardHandling0117 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "PlanId",
                schema: "execution",
                table: "ExecutionSuggestions",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.CreateTable(
                name: "CardHandlings",
                schema: "execution",
                columns: table => new
                {
                    CardNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    StartedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    StartedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Origin = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Note = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    SituationAutoPost = table.Column<bool>(type: "boolean", nullable: true),
                    SituationCommentId = table.Column<int>(type: "integer", nullable: true),
                    SituationPostedText = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: true),
                    SituationPostedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SituationPostedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    SuggestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CardHandlings", x => x.CardNumber);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CardHandlings",
                schema: "execution");

            migrationBuilder.Sql("DELETE FROM execution.\"ExecutionSuggestions\" WHERE \"PlanId\" IS NULL;");

            migrationBuilder.AlterColumn<Guid>(
                name: "PlanId",
                schema: "execution",
                table: "ExecutionSuggestions",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
