using System.Text.RegularExpressions;

namespace solvace.executionplans.domain.Entities;

/// <summary>
/// Card 79047: mensagem ao especialista que pede DIAGNÓSTICO (nok, erro, "por que", investigar, reproduzir...) sobe sozinha
/// para "investigar a fundo" (esforço maior, tempo maior; o modelo de investigação só quando a pessoa marca) — sem a pessoa
/// marcar. Conversa simples segue rápida. "bug" sozinho não conta (card 80284): num card de bug a palavra aparece em toda
/// conversa ("se não é um bug...").
/// </summary>
public static partial class DiagnosisIntent
{
    [GeneratedRegex(
        @"\b(nok|n[ãa]o\s+(funciona|abre|carrega|aparece|salva|consegu\w*|encontr\w*)|erro\w*|error|exception|falh\w+|quebr\w+|ca(iu|indo|i\s+(no|na|para|depois))|" +
        @"por\s*qu[eê]|porque\s+n[ãa]o|investig\w*|diagn[oó]st\w*|causa(\s+raiz)?|root\s*cause|reproduz\w*|analis\w+\s+(o|a|os|as)\s+(nok|erro|falha|problema)|" +
        @"travad\w*|lent(o|a|id\w*)\b|timeout|\b[45]\d\d\b|sess[ãa]o\s+(cai|caiu|expira\w*)|deslog\w*)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    public static bool Matches(string? text) => !string.IsNullOrWhiteSpace(text) && Pattern().IsMatch(text);
}
