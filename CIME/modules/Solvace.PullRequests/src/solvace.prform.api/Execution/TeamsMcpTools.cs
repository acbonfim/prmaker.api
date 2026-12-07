using System.ComponentModel;
using System.Security.Claims;
using System.Text;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using solvace.prform.Teams;
using DomainException = solvace.prform.domain.Entities.DomainException;

namespace solvace.prform.Execution;

/// <summary>
/// 0122: grupos do Teams pelo MCP — os especialistas (caso e gestão) e as skills leem os grupos disponíveis (ativos e com a
/// URL do Workflow) e os modelos, e enviam uma mensagem na hora a pedido da pessoa. Agendar/repetir = item de trabalho com a
/// sub-tarefa <c>teams-message</c> (o servidor envia sozinho quando chega a vez).
/// </summary>
[McpServerToolType]
public class TeamsMcpTools(IHttpContextAccessor http, SpecialistActions specialist)
{
    private TeamsGroupService Teams => http.HttpContext?.RequestServices.GetRequiredService<TeamsGroupService>()
                                       ?? throw new McpException("Grupos do Teams indisponíveis neste servidor.");

    [McpServerTool(Name = "prmake_teams_groups", ReadOnly = true)]
    [Description("0122: grupos do Teams DISPONIVEIS (ativos e com a URL do Workflow; cadastro em Grupos do Teams) e os modelos de mensagem " +
                 "(key, nome, grupos ligados, variaveis). Antes de mandar/agendar mensagem no Teams: leia aqui e PERGUNTE para qual grupo " +
                 "com escolha clicavel (prmake_case_reply choice mode 'select' ou 'single', uma opcao por grupo — id = id do grupo, label = " +
                 "nome, detail = descricao — com recommended no mais provavel pelo assunto). Nunca invente grupo; sem grupo disponivel, diga " +
                 "que e preciso cadastrar/ativar em Grupos do Teams.")]
    public Task<string> Groups(CancellationToken ct = default) => Safe(async () =>
    {
        var actor = Actor();
        var groups = await Teams.ListGroupsAsync(false, actor, ct);
        var templates = await Teams.ListTemplatesAsync(false, null, actor, ct);
        var sb = new StringBuilder();
        sb.AppendLine($"## Grupos do Teams disponiveis ({groups.Count})");
        if (groups.Count == 0)
            sb.AppendLine("Nenhum grupo ativo e com a URL do Workflow. Peca para a pessoa cadastrar/ativar em Grupos do Teams (menu lateral).");
        foreach (var g in groups)
            sb.AppendLine($"- id **{g.Id}** · {g.Name}" + (string.IsNullOrWhiteSpace(g.Description) ? string.Empty : $" — {g.Description}") +
                          (g.DefaultTemplateName is { } t ? $" · modelo padrao: {t} (id {g.DefaultTemplateId})" : string.Empty) +
                          (g.ApprovalDefault ? " · recebe o pedido de aprovacao automatico dos PRs" : string.Empty));
        sb.AppendLine();
        sb.AppendLine($"## Modelos de mensagem ({templates.Count})");
        sb.AppendLine("template = key. Vazio = sem modelo (titulo + mensagem livres). 'pr-approval' = pedido de aprovacao de PR (so com PR aberto; use o botao/sub-tarefa automatica).");
        foreach (var t in templates)
        {
            var linked = t.GroupIds.Count == 0 ? "todos os grupos" : string.Join(", ", t.GroupIds.Select(id => groups.FirstOrDefault(g => g.Id == id)?.Name ?? $"#{id}"));
            sb.AppendLine($"- key **{t.Key}** · {t.Name} ({linked})" + (string.IsNullOrWhiteSpace(t.Description) ? string.Empty : $" — {t.Description}"));
            if (!t.System)
                sb.AppendLine($"  titulo: `{t.Title}` · texto: `{OneLine(t.Body)}`");
        }
        sb.AppendLine();
        sb.AppendLine("Variaveis: " + string.Join(", ", TeamsGroupService.Variables().Select(v => $"{{{v.Key}}} ({v.Description})")) + ".");
        sb.AppendLine("Enviar agora: prmake_teams_send (mostre a previa e confirme com a pessoa antes). Agendar ou repetir: item de trabalho com a " +
                      "sub-tarefa kind 'teams-message' params {group: id, groupName, template: key ou vazio, title, message} " +
                      "(prmake_work_item_create com scheduledAt/recurrence, ou prmake_tool_run key 'mensagem-teams' / 'mensagem-teams-epico').");
        return sb.ToString();
    });

    [McpServerTool(Name = "prmake_teams_send")]
    [Description("0122: ENVIA AGORA uma mensagem num grupo do Teams (como quem pediu). So depois de a pessoa escolher o grupo (escolha clicavel " +
                 "com os grupos de prmake_teams_groups) e confirmar o texto. group = id (ou nome exato) de um grupo disponivel; template = key " +
                 "do modelo (vazio = sem modelo: title + message); message entra em {message} do modelo. Para depois ou repetir, crie item " +
                 "de trabalho com a sub-tarefa teams-message (agendado/recorrente) — nao use esta ferramenta.")]
    public Task<string> Send(
        [Description("Numero do card ou a chave do epico (E<n>) — vai na variavel {card} e no historico")] string card,
        [Description("Id do grupo do Teams (ou o nome exato)")] string group,
        [Description("Texto da mensagem (markdown simples)")] string? message = null,
        [Description("Titulo (sem modelo) ou a variavel {title} do modelo")] string? title = null,
        [Description("Key do modelo (id) — vazio = sem modelo")] string? template = null,
        [Description("Link do botao (sem modelo; padrao: nenhum)")] string? link = null,
        CancellationToken ct = default) => Safe(async () =>
    {
        var c = (card ?? string.Empty).Trim().TrimStart('#');
        if (c.Length == 0) throw new McpException("Informe o card.");
        var actor = Actor();
        var groups = await Teams.ListGroupsAsync(false, actor, ct);
        var g = int.TryParse(group?.Trim(), out var id)
            ? groups.FirstOrDefault(x => x.Id == id)
            : groups.FirstOrDefault(x => string.Equals(x.Name, group?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (g is null)
            throw new McpException($"Grupo '{group}' nao esta disponivel. Disponiveis: " +
                                   (groups.Count == 0 ? "nenhum (cadastre/ative em Grupos do Teams)." : string.Join("; ", groups.Select(x => $"{x.Id} = {x.Name}"))));
        int? templateId = null;
        if (!string.IsNullOrWhiteSpace(template))
        {
            if (string.Equals(template.Trim(), "pr-approval", StringComparison.OrdinalIgnoreCase))
                throw new McpException("O pedido de aprovacao de PR vai pelo botao 'Pedir aprovacao no Teams' (ou pela sub-tarefa automatica depois do PR), nao por aqui.");
            templateId = int.TryParse(template.Trim(), out var t) ? t : throw new McpException($"template = key (id) do modelo, de prmake_teams_groups (veio '{template}').");
        }
        var detail = $"grupo {g.Name}" + (string.IsNullOrWhiteSpace(title) ? string.Empty : $": {title.Trim()}");
        return await specialist.RunAsync(c, "Mensagem no Teams", specialist.Via is { } via ? $"{detail} ({via})" : detail, async () =>
        {
            var sent = await Teams.SendNowAsync(new TeamsSendRequest
            {
                GroupId = g.Id, TemplateId = templateId, Title = title, Message = message, Card = c, Link = link,
            }, actor, ct);
            return ($"OK mensagem enviada no Teams em {sent.GroupName}.", $"mensagem enviada em {sent.GroupName}");
        }, ct);
    });

    private TeamsActor Actor()
    {
        var user = http.HttpContext?.User ?? new ClaimsPrincipal();
        Guid? id = Guid.TryParse(user.FindFirst("ExternalId")?.Value, out var g) && g != Guid.Empty ? g : null;
        var name = specialist.RequestedBy ?? user.FindFirst(ClaimTypes.Name)?.Value ?? user.Identity?.Name ?? "PRMake";
        return new TeamsActor(id, name, user.IsInRole("admin"));
    }

    private static string OneLine(string text)
    {
        var t = text.ReplaceLineEndings(" ").Trim();
        return t.Length <= 160 ? t : t[..160] + "…";
    }

    private static async Task<string> Safe(Func<Task<string>> body)
    {
        try
        {
            return await body();
        }
        catch (Exception e) when (e is DomainException or KeyNotFoundException or TeamsForbiddenException)
        {
            throw new McpException(e.Message, e);
        }
    }
}
