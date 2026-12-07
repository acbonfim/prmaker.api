using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace solvace.executionplans.infra.Migrations
{
    /// <summary>
    /// Card 79738: etapa agendada (pausada até o horário) que ficou "em espera" — o tique só solta a pendente e a tela
    /// mostrava "aguardando" em vez do relógio. Volta a pendente (o horário continua); o item espelho que só esperava por
    /// ela também.
    /// </summary>
    public partial class ScheduledNeverWaiting79738 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE execution."ExecutionSteps"
                   SET "Status" = 'pending', "WaitingOn" = NULL, "UpdatedAt" = now()
                 WHERE "Held" AND "ScheduledAt" IS NOT NULL AND "Status" = 'waiting';

                WITH fixed AS (
                    UPDATE execution."WorkItemTasks"
                       SET "Status" = 'pending', "UpdatedAt" = now()
                     WHERE "Held" AND "ScheduledAt" IS NOT NULL AND "Status" = 'waiting'
                    RETURNING "WorkItemId"
                )
                UPDATE execution."WorkItems" i
                   SET "Status" = 'pending', "UpdatedAt" = now()
                 WHERE i."Id" IN (SELECT "WorkItemId" FROM fixed)
                   AND i."Status" = 'waiting'
                   AND NOT EXISTS (SELECT 1 FROM execution."WorkItemTasks" t
                                    WHERE t."WorkItemId" = i."Id" AND t."Status" IN ('waiting', 'running')
                                      AND NOT (t."Held" AND t."ScheduledAt" IS NOT NULL));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Correção de dados: não há como (nem por que) voltar.
        }
    }
}
