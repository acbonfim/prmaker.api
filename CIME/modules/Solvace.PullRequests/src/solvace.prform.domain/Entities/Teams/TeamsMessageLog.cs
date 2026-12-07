namespace solvace.prform.domain.Entities.Teams;

/// <summary>0122: cada envio ao Teams (deu certo ou não) — por grupo, card, item e sub-tarefa. Só insert.</summary>
public class TeamsMessageLog
{
    public long Id { get; private set; }
    public int? GroupId { get; private set; }
    public string GroupName { get; private set; } = string.Empty;
    /// <summary>Id do modelo, <c>pr-approval</c> ou null (sem modelo).</summary>
    public string? TemplateKey { get; private set; }
    public string? TemplateName { get; private set; }
    public string? Title { get; private set; }
    public string? CardNumber { get; private set; }
    public long? ItemNumber { get; private set; }
    public long? TaskNumber { get; private set; }
    public Guid? SentById { get; private set; }
    public string SentByName { get; private set; } = string.Empty;
    public DateTimeOffset SentAt { get; private set; }
    public bool Success { get; private set; }
    public string? Error { get; private set; }

    private TeamsMessageLog() { }

    public TeamsMessageLog(int? groupId, string groupName, string? templateKey, string? templateName, string? title, string? cardNumber,
        long? itemNumber, long? taskNumber, Guid? sentById, string sentByName, DateTimeOffset sentAt, bool success, string? error)
    {
        GroupId = groupId;
        GroupName = groupName;
        TemplateKey = TeamsGroup.Trim(templateKey, 40);
        TemplateName = TeamsGroup.Trim(templateName, TeamsMessageTemplate.NameMax);
        Title = TeamsGroup.Trim(title, TeamsMessageTemplate.TitleMax);
        CardNumber = TeamsGroup.Trim(cardNumber, 40);
        ItemNumber = itemNumber;
        TaskNumber = taskNumber;
        SentById = sentById;
        SentByName = string.IsNullOrWhiteSpace(sentByName) ? "PRMake" : sentByName.Trim();
        SentAt = sentAt;
        Success = success;
        Error = TeamsGroup.Trim(error, TeamsGroup.ErrorMax);
    }
}
