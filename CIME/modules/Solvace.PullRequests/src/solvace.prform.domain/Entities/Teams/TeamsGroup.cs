namespace solvace.prform.domain.Entities.Teams;

/// <summary>
/// 0122: grupo do Teams cadastrado por qualquer pessoa — um chat/canal com o Workflow "Enviar alertas de webhook para um
/// chat" (Power Automate). Disponível para envio = ativo + URL do Workflow válida (<see cref="IsAvailable"/>); só os
/// disponíveis entram nas escolhas (sub-tarefa, Configurações, especialista, botão de aprovação). A URL é segredo: só quem
/// pode editar (quem criou ou admin) a vê inteira. Removido = <see cref="IsDeleted"/> (o histórico de envios fica).
/// </summary>
public class TeamsGroup
{
    public const int NameMax = 120;
    public const int DescriptionMax = 1000;
    public const int WebhookMax = 2000;
    public const int ErrorMax = 500;

    public int Id { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string? Description { get; private set; }
    public string? WebhookUrl { get; private set; }
    public bool Active { get; private set; } = true;
    /// <summary>Semeado como sugestão (sem URL até alguém colar a do Workflow).</summary>
    public bool Suggested { get; private set; }
    public int? DefaultTemplateId { get; private set; }
    public Guid? CreatedById { get; private set; }
    public string CreatedByName { get; private set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; private set; }
    public string? UpdatedByName { get; private set; }
    public DateTimeOffset? UpdatedAt { get; private set; }
    public DateTimeOffset? LastSentAt { get; private set; }
    /// <summary>Último erro de envio (limpo no próximo envio que der certo).</summary>
    public string? LastError { get; private set; }
    public bool IsDeleted { get; private set; }

    private TeamsGroup() { }

    public TeamsGroup(string name, string? description, string? webhookUrl, bool active, int? defaultTemplateId,
        Guid? createdById, string createdByName, DateTimeOffset now, bool suggested = false)
    {
        Name = NormalizeName(name);
        Description = Trim(description, DescriptionMax);
        WebhookUrl = NormalizeWebhook(webhookUrl);
        Active = active;
        DefaultTemplateId = defaultTemplateId;
        CreatedById = createdById;
        CreatedByName = string.IsNullOrWhiteSpace(createdByName) ? "Alguém" : createdByName.Trim();
        CreatedAt = now;
        Suggested = suggested;
    }

    /// <summary>URL do Workflow preenchida e no formato aceito (https, host do Power Automate/Teams).</summary>
    public bool IsConfigured => TeamsWebhook.IsValid(WebhookUrl);

    /// <summary>Entra nas escolhas e pode receber mensagem.</summary>
    public bool IsAvailable => !IsDeleted && Active && IsConfigured;

    /// <summary>Quem criou ou admin; a sugestão semeada (sem dono) qualquer pessoa completa (ex.: colar a URL do Workflow).</summary>
    public bool CanEdit(Guid? userId, bool admin) =>
        admin || Suggested && CreatedById is null || (userId is { } id && id != Guid.Empty && CreatedById == id);

    /// <param name="webhookUrl">null = mantém a URL atual; texto vazio também mantém (a tela não recebe a URL de volta).</param>
    public void Update(string name, string? description, string? webhookUrl, bool active, int? defaultTemplateId, string byName, DateTimeOffset now)
    {
        Name = NormalizeName(name);
        Description = Trim(description, DescriptionMax);
        if (!string.IsNullOrWhiteSpace(webhookUrl))
        {
            WebhookUrl = NormalizeWebhook(webhookUrl);
            LastError = null;
        }
        Active = active;
        DefaultTemplateId = defaultTemplateId;
        UpdatedByName = byName;
        UpdatedAt = now;
    }

    public void MarkSent(DateTimeOffset now)
    {
        LastSentAt = now;
        LastError = null;
    }

    public void MarkFailed(string error) => LastError = Trim(error, ErrorMax);

    public void Delete(string byName, DateTimeOffset now)
    {
        IsDeleted = true;
        Active = false;
        UpdatedByName = byName;
        UpdatedAt = now;
    }

    /// <summary>Mostra só o começo do host e o fim da URL (quem não pode editar não vê a URL).</summary>
    public string? MaskedWebhook()
    {
        if (string.IsNullOrWhiteSpace(WebhookUrl)) return null;
        if (!Uri.TryCreate(WebhookUrl, UriKind.Absolute, out var uri)) return "••••";
        var tail = WebhookUrl.Length > 4 ? WebhookUrl[^4..] : string.Empty;
        return $"{uri.Scheme}://{uri.Host}/••••{tail}";
    }

    private static string NormalizeName(string? name)
    {
        var n = (name ?? string.Empty).Trim();
        if (n.Length == 0) throw new DomainException("Informe o nome do grupo.");
        if (n.Length > NameMax) throw new DomainException($"O nome do grupo passa de {NameMax} caracteres.");
        return n;
    }

    private static string? NormalizeWebhook(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var u = url.Trim();
        if (u.Length > WebhookMax) throw new DomainException("A URL do Workflow é longa demais.");
        TeamsWebhook.Validate(u);
        return u;
    }

    internal static string? Trim(string? value, int max)
    {
        var v = value?.Trim();
        if (string.IsNullOrEmpty(v)) return null;
        return v.Length <= max ? v : v[..max];
    }
}

/// <summary>0122 (era da 0007): URL do Workflow do Teams — https e host do Power Automate/Teams (o servidor faz o POST).</summary>
public static class TeamsWebhook
{
    /// <summary>Só hosts de Workflows/Power Automate (e o webhook legado do Office 365): a URL não pode apontar para dentro.</summary>
    public static readonly string[] AllowedHostSuffixes =
        { ".logic.azure.com", ".powerplatform.com", ".powerautomate.com", ".webhook.office.com" };

    public const string Help = "Cole a URL gerada pelo Workflow do Teams (\"Enviar alertas de webhook para um chat\")";

    public static bool IsValid(string? value)
    {
        try
        {
            Validate(value);
            return true;
        }
        catch (DomainException)
        {
            return false;
        }
    }

    /// <summary>URL válida, ou DomainException com a orientação.</summary>
    public static Uri Validate(string? value, string help = Help)
    {
        if (string.IsNullOrWhiteSpace(value) || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri))
            throw new DomainException($"URL do Workflow do Teams inválida. {help}");
        if (uri.Scheme != Uri.UriSchemeHttps)
            throw new DomainException($"A URL do Workflow do Teams precisa ser https. {help}");
        var host = uri.IdnHost.ToLowerInvariant();
        if (uri.HostNameType != UriHostNameType.Dns || !AllowedHostSuffixes.Any(s => host.EndsWith(s, StringComparison.Ordinal)))
            throw new DomainException($"A URL não é de um Workflow do Teams (Power Automate). {help}");
        return uri;
    }
}
