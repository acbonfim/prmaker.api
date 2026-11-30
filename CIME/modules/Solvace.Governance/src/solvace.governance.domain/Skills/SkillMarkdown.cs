using System.Text;
using System.Text.RegularExpressions;
using solvace.governance.domain.Entities;

namespace solvace.governance.domain.Skills;

/// <summary>Seção de um markdown de skill: do título até o próximo título de nível igual ou maior (subseções inclusas).</summary>
/// <param name="Start">Início da linha do título.</param>
/// <param name="BodyStart">Início do corpo (depois da linha do título).</param>
/// <param name="End">Fim da seção (início do próximo título de nível ≤, ou o fim do texto).</param>
/// <param name="Line">Linha do título (1 = primeira).</param>
public sealed record SkillSection(string Heading, int Level, int Start, int BodyStart, int End, int Line);

/// <summary>Ajuste a aplicar num arquivo da skill (vem de um <see cref="GovernanceSkillOverride"/> ativo).</summary>
public sealed record SkillPatch(long Id, string Mode, string Heading, string Text, int Revision);

/// <summary>Resultado de aplicar os ajustes: o texto vigente e os ajustes cuja seção não existe mais (viraram orientação no fim).</summary>
public sealed record SkillApplyResult(string Text, IReadOnlyList<long> Missing);

/// <summary>
/// 0112: leitura das seções de um markdown de skill e aplicação dos ajustes da governança. Títulos (<c>#</c> a <c>####</c>)
/// só fora de blocos de código (<c>```</c>/<c>~~~</c>) — comentário de shell dentro de bloco não é título.
/// </summary>
public static partial class SkillMarkdown
{
    /// <summary>Marca no texto vigente de onde veio o ajuste (o Claude e quem lê a skill instalada sabem que é da governança).</summary>
    public static string Marker(SkillPatch p) => $"<!-- governança do PRMake: ajuste A{p.Id} (revisão {p.Revision}) -->";

    public static List<SkillSection> Sections(string markdown)
    {
        var text = markdown ?? string.Empty;
        var heads = new List<(string Heading, int Level, int Start, int BodyStart, int Line)>();
        var fence = false;
        var pos = 0;
        var line = 0;
        while (pos < text.Length)
        {
            var nl = text.IndexOf('\n', pos);
            var end = nl < 0 ? text.Length : nl + 1;
            var raw = text[pos..(nl < 0 ? text.Length : nl)].TrimEnd('\r');
            line++;
            var trimmed = raw.TrimStart();
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
                fence = !fence;
            else if (!fence && HeadingPattern().Match(raw) is { Success: true } m)
                heads.Add((m.Groups[2].Value.Trim(), m.Groups[1].Value.Length, pos, end, line));
            pos = end;
        }

        var sections = new List<SkillSection>(heads.Count);
        for (var i = 0; i < heads.Count; i++)
        {
            var h = heads[i];
            var stop = text.Length;
            for (var j = i + 1; j < heads.Count; j++)
                if (heads[j].Level <= h.Level) { stop = heads[j].Start; break; }
            sections.Add(new SkillSection(h.Heading, h.Level, h.Start, h.BodyStart, stop, h.Line));
        }
        return sections;
    }

    /// <summary>Seção pelo título: igual (sem espaços nas pontas) e, se não achar, sem acento/caixa/espaços repetidos.</summary>
    public static SkillSection? Find(string markdown, string? heading)
    {
        if (string.IsNullOrWhiteSpace(heading)) return null;
        var wanted = heading.Trim().TrimStart('#').Trim();
        var all = Sections(markdown);
        return all.FirstOrDefault(s => s.Heading == wanted)
               ?? all.FirstOrDefault(s => Normalize(s.Heading) == Normalize(wanted));
    }

    public static string Body(string markdown, SkillSection section) => markdown[section.BodyStart..section.End].Trim('\n', '\r');

    /// <summary>
    /// Aplica os ajustes: <c>replace</c> troca o corpo da seção (o título fica), <c>append</c> acrescenta no fim da seção e
    /// <c>add</c> cria a seção <c>## título</c> no fim do arquivo. Seção que não existe mais (deploy mudou o título) vira
    /// orientação no fim, com aviso — o ajuste não se perde.
    /// </summary>
    public static SkillApplyResult Apply(string markdown, IEnumerable<SkillPatch> patches)
    {
        var text = markdown ?? string.Empty;
        var missing = new List<long>();
        var tail = new List<string>();
        var ordered = patches.OrderBy(p => p.Mode == SkillOverrideMode.Replace ? 0 : p.Mode == SkillOverrideMode.Append ? 1 : 2).ThenBy(p => p.Id);
        foreach (var p in ordered)
        {
            var body = p.Text.Trim('\n', '\r');
            if (p.Mode == SkillOverrideMode.Add)
            {
                tail.Add($"## {p.Heading}\n\n{Marker(p)}\n\n{body}\n");
                continue;
            }
            var section = Find(text, p.Heading);
            if (section is null)
            {
                missing.Add(p.Id);
                tail.Add($"## {p.Heading} (ajuste da governança — a seção original não existe mais nesta versão)\n\n{Marker(p)}\n\n{body}\n");
                continue;
            }
            var current = text[section.BodyStart..section.End];
            var replacement = p.Mode == SkillOverrideMode.Replace
                ? $"\n{Marker(p)}\n\n{body}\n\n"
                : $"{current.TrimEnd('\n', '\r')}\n\n{Marker(p)}\n\n{body}\n\n";
            text = text[..section.BodyStart] + replacement + text[section.End..];
        }
        if (tail.Count > 0)
        {
            var sb = new StringBuilder(text.TrimEnd('\n', '\r'));
            foreach (var t in tail)
                sb.Append("\n\n").Append(t.TrimEnd('\n'));
            sb.Append('\n');
            text = sb.ToString();
        }
        return new SkillApplyResult(text, missing);
    }

    private static string Normalize(string heading) =>
        Spaces().Replace(GovernanceLesson.Fold(heading.Replace('`', ' ')), " ").Trim();

    [GeneratedRegex(@"^(#{1,4})\s+(\S.*)$")]
    private static partial Regex HeadingPattern();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
