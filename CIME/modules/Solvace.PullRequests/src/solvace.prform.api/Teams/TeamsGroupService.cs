using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.prform.application;
using solvace.prform.application.Teams;
using solvace.prform.domain.Entities;
using solvace.prform.domain.Entities.Teams;
using solvace.prform.domain.Extensions;
using solvace.prform.Infra.Contexts;
using DomainException = solvace.prform.domain.Entities.DomainException;

namespace solvace.prform.Teams;

/// <summary>
/// 0122: grupos do Teams (cadastro de qualquer pessoa; editar/remover = quem criou ou admin), modelos de mensagem, envio por
/// grupo (Adaptive Card pelo Workflow) com histórico, e o envio da sub-tarefa <c>teams-message</c> pelo servidor
/// (<see cref="ITeamsTaskSender"/>: pedido de aprovação de PR ou mensagem livre/modelo).
/// </summary>
public class TeamsGroupService : ITeamsTaskSender
{
    public const string DefaultFrontUrl = "https://app.softhouse.app.br";
    private static readonly TimeZoneInfo BrazilTime = FindBrazilTime();

    private readonly DefaultContext _context;
    private readonly IPluginCacheManager _plugins;
    private readonly IHttpClientFactory _http;
    private readonly IServiceProvider _services;
    private readonly IConfiguration _configuration;

    public TeamsGroupService(DefaultContext context, IPluginCacheManager plugins, IHttpClientFactory http, IServiceProvider services,
        IConfiguration configuration)
    {
        _context = context;
        _plugins = plugins;
        _http = http;
        _services = services;
        _configuration = configuration;
    }

    private IWorkItemApplication? WorkItems => _services.GetService<IWorkItemApplication>();

    // ================================================================ grupos

    /// <param name="all">Cadastro completo (inclusive inativos/sem URL); false = só os disponíveis (escolhas).</param>
    public async Task<List<TeamsGroupResponse>> ListGroupsAsync(bool all, TeamsActor actor, CancellationToken ct)
    {
        var groups = await _context.TeamsGroups.AsNoTracking().Where(g => !g.IsDeleted).OrderBy(g => g.Name).ToListAsync(ct);
        if (!all) groups = groups.Where(g => g.IsAvailable).ToList();
        var templates = await _context.TeamsMessageTemplates.AsNoTracking().Where(t => !t.IsDeleted)
            .Select(t => new { t.Id, t.Name }).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        var approvalId = ApprovalGroupId(await GlobalConfigAsync(ct));
        Dictionary<int, int> usage = [];
        if (all && WorkItems is { } items)
        {
            foreach (var g in groups)
            {
                try { usage[g.Id] = (await items.TeamsGroupUsageAsync(g.Id, ct)).Count; }
                catch (Exception e) when (e is not OperationCanceledException) { /* sem a contagem */ }
            }
        }
        return groups.Select(g => ToResponse(g, actor, templates, approvalId, usage.GetValueOrDefault(g.Id))).ToList();
    }

    public async Task<TeamsGroupResponse> GetGroupAsync(int id, TeamsActor actor, CancellationToken ct)
    {
        var group = await FindGroupAsync(id, ct);
        return await ResponseAsync(group, actor, ct);
    }

    public async Task<TeamsGroupResponse> CreateGroupAsync(TeamsGroupRequest req, TeamsActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        await EnsureTemplateAsync(req.DefaultTemplateId, ct);
        await EnsureUniqueNameAsync(req.Name, null, ct);
        var group = new TeamsGroup(req.Name, req.Description, req.WebhookUrl, req.Active, NullIfZero(req.DefaultTemplateId),
            actor.UserId, actor.Name, DateTimeOffset.UtcNow);
        _context.TeamsGroups.Add(group);
        await _context.SaveChangesAsync(ct);
        return await ResponseAsync(group, actor, ct);
    }

    public async Task<TeamsGroupResponse> UpdateGroupAsync(int id, TeamsGroupRequest req, TeamsActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        var group = await FindGroupAsync(id, ct, track: true);
        EnsureCanEdit(group.CanEdit(actor.UserId, actor.Admin), "o grupo");
        await EnsureTemplateAsync(req.DefaultTemplateId, ct);
        await EnsureUniqueNameAsync(req.Name, id, ct);
        group.Update(req.Name, req.Description, req.WebhookUrl, req.Active, NullIfZero(req.DefaultTemplateId), actor.Name, DateTimeOffset.UtcNow);
        await _context.SaveChangesAsync(ct);
        return await ResponseAsync(group, actor, ct);
    }

    /// <summary>Recusa (409) com sub-tarefa aberta/agendada ou recorrente que use o grupo, ou se ele é o grupo do envio automático.</summary>
    public async Task DeleteGroupAsync(int id, TeamsActor actor, CancellationToken ct)
    {
        var group = await FindGroupAsync(id, ct, track: true);
        EnsureCanEdit(group.CanEdit(actor.UserId, actor.Admin), "o grupo");
        var blockers = WorkItems is { } items ? await items.TeamsGroupUsageAsync(id, ct) : [];
        if (blockers.Count > 0)
            throw new TeamsGroupInUseException(
                $"O grupo \"{group.Name}\" tem {blockers.Count} mensagem(ns) agendada(s) ou ainda não enviada(s). " +
                "Troque o grupo dessas sub-tarefas, cancele-as ou espere o envio antes de remover.", blockers);
        if (ApprovalGroupId(await GlobalConfigAsync(ct)) == id)
            throw new TeamsGroupInUseException(
                $"O grupo \"{group.Name}\" recebe o pedido de aprovação automático dos PRs. Escolha outro grupo em Configurações → Teams antes de remover.", []);
        group.Delete(actor.Name, DateTimeOffset.UtcNow);
        foreach (var template in await _context.TeamsMessageTemplates.Where(t => !t.IsDeleted).ToListAsync(ct))
            template.ForgetGroup(id);
        await _context.SaveChangesAsync(ct);
    }

    public async Task<TeamsSendResponse> TestGroupAsync(int id, TeamsActor actor, CancellationToken ct)
    {
        var group = await FindGroupAsync(id, ct, track: true);
        var payload = BuildCard("Teste do PRMake", $"Mensagem de teste enviada por **{actor.Name}**. Se você está lendo isto, o grupo **{group.Name}** está configurado.",
            "Good", null, null);
        await SendAsync(group, payload, new SendInfo("teste", "Teste", "Teste do PRMake", null, null, null, actor.UserId, actor.Name), ct, requireActive: false);
        return new TeamsSendResponse { Sent = true, GroupName = group.Name };
    }

    // ================================================================ modelos

    public async Task<List<TeamsTemplateResponse>> ListTemplatesAsync(bool all, int? groupId, TeamsActor actor, CancellationToken ct)
    {
        var rows = await _context.TeamsMessageTemplates.AsNoTracking().Where(t => !t.IsDeleted).OrderBy(t => t.Name).ToListAsync(ct);
        if (!all) rows = rows.Where(t => t.Active && t.AppliesTo(groupId)).ToList();
        var list = new List<TeamsTemplateResponse> { ApprovalTemplate(await GlobalConfigAsync(ct)) };
        list.AddRange(rows.Select(t => ToResponse(t, actor)));
        return list;
    }

    public async Task<TeamsTemplateResponse> CreateTemplateAsync(TeamsTemplateRequest req, TeamsActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        var template = new TeamsMessageTemplate(req.Name, req.Description, req.Title ?? string.Empty, req.Body ?? string.Empty, req.ButtonText,
            req.ButtonUrl, req.TitleColor, req.Active, await ExistingGroupIdsAsync(req.GroupIds, ct), actor.UserId, actor.Name, DateTimeOffset.UtcNow);
        _context.TeamsMessageTemplates.Add(template);
        await _context.SaveChangesAsync(ct);
        return ToResponse(template, actor);
    }

    public async Task<TeamsTemplateResponse> UpdateTemplateAsync(int id, TeamsTemplateRequest req, TeamsActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        var template = await FindTemplateAsync(id, ct, track: true);
        EnsureCanEdit(template.CanEdit(actor.UserId, actor.Admin), "o modelo");
        template.Update(req.Name, req.Description, req.Title ?? string.Empty, req.Body ?? string.Empty, req.ButtonText, req.ButtonUrl,
            req.TitleColor, req.Active, await ExistingGroupIdsAsync(req.GroupIds, ct), actor.Name, DateTimeOffset.UtcNow);
        await _context.SaveChangesAsync(ct);
        return ToResponse(template, actor);
    }

    public async Task DeleteTemplateAsync(int id, TeamsActor actor, CancellationToken ct)
    {
        var template = await FindTemplateAsync(id, ct, track: true);
        EnsureCanEdit(template.CanEdit(actor.UserId, actor.Admin), "o modelo");
        template.Delete(actor.Name, DateTimeOffset.UtcNow);
        // Grupo que tinha o modelo como padrão fica sem padrão.
        foreach (var group in await _context.TeamsGroups.Where(g => g.DefaultTemplateId == id).ToListAsync(ct))
            group.Update(group.Name, group.Description, null, group.Active, null, actor.Name, DateTimeOffset.UtcNow);
        await _context.SaveChangesAsync(ct);
    }

    public static IReadOnlyList<TeamsVariableResponse> Variables() =>
        TeamsTemplateVariables.All.Select(v => new TeamsVariableResponse { Key = v.Key, Description = v.Description }).ToList();

    public async Task<TeamsPreviewResponse> PreviewAsync(TeamsPreviewRequest req, TeamsActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        TeamsMessageTemplate? template = req.TemplateId is > 0 ? await FindTemplateAsync(req.TemplateId.Value, ct) : null;
        var values = Values(req.Card, null, null, null, actor.Name, "Nome do grupo", req.Title, req.Message, null);
        // Editor do modelo (manda o corpo) → os campos do editor; senão o modelo escolhido; senão a mensagem livre.
        string title, body, color;
        string? button = null, url = null;
        if (req.Body is not null)
            (title, body, button, url, color) = (req.Title ?? string.Empty, req.Body, req.ButtonText, req.ButtonUrl, req.TitleColor ?? "Accent");
        else if (template is not null)
            (title, body, button, url, color) = (template.Title, template.Body, template.ButtonText, template.ButtonUrl, template.TitleColor);
        else
            (title, body, color) = (req.Title ?? string.Empty, req.Message ?? string.Empty, "Accent");
        return new TeamsPreviewResponse
        {
            Title = Render(title, values),
            Body = Render(body, values),
            ButtonText = string.IsNullOrWhiteSpace(button) ? null : Render(button, values),
            ButtonUrl = string.IsNullOrWhiteSpace(url) ? null : Render(url, values),
            TitleColor = TeamsMessageTemplate.TitleColors.Contains(color) ? color : "Accent",
        };
    }

    // ================================================================ envio

    /// <summary>Envio na hora (tela ou especialista).</summary>
    public async Task<TeamsSendResponse> SendNowAsync(TeamsSendRequest req, TeamsActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        var group = await FindGroupAsync(req.GroupId, ct, track: true);
        var template = req.TemplateId is > 0 ? await FindTemplateAsync(req.TemplateId.Value, ct) : null;
        var card = string.IsNullOrWhiteSpace(req.Card) ? null : req.Card.Trim();
        var values = Values(card, null, null, null, actor.Name, group.Name, req.Title, req.Message, req.Link);
        var (title, payload) = Compose(template, req.Title, req.Message, req.Link, values);
        await SendAsync(group, payload, new SendInfo(template?.Id.ToString(), template?.Name, title, card, null, null, actor.UserId, actor.Name), ct);
        return new TeamsSendResponse { Sent = true, GroupName = group.Name };
    }

    /// <summary>
    /// Botão "Pedir aprovação no Teams" com grupo: o informado, senão o das Configurações → Teams. Sem grupo nenhum → null
    /// (quem chama usa o Workflow pessoal, como antes).
    /// </summary>
    public async Task<TeamsSendResponse?> RequestApprovalAsync(string card, int pullRequestGithubId, int? groupId, TeamsActor actor, CancellationToken ct)
    {
        var cardNumber = card?.Trim() ?? string.Empty;
        var id = groupId is > 0 ? groupId : ApprovalGroupId(await GlobalConfigAsync(ct));
        if (id is null) return null;
        var group = await _context.TeamsGroups.FirstOrDefaultAsync(g => g.Id == id && !g.IsDeleted, ct);
        if (group is null || groupId is null && !group.IsAvailable) return null;
        var pr = await _context.PullRequestsGithub.AsNoTracking()
                     .FirstOrDefaultAsync(x => x.Id == pullRequestGithubId && x.CardNumber == cardNumber, ct)
                 ?? throw new DomainException($"PR {pullRequestGithubId} não encontrado para o card {cardNumber}");
        TeamsApprovalService.EnsureApprovable(pr);
        var payload = TeamsApprovalService.BuildMessage(await GlobalConfigAsync(ct), pr, actor.Name);
        await SendAsync(group, payload, new SendInfo(TeamsTemplateKeys.PrApproval, "Pedido de aprovação de PR",
            $"Aprovação do PR #{pr.GithubPrNumber} ({pr.RepositoryId} → {pr.TargetBranch})", cardNumber, null, null, actor.UserId, actor.Name), ct);
        return new TeamsSendResponse { Sent = true, GroupName = group.Name };
    }

    /// <summary>Grupo do pedido de aprovação (se disponível) e quantos grupos podem ser escolhidos — para o botão.</summary>
    public async Task<(int? Id, string? Name, int Available)> ApprovalStatusAsync(CancellationToken ct)
    {
        var available = await _context.TeamsGroups.AsNoTracking().Where(g => !g.IsDeleted && g.Active).ToListAsync(ct);
        available = available.Where(g => g.IsAvailable).ToList();
        var id = ApprovalGroupId(await GlobalConfigAsync(ct));
        var group = available.FirstOrDefault(g => g.Id == id);
        return (group?.Id, group?.Name, available.Count);
    }

    public async Task<List<TeamsLogResponse>> LogAsync(int? groupId, string? card, int take, CancellationToken ct)
    {
        var q = _context.TeamsMessageLogs.AsNoTracking().AsQueryable();
        if (groupId is > 0) q = q.Where(l => l.GroupId == groupId);
        if (!string.IsNullOrWhiteSpace(card)) q = q.Where(l => l.CardNumber == card.Trim());
        return await q.OrderByDescending(l => l.Id).Take(Math.Clamp(take, 1, 200)).Select(l => new TeamsLogResponse
        {
            Id = l.Id, GroupId = l.GroupId, GroupName = l.GroupName, TemplateName = l.TemplateName, Title = l.Title, Card = l.CardNumber,
            ItemNumber = l.ItemNumber, TaskNumber = l.TaskNumber, SentByName = l.SentByName, SentAt = l.SentAt, Success = l.Success, Error = l.Error,
        }).ToListAsync(ct);
    }

    // ================================================================ ITeamsTaskSender (sub-tarefa teams-message)

    public async Task<WorkItemTeamsApprovalRule.Settings> GetApprovalRuleAsync(CancellationToken ct)
    {
        var config = await GlobalConfigAsync(ct);
        var enabledText = config.GetConfigurationValue(TeamsConfigurationKeys.ApprovalAutoEnabled);
        var enabled = !bool.TryParse(enabledText, out var e) || e;
        if (!enabled || ApprovalGroupId(config) is not { } id) return WorkItemTeamsApprovalRule.Settings.Off;
        var group = await _context.TeamsGroups.AsNoTracking().FirstOrDefaultAsync(g => g.Id == id && !g.IsDeleted, ct);
        return group is { IsAvailable: true } ? new WorkItemTeamsApprovalRule.Settings(true, group.Id, group.Name) : WorkItemTeamsApprovalRule.Settings.Off;
    }

    /// <summary>Erro que a pessoa resolve vira o <c>DomainException</c> dos itens de trabalho (a sub-tarefa falha com o motivo).</summary>
    public async Task<TeamsTaskSendResult> SendAsync(TeamsTaskSendRequest request, CancellationToken ct)
    {
        try
        {
            return await SendTaskAsync(request, ct);
        }
        catch (DomainException e)
        {
            throw new solvace.executionplans.domain.Entities.DomainException(e.Message);
        }
    }

    private async Task<TeamsTaskSendResult> SendTaskAsync(TeamsTaskSendRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var p = request.Params;
        var group = await ResolveTaskGroupAsync(p, request.Approval, ct);
        var info = new SendInfo(null, null, null, request.CardNumber, request.ItemNumber, request.TaskNumber, request.ActorId, request.ActorName);

        if (request.Approval)
        {
            var config = await GlobalConfigAsync(ct);
            var sent = new List<TeamsTaskPr>();
            foreach (var pr in await FindPullRequestsAsync(request.CardNumber, request.Prs, ct))
            {
                TeamsApprovalService.EnsureApprovable(pr);
                var payload = TeamsApprovalService.BuildMessage(config, pr, request.ActorName);
                await SendAsync(group, payload, info with
                {
                    TemplateKey = TeamsTemplateKeys.PrApproval, TemplateName = "Pedido de aprovação de PR",
                    Title = $"Aprovação do PR #{pr.GithubPrNumber} ({pr.RepositoryId} → {pr.TargetBranch})",
                }, ct);
                sent.Add(new TeamsTaskPr(pr.RepositoryId, pr.GithubPrNumber, pr.Url));
            }
            var list = string.Join(", ", sent.Select(s => $"#{s.Number} ({s.Repository})"));
            return new TeamsTaskSendResult(group.Id, group.Name, $"Pedido de aprovação do PR {list} enviado no Teams em **{group.Name}**.", sent);
        }

        var templateKey = p.GetValueOrDefault("template")?.Trim();
        TeamsMessageTemplate? template = null;
        if (!string.IsNullOrEmpty(templateKey) && !string.Equals(templateKey, "none", StringComparison.OrdinalIgnoreCase))
        {
            if (!int.TryParse(templateKey, out var templateId))
                throw new DomainException($"Modelo de mensagem desconhecido: {templateKey}. Escolha outro modelo na sub-tarefa.");
            template = await _context.TeamsMessageTemplates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == templateId && !t.IsDeleted, ct)
                       ?? throw new DomainException("O modelo de mensagem desta sub-tarefa foi removido. Escolha outro modelo (ou nenhum) na sub-tarefa.");
        }
        var title = p.GetValueOrDefault("title");
        var message = p.GetValueOrDefault("message");
        if (template is null && string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(message))
            throw new DomainException("A mensagem está vazia: escreva o texto ou escolha um modelo na sub-tarefa.");
        var values = Values(request.CardNumber, request.ItemNumber, request.ItemTitle, request.TaskTitle, request.ActorName, group.Name,
            title, message, p.GetValueOrDefault("link"));
        var (renderedTitle, body) = Compose(template, title, message, p.GetValueOrDefault("link"), values);
        await SendAsync(group, body, info with { TemplateKey = template?.Id.ToString(), TemplateName = template?.Name, Title = renderedTitle }, ct);
        return new TeamsTaskSendResult(group.Id, group.Name,
            $"Mensagem {(template is null ? string.Empty : $"\"{template.Name}\" ")}enviada no Teams em **{group.Name}**" +
            (string.IsNullOrWhiteSpace(renderedTitle) ? "." : $": {renderedTitle}."), []);
    }

    /// <summary>Grupo da sub-tarefa (param <c>group</c> = id ou nome); pedido de aprovação sem grupo = o das Configurações.</summary>
    private async Task<TeamsGroup> ResolveTaskGroupAsync(IReadOnlyDictionary<string, string> p, bool approval, CancellationToken ct)
    {
        var raw = p.GetValueOrDefault("group")?.Trim();
        TeamsGroup? group = null;
        if (int.TryParse(raw, out var id))
            group = await _context.TeamsGroups.FirstOrDefaultAsync(g => g.Id == id && !g.IsDeleted, ct);
        else if (!string.IsNullOrEmpty(raw))
        {
            var lower = raw.ToLower();
            group = await _context.TeamsGroups.FirstOrDefaultAsync(g => !g.IsDeleted && g.Name.ToLower() == lower, ct);
        }
        else if (approval && ApprovalGroupId(await GlobalConfigAsync(ct)) is { } approvalId)
            group = await _context.TeamsGroups.FirstOrDefaultAsync(g => g.Id == approvalId && !g.IsDeleted, ct);

        if (group is null)
            throw new DomainException(string.IsNullOrEmpty(raw)
                ? "Nenhum grupo do Teams escolhido (nem nas Configurações → Teams). Escolha o grupo nesta sub-tarefa."
                : $"O grupo do Teams \"{p.GetValueOrDefault("groupName") ?? raw}\" não existe mais. Escolha outro grupo nesta sub-tarefa.");
        return group;
    }

    private async Task<List<PullRequestGithub>> FindPullRequestsAsync(string card, IReadOnlyList<TeamsTaskPr> prs, CancellationToken ct)
    {
        var rows = await _context.PullRequestsGithub.AsNoTracking().Where(x => x.CardNumber == card).ToListAsync(ct);
        var found = new List<PullRequestGithub>();
        foreach (var pr in prs)
        {
            var match = rows.FirstOrDefault(r => !string.IsNullOrWhiteSpace(pr.Url) && string.Equals(r.Url, pr.Url, StringComparison.OrdinalIgnoreCase))
                        ?? rows.Where(r => pr.Number is { } n && r.GithubPrNumber == n
                                           && (string.IsNullOrWhiteSpace(pr.Repository) || RepoMatches(r.RepositoryId, pr.Repository!)))
                            .OrderByDescending(r => r.Id).FirstOrDefault();
            if (match is null)
                throw new DomainException($"O PR {(pr.Number is { } num ? $"#{num}" : pr.Url)} não está na lista de PRs do card {card} no PRMake — abra o PR pelo PRMake e tente de novo.");
            if (found.All(f => f.Id != match.Id)) found.Add(match);
        }
        return found;
    }

    private static bool RepoMatches(string stored, string wanted)
    {
        var a = stored.Trim().TrimEnd('/');
        var b = wanted.Trim().TrimEnd('/');
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
               || a.EndsWith("/" + b, StringComparison.OrdinalIgnoreCase) || b.EndsWith("/" + a, StringComparison.OrdinalIgnoreCase);
    }

    // ================================================================ núcleo do envio

    private sealed record SendInfo(string? TemplateKey, string? TemplateName, string? Title, string? CardNumber, long? ItemNumber,
        long? TaskNumber, Guid? ActorId, string ActorName);

    /// <summary>POST no Workflow do grupo, com o histórico e o último envio/erro no grupo. Erro → DomainException com o motivo.</summary>
    private async Task SendAsync(TeamsGroup group, string payload, SendInfo info, CancellationToken ct, bool requireActive = true)
    {
        if (requireActive && !group.Active)
            throw new DomainException($"O grupo do Teams \"{group.Name}\" está inativo. Ative o grupo em Grupos do Teams ou escolha outro.");
        if (!group.IsConfigured)
            throw new DomainException($"O grupo do Teams \"{group.Name}\" está sem a URL do Workflow. Cole a URL em Grupos do Teams ou escolha outro grupo.");

        string? error = null;
        try
        {
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var response = await _http.CreateClient(TeamsApprovalService.HttpClientName).PostAsync(TeamsWebhook.Validate(group.WebhookUrl), content, ct);
            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                error = status is 401 or 403 or 404
                    ? $"O Workflow do Teams do grupo \"{group.Name}\" recusou a mensagem ({status}) — a URL pode ter vencido ou o Workflow foi desativado. Gere uma nova URL no Teams e salve no grupo."
                    : $"O Workflow do Teams do grupo \"{group.Name}\" recusou a mensagem ({status}) — tente de novo em instantes.";
            }
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            error = "O Teams não respondeu a tempo — tente de novo em instantes.";
        }
        catch (HttpRequestException)
        {
            error = $"Não foi possível conectar ao Workflow do Teams do grupo \"{group.Name}\" — confira a URL do grupo.";
        }

        var now = DateTimeOffset.UtcNow;
        if (error is null) group.MarkSent(now);
        else group.MarkFailed(error);
        _context.TeamsMessageLogs.Add(new TeamsMessageLog(group.Id, group.Name, info.TemplateKey, info.TemplateName, info.Title, info.CardNumber,
            info.ItemNumber, info.TaskNumber, info.ActorId, info.ActorName, now, error is null, error));
        if (_context.Entry(group).State == EntityState.Detached) _context.TeamsGroups.Attach(group).State = EntityState.Modified;
        await _context.SaveChangesAsync(CancellationToken.None);
        if (error is not null) throw new DomainException(error);
    }

    /// <summary>Título + Adaptive Card do modelo (ou da mensagem livre).</summary>
    private static (string Title, string Payload) Compose(TeamsMessageTemplate? template, string? title, string? message, string? link,
        IReadOnlyDictionary<string, string> values)
    {
        if (template is null)
        {
            var t = Render(title ?? string.Empty, values).Trim();
            var b = Render(message ?? string.Empty, values).Trim();
            var url = string.IsNullOrWhiteSpace(link) ? null : link.Trim();
            return (t, BuildCard(t, b, "Accent", url is null ? null : "Abrir", url));
        }
        var renderedTitle = Render(template.Title, values).Trim();
        var body = Render(template.Body, values).Trim();
        var button = template.ButtonText is { Length: > 0 } bt ? Render(bt, values) : null;
        var buttonUrl = template.ButtonUrl is { Length: > 0 } bu ? Render(bu, values) : null;
        if (buttonUrl is not null && !Uri.TryCreate(buttonUrl, UriKind.Absolute, out _)) (button, buttonUrl) = (null, null);
        return (renderedTitle, BuildCard(renderedTitle, body, template.TitleColor, button, buttonUrl));
    }

    /// <summary>Adaptive Card no formato do Workflow ("type": "message" + attachments), como o pedido de aprovação (0007).</summary>
    public static string BuildCard(string title, string body, string color, string? buttonText, string? buttonUrl)
    {
        var blocks = new List<object>();
        if (!string.IsNullOrWhiteSpace(title))
            blocks.Add(new { type = "TextBlock", text = title, weight = "Bolder", size = "Medium", color = TeamsMessageTemplate.TitleColors.Contains(color) ? color : "Default", wrap = true });
        if (!string.IsNullOrWhiteSpace(body))
            blocks.Add(new { type = "TextBlock", text = body, wrap = true, spacing = "Small" });
        var card = new Dictionary<string, object>
        {
            ["$schema"] = "http://adaptivecards.io/schemas/adaptive-card.json",
            ["type"] = "AdaptiveCard",
            ["version"] = "1.4",
            ["msteams"] = new { width = "Full" },
            ["body"] = blocks,
        };
        if (!string.IsNullOrWhiteSpace(buttonText) && !string.IsNullOrWhiteSpace(buttonUrl))
            card["actions"] = new[] { new { type = "Action.OpenUrl", title = buttonText, url = buttonUrl } };
        return JsonConvert.SerializeObject(new
        {
            type = "message",
            attachments = new[] { new { contentType = "application/vnd.microsoft.card.adaptive", contentUrl = (string?)null, content = card } },
        });
    }

    public static string Render(string template, IReadOnlyDictionary<string, string> values) => TeamsApprovalService.Render(template, values);

    /// <summary>Valores das variáveis (<see cref="TeamsTemplateVariables"/>).</summary>
    public Dictionary<string, string> Values(string? card, long? itemNumber, string? itemTitle, string? taskTitle, string author, string group,
        string? title, string? message, string? link)
    {
        var now = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, BrazilTime);
        var cardUrl = string.IsNullOrWhiteSpace(card) ? string.Empty : CardUrl(card);
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["message"] = message?.Trim() ?? string.Empty,
            ["title"] = title?.Trim() ?? string.Empty,
            ["card"] = card?.Trim() ?? string.Empty,
            ["cardUrl"] = cardUrl,
            ["itemNumber"] = itemNumber?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            ["itemTitle"] = itemTitle?.Trim() ?? string.Empty,
            ["taskTitle"] = taskTitle?.Trim() ?? string.Empty,
            ["author"] = string.IsNullOrWhiteSpace(author) ? "PRMake" : author.Trim(),
            ["group"] = group,
            ["date"] = now.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
            ["time"] = now.ToString("HH:mm", CultureInfo.InvariantCulture),
            ["link"] = string.IsNullOrWhiteSpace(link) ? cardUrl : link.Trim(),
        };
    }

    private string CardUrl(string card)
    {
        var front = (_configuration["GitHub:OAuth:FrontUrl"] is { Length: > 0 } f ? f : DefaultFrontUrl).TrimEnd('/');
        var c = Uri.EscapeDataString(card.Trim());
        return EpicKey.IsEpic(card.Trim()) ? $"{front}/auth/desk?epic={c}" : $"{front}/auth/workbench?card={c}";
    }

    // ================================================================ apoio

    private async Task<PluginConfiguration> GlobalConfigAsync(CancellationToken ct)
    {
        var plugin = _plugins.GetCachedPluginByName(TeamsConfigurationKeys.PluginName);
        if (plugin is null)
        {
            await _plugins.LoadPluginsAsync(ct);
            plugin = _plugins.GetCachedPluginByName(TeamsConfigurationKeys.PluginName);
        }
        return plugin?.Configurations ?? new PluginConfiguration([new Dictionary<string, string>()]);
    }

    private static int? ApprovalGroupId(PluginConfiguration? config) =>
        int.TryParse(config?.GetConfigurationValue(TeamsConfigurationKeys.ApprovalGroupId)?.Trim(), out var id) && id > 0 ? id : null;

    private async Task<TeamsGroup> FindGroupAsync(int id, CancellationToken ct, bool track = false)
    {
        var q = track ? _context.TeamsGroups : _context.TeamsGroups.AsNoTracking();
        return await q.FirstOrDefaultAsync(g => g.Id == id && !g.IsDeleted, ct)
               ?? throw new KeyNotFoundException($"Grupo do Teams {id} não encontrado.");
    }

    private async Task<TeamsMessageTemplate> FindTemplateAsync(int id, CancellationToken ct, bool track = false)
    {
        var q = track ? _context.TeamsMessageTemplates : _context.TeamsMessageTemplates.AsNoTracking();
        return await q.FirstOrDefaultAsync(t => t.Id == id && !t.IsDeleted, ct)
               ?? throw new KeyNotFoundException($"Modelo de mensagem {id} não encontrado.");
    }

    private async Task EnsureTemplateAsync(int? id, CancellationToken ct)
    {
        if (id is > 0 && !await _context.TeamsMessageTemplates.AnyAsync(t => t.Id == id && !t.IsDeleted, ct))
            throw new DomainException("O modelo padrão escolhido não existe mais.");
    }

    private async Task EnsureUniqueNameAsync(string? name, int? exceptId, CancellationToken ct)
    {
        var lower = (name ?? string.Empty).Trim().ToLower();
        if (lower.Length > 0 && await _context.TeamsGroups.AnyAsync(g => !g.IsDeleted && g.Id != exceptId && g.Name.ToLower() == lower, ct))
            throw new DomainException($"Já existe um grupo do Teams chamado \"{name!.Trim()}\".");
    }

    private async Task<List<int>> ExistingGroupIdsAsync(List<int>? ids, CancellationToken ct)
    {
        var wanted = (ids ?? []).Where(i => i > 0).Distinct().ToList();
        if (wanted.Count == 0) return [];
        return await _context.TeamsGroups.AsNoTracking().Where(g => wanted.Contains(g.Id) && !g.IsDeleted).Select(g => g.Id).ToListAsync(ct);
    }

    private static void EnsureCanEdit(bool can, string what)
    {
        if (!can) throw new TeamsForbiddenException($"Só quem criou {what} (ou um administrador) pode alterar ou remover.");
    }

    private static int? NullIfZero(int? id) => id is > 0 ? id : null;

    private async Task<TeamsGroupResponse> ResponseAsync(TeamsGroup group, TeamsActor actor, CancellationToken ct)
    {
        var templates = await _context.TeamsMessageTemplates.AsNoTracking().Where(t => !t.IsDeleted)
            .Select(t => new { t.Id, t.Name }).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        var usage = 0;
        if (WorkItems is { } items)
        {
            try { usage = (await items.TeamsGroupUsageAsync(group.Id, ct)).Count; }
            catch (Exception e) when (e is not OperationCanceledException) { }
        }
        return ToResponse(group, actor, templates, ApprovalGroupId(await GlobalConfigAsync(ct)), usage);
    }

    private static TeamsGroupResponse ToResponse(TeamsGroup g, TeamsActor actor, IReadOnlyDictionary<int, string> templates, int? approvalId, int openTasks)
    {
        var canEdit = g.CanEdit(actor.UserId, actor.Admin);
        return new TeamsGroupResponse
        {
            Id = g.Id, Name = g.Name, Description = g.Description, Active = g.Active, Configured = g.IsConfigured, Available = g.IsAvailable,
            Suggested = g.Suggested, WebhookMasked = g.MaskedWebhook(), WebhookUrl = canEdit ? g.WebhookUrl : null,
            DefaultTemplateId = g.DefaultTemplateId,
            DefaultTemplateName = g.DefaultTemplateId is { } t && templates.TryGetValue(t, out var name) ? name : null,
            CanEdit = canEdit, CreatedByName = g.CreatedByName, CreatedAt = g.CreatedAt, UpdatedByName = g.UpdatedByName, UpdatedAt = g.UpdatedAt,
            LastSentAt = g.LastSentAt, LastError = g.LastError, OpenTasks = openTasks, ApprovalDefault = approvalId == g.Id,
        };
    }

    private static TeamsTemplateResponse ToResponse(TeamsMessageTemplate t, TeamsActor actor) => new()
    {
        Id = t.Id, Key = t.Id.ToString(CultureInfo.InvariantCulture), Name = t.Name, Description = t.Description, Title = t.Title, Body = t.Body,
        ButtonText = t.ButtonText, ButtonUrl = t.ButtonUrl, TitleColor = t.TitleColor, Active = t.Active, Suggested = t.Suggested,
        GroupIds = t.GroupIds.ToList(), CanEdit = t.CanEdit(actor.UserId, actor.Admin), CreatedByName = t.CreatedByName,
        UpdatedAt = t.UpdatedAt ?? t.CreatedAt,
    };

    /// <summary>O pedido de aprovação de PR (layout nas Configurações → Teams; só admin altera lá).</summary>
    private static TeamsTemplateResponse ApprovalTemplate(PluginConfiguration config)
    {
        string Value(string key, string fallback) => config.GetConfigurationValue(key) is { Length: > 0 } v ? v : fallback;
        return new TeamsTemplateResponse
        {
            Id = null, Key = TeamsTemplateKeys.PrApproval, Name = "Pedido de aprovação de PR",
            Description = "Layout fixo do pedido de aprovação (botão \"Pedir aprovação no Teams\" e a sub-tarefa automática depois de cada PR). Personalize em Configurações → Teams.",
            Title = Value(TeamsConfigurationKeys.MessageTitle, TeamsApprovalService.DefaultTitle),
            Body = Value(TeamsConfigurationKeys.MessageBody, TeamsApprovalService.DefaultBody),
            ButtonText = Value(TeamsConfigurationKeys.ButtonText, TeamsApprovalService.DefaultButton),
            ButtonUrl = "{prUrl}",
            TitleColor = Value(TeamsConfigurationKeys.TitleColor, TeamsApprovalService.DefaultTitleColor),
            Active = true, System = true, CanEdit = false,
        };
    }

    private static TimeZoneInfo FindBrazilTime()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo"); }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException) { return TimeZoneInfo.Utc; }
    }
}
