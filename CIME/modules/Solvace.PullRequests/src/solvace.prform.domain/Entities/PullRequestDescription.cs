using System.Text.RegularExpressions;

namespace solvace.prform.domain.Entities;

/// <summary>
/// Regra do PRMake: PR só abre com descrição de verdade (card 79807 — PRs abertos só com <c>AB#&lt;card&gt;</c>). Não conta
/// como descrição: a referência ao card (<c>AB#123</c>), links soltos e a linha em itálico que marca quem pediu
/// (<c>_via ..._</c>).
/// </summary>
public static partial class PullRequestDescription
{
    /// <summary>Letras mínimas do texto que sobra (uma frase curta de verdade).</summary>
    public const int MinLetters = 40;

    public const string MissingMessage =
        "Sem descrição o PR não é aberto. Gere ou escreva a descrição do PR no layout padrão (o que mudou, por quê e como " +
        "validar) e tente de novo — salva no card, ela vale também para os próximos PRs dele.";

    public static bool IsMeaningful(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var rest = MarkLine().Replace(text, " ");
        rest = Url().Replace(rest, " ");
        rest = CardRef().Replace(rest, " ");
        return rest.Count(char.IsLetter) >= MinLetters;
    }

    [GeneratedRegex(@"^\s*_[^\r\n]*_\s*$", RegexOptions.Multiline)]
    private static partial Regex MarkLine();

    [GeneratedRegex(@"https?://\S+", RegexOptions.IgnoreCase)]
    private static partial Regex Url();

    [GeneratedRegex(@"AB#\d+", RegexOptions.IgnoreCase)]
    private static partial Regex CardRef();
}
