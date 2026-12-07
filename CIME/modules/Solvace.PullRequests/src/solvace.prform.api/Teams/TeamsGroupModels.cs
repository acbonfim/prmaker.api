using solvace.executionplans.application.Contracts;
using solvace.prform.domain.Entities;

namespace solvace.prform.Teams;

/// <summary>0122: quem age nos grupos do Teams (editar/remover = quem criou ou admin).</summary>
public sealed record TeamsActor(Guid? UserId, string Name, bool Admin);

public class TeamsGroupResponse
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool Active { get; set; }
    /// <summary>URL do Workflow preenchida e válida.</summary>
    public bool Configured { get; set; }
    /// <summary>Ativo + configurado: entra nas escolhas.</summary>
    public bool Available { get; set; }
    public bool Suggested { get; set; }
    public string? WebhookMasked { get; set; }
    /// <summary>Só para quem pode editar.</summary>
    public string? WebhookUrl { get; set; }
    public int? DefaultTemplateId { get; set; }
    public string? DefaultTemplateName { get; set; }
    public bool CanEdit { get; set; }
    public string CreatedByName { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public string? UpdatedByName { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public DateTimeOffset? LastSentAt { get; set; }
    public string? LastError { get; set; }
    /// <summary>Sub-tarefas abertas (e recorrentes) que mandam para o grupo (só no cadastro completo).</summary>
    public int OpenTasks { get; set; }
    /// <summary>É o grupo do pedido de aprovação automático (Configurações → Teams).</summary>
    public bool ApprovalDefault { get; set; }
}

public class TeamsGroupRequest
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    /// <summary>Null ou vazio no PUT = mantém a URL atual.</summary>
    public string? WebhookUrl { get; set; }
    public bool Active { get; set; } = true;
    public int? DefaultTemplateId { get; set; }
}

public class TeamsTemplateResponse
{
    /// <summary>Null no modelo do sistema (<c>pr-approval</c>).</summary>
    public int? Id { get; set; }
    /// <summary>Chave usada na sub-tarefa (<c>param template</c>): o id, ou <c>pr-approval</c>.</summary>
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string? ButtonText { get; set; }
    public string? ButtonUrl { get; set; }
    public string TitleColor { get; set; } = "Accent";
    public bool Active { get; set; }
    public bool Suggested { get; set; }
    public bool System { get; set; }
    public List<int> GroupIds { get; set; } = [];
    public bool CanEdit { get; set; }
    public string? CreatedByName { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
}

public class TeamsTemplateRequest
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? Title { get; set; }
    public string? Body { get; set; }
    public string? ButtonText { get; set; }
    public string? ButtonUrl { get; set; }
    public string? TitleColor { get; set; }
    public bool Active { get; set; } = true;
    public List<int>? GroupIds { get; set; }
}

public class TeamsVariableResponse
{
    public string Key { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}

public class TeamsPreviewRequest
{
    public int? TemplateId { get; set; }
    public string? Title { get; set; }
    public string? Body { get; set; }
    public string? ButtonText { get; set; }
    public string? ButtonUrl { get; set; }
    public string? TitleColor { get; set; }
    public string? Message { get; set; }
    public string? Card { get; set; }
}

public class TeamsPreviewResponse
{
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string? ButtonText { get; set; }
    public string? ButtonUrl { get; set; }
    public string TitleColor { get; set; } = "Accent";
}

public class TeamsSendRequest
{
    public int GroupId { get; set; }
    /// <summary>Id do modelo (null/0 = sem modelo).</summary>
    public int? TemplateId { get; set; }
    public string? Title { get; set; }
    public string? Message { get; set; }
    public string? Card { get; set; }
    /// <summary>Link do botão quando não há modelo (opcional).</summary>
    public string? Link { get; set; }
}

public class TeamsSendResponse
{
    public bool Sent { get; set; }
    public string GroupName { get; set; } = string.Empty;
}

public class TeamsLogResponse
{
    public long Id { get; set; }
    public int? GroupId { get; set; }
    public string GroupName { get; set; } = string.Empty;
    public string? TemplateName { get; set; }
    public string? Title { get; set; }
    public string? Card { get; set; }
    public long? ItemNumber { get; set; }
    public long? TaskNumber { get; set; }
    public string SentByName { get; set; } = string.Empty;
    public DateTimeOffset SentAt { get; set; }
    public bool Success { get; set; }
    public string? Error { get; set; }
}

/// <summary>0122: grupo em uso — remover recusado (409) com a lista do que usa.</summary>
public class TeamsGroupInUseException(string message, IReadOnlyList<TeamsGroupUsage> blockers) : DomainException(message)
{
    public IReadOnlyList<TeamsGroupUsage> Blockers { get; } = blockers;
}

/// <summary>0122: sem permissão para editar/remover (403).</summary>
public class TeamsForbiddenException(string message) : Exception(message);
