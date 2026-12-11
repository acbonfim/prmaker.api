using solvace.github.domain.Responses;

namespace solvace.prform.Mako;

/// <summary>Uma ação do PR na tela: liberada ou não, e por quê (o texto do GitHub em português).</summary>
public sealed record PrActionRule(bool Ok, string? Why = null)
{
    public static readonly PrActionRule Yes = new(true);
    public static PrActionRule No(string why) => new(false, why);
}

/// <summary>
/// Os botões de um PR seguem as regras do GitHub: a proteção da branch (revisão exigida, checks obrigatórios, branch desatualizada),
/// conflitos, rascunho, a permissão de quem clica no repositório e os métodos de merge liberados. Sem a resposta do GitHub
/// (<see cref="RepositoryMergeInfo"/> null), libera e deixa o GitHub decidir na hora.
/// </summary>
public sealed class PrInboxRules
{
    public PrActionRule Approve { get; set; } = PrActionRule.Yes;
    public PrActionRule RequestChanges { get; set; } = PrActionRule.Yes;
    public PrActionRule Comment { get; set; } = PrActionRule.Yes;
    public PrActionRule Merge { get; set; } = PrActionRule.Yes;
    public PrActionRule AutoMerge { get; set; } = PrActionRule.Yes;
    public PrActionRule Close { get; set; } = PrActionRule.Yes;
    /// <summary>Métodos de merge liberados no repositório (merge, squash, rebase) e o padrão de quem clica.</summary>
    public List<string> Methods { get; set; } = ["merge", "squash", "rebase"];
    public string Method { get; set; } = "merge";
    /// <summary>Como o GitHub vê o PR agora (CLEAN, BLOCKED, BEHIND, DIRTY, UNSTABLE, UNKNOWN…) e a decisão de revisão.</summary>
    public string? MergeState { get; set; }
    public string? ReviewDecision { get; set; }
    /// <summary>Uma linha para o chip ("A branch development exige aprovação", "Pronto para mesclar").</summary>
    public string? Summary { get; set; }

    private static readonly string[] Writers = ["ADMIN", "MAINTAIN", "WRITE"];
    private static readonly string[] Ready = ["CLEAN", "UNSTABLE", "HAS_HOOKS"];

    public static PrInboxRules Of(PrInboxItem pr, RepositoryMergeInfo? repo)
    {
        var info = repo is not null && repo.PullRequests.TryGetValue(pr.Number, out var p) ? p : null;
        var permission = repo?.ViewerPermission?.ToUpperInvariant();
        var writer = permission is null || Writers.Contains(permission);
        var state = info?.MergeState?.ToUpperInvariant();
        var decision = info?.ReviewDecision?.ToUpperInvariant();
        var rules = new PrInboxRules { MergeState = state, ReviewDecision = decision };

        var methods = new List<string>();
        if (repo?.MergeCommitAllowed != false) methods.Add("merge");
        if (repo?.SquashMergeAllowed != false) methods.Add("squash");
        if (repo?.RebaseMergeAllowed != false) methods.Add("rebase");
        if (methods.Count == 0) methods.Add("merge");
        rules.Methods = methods;
        rules.Method = repo?.DefaultMethod is { } d && methods.Contains(d) ? d : methods[0];

        rules.Approve = pr.Mine ? PrActionRule.No("O GitHub não deixa aprovar o próprio PR.")
            : pr.Draft ? PrActionRule.No("Rascunho: o GitHub só aceita aprovação depois de \"Ready for review\".")
            : pr.Reviews?.Mine == "APPROVED" ? PrActionRule.No("Você já aprovou este PR.")
            : PrActionRule.Yes;
        rules.RequestChanges = pr.Mine ? PrActionRule.No("O GitHub não deixa pedir mudanças no próprio PR.")
            : pr.Draft ? PrActionRule.No("Rascunho: no GitHub só dá para comentar até sair de rascunho.")
            : PrActionRule.Yes;
        rules.Close = pr.Mine || permission is null || permission != "READ" ? PrActionRule.Yes
            : PrActionRule.No("Só quem abriu o PR ou quem tem permissão de escrita no repositório pode fechar.");

        var blocked = Blocked(pr, state, decision);
        rules.Merge = !writer ? PrActionRule.No("Sem permissão de escrita no repositório — o GitHub não deixa você mesclar.")
            : blocked is not null ? PrActionRule.No(blocked)
            : PrActionRule.Yes;

        rules.AutoMerge = pr.AutoMerge is not null
            ? (writer ? PrActionRule.Yes : PrActionRule.No("Sem permissão de escrita no repositório."))
            : repo?.AutoMergeAllowed == false ? PrActionRule.No("O auto-merge não está liberado neste repositório (no GitHub: Settings → General → Allow auto-merge).")
            : !writer ? PrActionRule.No("Sem permissão de escrita no repositório.")
            : pr.Draft || state == "DRAFT" ? PrActionRule.No("Rascunho: marque como pronto para revisão antes.")
            : state == "DIRTY" ? PrActionRule.No($"Conflitos com {pr.Target} — resolva antes.")
            : state is not null && Ready.Contains(state) ? PrActionRule.No("Já pode mesclar agora — o GitHub só liga o auto-merge quando falta algo (aprovação ou checks).")
            : PrActionRule.Yes;

        rules.Summary = pr.AutoMerge is not null ? "Auto-merge ligado: o GitHub mescla quando as regras forem cumpridas"
            : blocked ?? (state is not null && Ready.Contains(state) ? (state == "UNSTABLE" ? "Pode mesclar (há checks não obrigatórios falhando)" : "Pronto para mesclar") : null);
        return rules;
    }

    /// <summary>Por que o GitHub não deixa mesclar agora — null = pode (ou o GitHub ainda está calculando e decide na hora).</summary>
    private static string? Blocked(PrInboxItem pr, string? state, string? decision)
    {
        if (pr.Draft || state == "DRAFT") return "Rascunho: marque como pronto para revisão antes de mesclar.";
        var needsReview = decision == "REVIEW_REQUIRED" ? $"A branch {pr.Target} exige aprovação antes do merge."
            : decision == "CHANGES_REQUESTED" ? "Há pedido de mudanças pendente — o GitHub só mescla depois de uma nova aprovação."
            : null;
        return state switch
        {
            "DIRTY" => $"Conflitos com {pr.Target} — resolva antes de mesclar.",
            "BEHIND" => $"A branch está desatualizada com {pr.Target} — a regra da branch exige atualizar antes de mesclar.",
            "BLOCKED" => needsReview ?? $"Bloqueado pelas regras da branch {pr.Target} (checks obrigatórios ou aprovações pendentes).",
            null or "UNKNOWN" => needsReview,
            _ => null
        };
    }
}
