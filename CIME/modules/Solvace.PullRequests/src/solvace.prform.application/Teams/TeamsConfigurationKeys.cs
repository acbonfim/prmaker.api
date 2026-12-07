namespace solvace.prform.application.Teams;

/// <summary>
/// Chaves do plugin "Teams Configurations" (0007; 0122 juntou o envio automático). <see cref="WebhookUrl"/> é de cada pessoa
/// (Minhas integrações); as demais são do admin (Configurações → Teams).
/// </summary>
public static class TeamsConfigurationKeys
{
    public const string PluginName = TeamsApprovalService.PluginName;

    public const string WebhookUrl = "WebhookUrl";
    public const string GroupName = "GroupName";
    public const string MessageTitle = "MessageTitle";
    public const string MessageBody = "MessageBody";
    public const string ButtonText = "ButtonText";
    public const string TitleColor = "TitleColor";
    public const string IncludeDescription = "IncludeDescription";
    public const string DescriptionMaxLength = "DescriptionMaxLength";
    /// <summary>0122: cada PR aberto pelo PRMake ganha a sub-tarefa "Pedir aprovação no Teams" (padrão: ligado).</summary>
    public const string ApprovalAutoEnabled = "ApprovalAutoEnabled";
    /// <summary>0122: grupo do Teams (id) do pedido de aprovação — sub-tarefa automática e botão.</summary>
    public const string ApprovalGroupId = "ApprovalGroupId";
}
