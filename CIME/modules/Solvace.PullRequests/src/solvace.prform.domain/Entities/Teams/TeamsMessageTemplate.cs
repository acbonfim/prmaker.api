namespace solvace.prform.domain.Entities.Teams;

/// <summary>
/// 0122: mensagem pronta para o Teams — título (com cor), corpo com variáveis (<see cref="TeamsTemplateVariables"/>) e
/// botão opcional; pode valer para todos os grupos ou só para alguns (<see cref="GroupIds"/>). O pedido de aprovação de PR é o
/// modelo do sistema (<see cref="TeamsTemplateKeys.PrApproval"/>) e fica nas chaves do "Teams Configurations".
/// </summary>
public class TeamsMessageTemplate
{
    public const int NameMax = 120;
    public const int TitleMax = 300;
    public const int BodyMax = 6000;
    public const int ButtonMax = 80;
    public const int UrlMax = 1000;

    public static readonly IReadOnlySet<string> TitleColors = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "Default", "Dark", "Light", "Accent", "Good", "Warning", "Attention" };

    public int Id { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string? Description { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public string Body { get; private set; } = string.Empty;
    public string? ButtonText { get; private set; }
    public string? ButtonUrl { get; private set; }
    public string TitleColor { get; private set; } = "Accent";
    public bool Active { get; private set; } = true;
    public bool Suggested { get; private set; }
    /// <summary>Grupos em que o modelo aparece (vazio = todos).</summary>
    public List<int> GroupIds { get; private set; } = [];
    public Guid? CreatedById { get; private set; }
    public string CreatedByName { get; private set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; private set; }
    public string? UpdatedByName { get; private set; }
    public DateTimeOffset? UpdatedAt { get; private set; }
    public bool IsDeleted { get; private set; }

    private TeamsMessageTemplate() { }

    public TeamsMessageTemplate(string name, string? description, string title, string body, string? buttonText, string? buttonUrl,
        string? titleColor, bool active, IEnumerable<int>? groupIds, Guid? createdById, string createdByName, DateTimeOffset now, bool suggested = false)
    {
        Set(name, description, title, body, buttonText, buttonUrl, titleColor, active, groupIds);
        CreatedById = createdById;
        CreatedByName = string.IsNullOrWhiteSpace(createdByName) ? "Alguém" : createdByName.Trim();
        CreatedAt = now;
        Suggested = suggested;
    }

    /// <summary>Quem criou ou admin; a sugestão semeada (sem dono) qualquer pessoa completa (ex.: colar a URL do Workflow).</summary>
    public bool CanEdit(Guid? userId, bool admin) =>
        admin || Suggested && CreatedById is null || (userId is { } id && id != Guid.Empty && CreatedById == id);

    /// <summary>Aparece para o grupo (ligado a ele ou a todos).</summary>
    public bool AppliesTo(int? groupId) => GroupIds.Count == 0 || groupId is { } g && GroupIds.Contains(g);

    public void Update(string name, string? description, string title, string body, string? buttonText, string? buttonUrl,
        string? titleColor, bool active, IEnumerable<int>? groupIds, string byName, DateTimeOffset now)
    {
        Set(name, description, title, body, buttonText, buttonUrl, titleColor, active, groupIds);
        UpdatedByName = byName;
        UpdatedAt = now;
    }

    public void Delete(string byName, DateTimeOffset now)
    {
        IsDeleted = true;
        Active = false;
        UpdatedByName = byName;
        UpdatedAt = now;
    }

    /// <summary>Grupo removido sai da lista dos modelos ligados a ele.</summary>
    public bool ForgetGroup(int groupId) => GroupIds.Remove(groupId);

    private void Set(string name, string? description, string title, string body, string? buttonText, string? buttonUrl,
        string? titleColor, bool active, IEnumerable<int>? groupIds)
    {
        var n = (name ?? string.Empty).Trim();
        if (n.Length == 0) throw new DomainException("Informe o nome do modelo.");
        if (n.Length > NameMax) throw new DomainException($"O nome do modelo passa de {NameMax} caracteres.");
        var t = (title ?? string.Empty).Trim();
        var b = (body ?? string.Empty).Trim();
        if (t.Length == 0 && b.Length == 0) throw new DomainException("O modelo precisa de título ou texto.");
        if (t.Length > TitleMax) throw new DomainException($"O título passa de {TitleMax} caracteres.");
        if (b.Length > BodyMax) throw new DomainException($"O texto passa de {BodyMax} caracteres.");
        var btn = TeamsGroup.Trim(buttonText, ButtonMax);
        var url = TeamsGroup.Trim(buttonUrl, UrlMax);
        // A URL do botão pode ter variável ({prUrl}, {link}); sem variável precisa ser http(s).
        if (url is not null && !url.Contains('{') && !(Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp)))
            throw new DomainException("O link do botão precisa começar com https:// (ou ser uma variável, como {link}).");
        if (btn is not null && url is null) throw new DomainException("Informe o link do botão (ou deixe o botão sem texto).");
        var color = string.IsNullOrWhiteSpace(titleColor) ? "Accent" : titleColor.Trim();
        if (!TitleColors.Contains(color)) throw new DomainException($"Cor do título inválida: {color}.");

        Name = n;
        Description = TeamsGroup.Trim(description, TeamsGroup.DescriptionMax);
        Title = t;
        Body = b;
        ButtonText = btn;
        ButtonUrl = btn is null ? null : url;
        TitleColor = TitleColors.First(c => string.Equals(c, color, StringComparison.OrdinalIgnoreCase));
        Active = active;
        GroupIds = (groupIds ?? []).Where(g => g > 0).Distinct().ToList();
    }
}

/// <summary>0122: chaves de modelo que não são linhas da tabela.</summary>
public static class TeamsTemplateKeys
{
    /// <summary>Pedido de aprovação de PR (layout nas chaves do "Teams Configurations").</summary>
    public const string PrApproval = "pr-approval";
}

/// <summary>0122: variáveis dos modelos — a tela lista, o servidor substitui (desconhecida fica como está).</summary>
public static class TeamsTemplateVariables
{
    public static readonly IReadOnlyList<(string Key, string Description)> All =
    [
        ("message", "Texto livre escrito na sub-tarefa ou no envio"),
        ("title", "Título escrito na sub-tarefa ou no envio"),
        ("card", "Número do card"),
        ("cardUrl", "Link do card no PRMake"),
        ("itemNumber", "Número do item de trabalho"),
        ("itemTitle", "Título do item de trabalho"),
        ("taskTitle", "Título da sub-tarefa"),
        ("author", "Quem pediu o envio"),
        ("group", "Nome do grupo"),
        ("date", "Data do envio (dd/MM/yyyy)"),
        ("time", "Hora do envio (HH:mm)"),
        ("link", "Link informado no envio (ou o do card)"),
    ];
}
