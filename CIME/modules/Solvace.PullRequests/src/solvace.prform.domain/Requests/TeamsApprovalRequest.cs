namespace solvace.prform.domain.Requests;

/// <summary>Pede aprovação de um PR do card no grupo do Teams (POST /Teams/approval).</summary>
public class TeamsApprovalRequest
{
    public string CardNumber { get; set; } = string.Empty;

    /// <summary>Id do registro em PullRequestsGithub (o mesmo id da lista de PRs do card).</summary>
    public int PullRequestGithubId { get; set; }

    /// <summary>0122: grupo do Teams (id). Sem ele: o grupo das Configurações → Teams; sem esse, o Workflow pessoal.</summary>
    public int? GroupId { get; set; }
}
