using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using solvace.prform.application.UserIntegrations;
using solvace.prform.domain.Entities;
using solvace.prform.Sentry;

namespace solvace.prform.Execution;

/// <summary>
/// 0118: Sentry dos módulos revamp (back e apps Angular) com o token pessoal de quem pediu — só leitura. Na análise de bug
/// entra na consulta ao ambiente quando o módulo é revamp e o relato é de erro; no especialista, para "tem erro no Sentry?",
/// "desde quando?", "afeta outros clientes?". A issue usada vai para o card com prmake_link (kind other).
/// </summary>
[McpServerToolType]
public class SentryMcpTools(SentryService sentry)
{
    private const string NoIntegration =
        " Sem o Sentry de quem pediu: registre \"Sentry não consultado (sem integração)\" e siga com as outras fontes; para ligar, " +
        "Minhas integrações → Sentry (token pessoal com org:read, project:read, event:read).";

    [McpServerTool(Name = "prmake_sentry_issues", ReadOnly = true)]
    [Description("0118: busca issues no Sentry (modulos revamp: APIs, lambdas e apps Angular) com a integracao de quem pediu. Use quando o " +
                 "modulo do card e revamp e o relato e de erro (excecao, 500, tela que falha): ambiente do card, janela do relato (dia +-1, " +
                 "maximo 7 dias) e termos curtos do erro/tela/endpoint. Volta tabela curta (issue, titulo, onde, eventos, usuarios, 1a/ultima " +
                 "vez, link). Nada encontrado = 'Sentry sem ocorrencias no periodo' (nao amplie sem motivo). Depois: prmake_sentry_issue.")]
    public Task<string> Issues(
        [Description("Numero do card (registro da consulta)")] string card,
        [Description("Modulo: chave da Base Solvace ou repositorio (ex.: revamp-bos, revamp-ActionPlan, bos) — acha os projetos do Sentry pelo nome")] string? module = null,
        [Description("Projeto(s) do Sentry (slug, separados por virgula) — vence o modulo")] string? project = null,
        [Description("Ambiente do PRMake (dev, qa, sandboxefeso, sandboxrt, edge, demo, prod) ou environment do Sentry; vazio = todos")] string? environment = null,
        [Description("Filtro do Sentry (padrao is:unresolved). Ex.: \"Object reference\" url:*Audit* is:unresolved; level:error")] string? query = null,
        [Description("Inicio (ISO, UTC; padrao: 24 h antes do fim)")] string? from = null,
        [Description("Fim (ISO, UTC; padrao: agora)")] string? to = null,
        [Description("date (ultima vez, padrao) | freq | new | user")] string? sort = null,
        [Description("Maximo de issues (padrao da configuracao, ate 50)")] int? limit = null,
        CancellationToken ct = default) => Safe(() =>
        sentry.IssuesAsync(new SentryIssueQuery(module, project, environment, query, Date(from, "from"), Date(to, "to"), sort, limit), ct));

    [McpServerTool(Name = "prmake_sentry_issue", ReadOnly = true)]
    [Description("0118: detalhe de uma issue do Sentry (id, short id como BOS-API-1A ou o link) com a integracao de quem pediu: excecao e " +
                 "mensagem, frames do nosso codigo (arquivo:linha:funcao — confirme no codigo antes de citar), requisicao (sem querystring), " +
                 "tags que dizem onde/quem (environment, url, release, cliente/host com os valores mais comuns), breadcrumbs, contagens e " +
                 "1a/ultima vez. Logs antes do erro: breadcrumbs (ate 60) de um evento (eventId). Para citar na analise: link + desde quando + quantos/quais clientes; grave o link no card (prmake_link, kind other).")]
    public Task<string> Issue(
        [Description("Numero do card (registro da consulta)")] string card,
        [Description("Issue: id, short id (BOS-API-1A) ou link do Sentry")] string issue,
        [Description("So o evento/tags deste ambiente (opcional)")] string? environment = null,
        [Description("Evento especifico (eventID de prmake_sentry_events); vazio = o recomendado")] string? eventId = null,
        [Description("Quantos logs antes do erro (breadcrumbs: ILogger e chamadas HTTP) mostrar — padrao 15, ate 60 na investigacao")] int? breadcrumbs = null,
        CancellationToken ct = default) => Safe(() => sentry.IssueAsync(issue, environment, ct, eventId, breadcrumbs));

    [McpServerTool(Name = "prmake_sentry_events", ReadOnly = true)]
    [Description("0118: eventos de uma issue do Sentry (quando, ambiente, URL/transacao, release, usuario mascarado) — para 'afeta quais " +
                 "clientes/ambientes?', 'aconteceu depois do deploy?'. Filtro do Sentry em query (ex.: url:*cliente* release:x).")]
    public Task<string> Events(
        [Description("Numero do card (registro da consulta)")] string card,
        [Description("Issue: id, short id ou link")] string issue,
        [Description("Filtro do Sentry (opcional)")] string? query = null,
        [Description("Ambiente do PRMake ou environment do Sentry (opcional)")] string? environment = null,
        [Description("Inicio (ISO, UTC; opcional)")] string? from = null,
        [Description("Fim (ISO, UTC; opcional)")] string? to = null,
        [Description("Maximo de eventos (padrao da configuracao)")] int? limit = null,
        CancellationToken ct = default) => Safe(() =>
        sentry.EventsAsync(issue, query, environment, Date(from, "from"), Date(to, "to"), limit, ct));

    private static DateTimeOffset? Date(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return DateTimeOffset.TryParse(value.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d)
            ? d
            : throw new DomainException($"{name} inválido: use data ISO (ex.: 2026-12-03 ou 2026-12-03T14:00:00Z).");
    }

    private static async Task<string> Safe(Func<Task<string>> body)
    {
        try
        {
            return await body();
        }
        catch (PersonalIntegrationRequiredException e)
        {
            throw new McpException("Você ainda não ligou o Sentry no PRMake." + NoIntegration, e);
        }
        catch (Exception e) when (e is DomainException or InvalidOperationException or HttpRequestException)
        {
            throw new McpException(e.Message, e);
        }
    }
}
