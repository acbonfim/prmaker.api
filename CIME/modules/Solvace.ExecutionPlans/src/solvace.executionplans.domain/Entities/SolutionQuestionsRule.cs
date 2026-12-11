using System.Globalization;
using System.Text;

namespace solvace.executionplans.domain.Entities;

/// <summary>
/// Card 80291: as perguntas de <c>propor-solucoes</c> que não podem faltar — a análise perguntou só a solução e o plano de correção
/// nasceu sem a classificação confirmada e sem a escolha dos itens de trabalho. Valem as da rodada junto com as anteriores ainda
/// de pé (abertas ou respondidas, nem canceladas nem substituídas), então uma nova rodada que só revisa a solução passa.
/// <list type="bullet">
/// <item>Bug e US: "Como seguir com os itens de trabalho..." com a opção <c>Criar os itens e iniciar agora</c> (card 77988).</item>
/// <item>Bug (<c>analisar-bug</c>): fechamento + a classificação sugerida (o Ready for QA exige classificação e Bug Type).</item>
/// </list>
/// </summary>
public static class SolutionQuestionsRule
{
    public const string StepKey = "propor-solucoes";
    public const string BugPlanKind = "analisar-bug";
    public const string ItemsOption = "Criar os itens e iniciar agora";

    /// <summary>O que falta perguntar em <c>propor-solucoes</c> (vazio = nada).</summary>
    /// <param name="planKind">Kind do plano de análise (<c>analisar-bug</c>, <c>analisar-us</c>...).</param>
    /// <param name="questions">Perguntas da etapa: as de pé e as novas.</param>
    public static IReadOnlyList<string> Missing(string? planKind, IEnumerable<(string Text, IEnumerable<(string Label, string? Description)> Options)> questions)
    {
        var list = questions.Select(q => (Text: Fold(q.Text), Options: q.Options.Select(o => (Label: Fold(o.Label), Description: Fold(o.Description))).ToList()))
            .ToList();
        var missing = new List<string>();
        var items = Fold(ItemsOption);
        if (!list.Any(q => q.Options.Any(o => o.Label.StartsWith(items, StringComparison.Ordinal))))
            missing.Add("itens de trabalho — sempre a ÚLTIMA pergunta, \"Como seguir com os itens de trabalho da correção?\", com exatamente as opções " +
                        "`Criar os itens e iniciar agora` · `Criar os itens sem iniciar` · `Nao criar itens agora`");
        if (string.Equals(planKind?.Trim(), BugPlanKind, StringComparison.OrdinalIgnoreCase)
            && !list.Any(q => q.Text.Contains("classifica", StringComparison.Ordinal)
                              || q.Options.Any(o => o.Label.Contains("classifica", StringComparison.Ordinal) || o.Description.Contains("classifica", StringComparison.Ordinal))))
            missing.Add("fechamento e classificação — pode mover o card ao final (estados/áreas do `devops <card> config`, mais \"Nao mover\") e a " +
                        "classificação sugerida (uma das opções de `devops <card> classifications`, com o motivo) está certa?");
        return missing;
    }

    public static string RefusalText(IReadOnlyList<string> missing) =>
        "Faltam perguntas obrigatórias em propor-solucoes (passo 6 — `ref.sh correcao 6`, leia a seção inteira): " +
        string.Join("; ", missing.Select((m, i) => $"({i + 1}) {m}")) +
        ". Mande-as junto com as desta rodada no mesmo prmake_ask (as anteriores de pé continuam valendo).";

    private static string Fold(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var sb = new StringBuilder(text.Length);
        foreach (var c in text.Trim().Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }
}
