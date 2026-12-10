using System.Text.Json;
using System.Text.RegularExpressions;

namespace solvace.executionplans.domain.Entities;

/// <summary>
/// 0050: uma atividade do Claude numa execução ("Consultando o banco", "Lendo Foo.cs") — o executor monta o rótulo a
/// partir do <c>tool_use</c> do stream e nunca manda o comando cru; aqui ainda cortamos e descartamos o que parecer
/// segredo (defesa em profundidade: a tela de quem acompanha o card mostra o rótulo).
/// Sessão ao vivo: <see cref="Detail"/> traz o complemento (a descrição que o Claude deu ao comando, o trecho lido, o
/// resto do que ele escreveu) e o histórico guarda as últimas <see cref="MaxRecent"/> — a tela se aproxima do Claude Code.
/// </summary>
public sealed partial class ExecutionActivity
{
    public const int MaxLabelLength = 120;
    public const int MaxToolLength = 60;
    public const int MaxDetailLength = 400;
    public const int MaxRecent = 40;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string Label { get; set; } = string.Empty;
    /// <summary>Ferramenta de origem (Bash, Read, Grep, mcp__prmake__…) — o ícone da tela.</summary>
    public string? Tool { get; set; }
    /// <summary>Complemento opcional do rótulo; segredo descarta só o complemento.</summary>
    public string? Detail { get; set; }
    public DateTimeOffset At { get; set; }

    /// <summary>Rótulo limpo, ou null quando não sobra nada aproveitável (vazio ou com cara de segredo).</summary>
    public ExecutionActivity? Normalize()
    {
        var label = Regex.Replace(Label ?? string.Empty, @"\s+", " ").Trim();
        if (label.Length == 0 || LooksSecret(label)) return null;
        if (label.Length > MaxLabelLength) label = label[..(MaxLabelLength - 1)] + "…";
        var tool = Tool?.Trim();
        if (string.IsNullOrEmpty(tool)) tool = null;
        else if (tool.Length > MaxToolLength) tool = tool[..MaxToolLength];
        var detail = Regex.Replace(Detail ?? string.Empty, @"\s+", " ").Trim();
        if (detail.Length == 0 || LooksSecret(detail)) detail = null;
        else if (detail.Length > MaxDetailLength) detail = detail[..(MaxDetailLength - 1)] + "…";
        return new ExecutionActivity { Label = label, Tool = tool, Detail = detail, At = At.ToUniversalTime() };
    }

    public static bool LooksSecret(string text) => SecretPattern().IsMatch(text);

    public static string Serialize(IEnumerable<ExecutionActivity> items) => JsonSerializer.Serialize(items, Json);

    public static List<ExecutionActivity> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<ExecutionActivity>>(json, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    // senha/token/connection string/-p<senha> do mysql/psql/sqlcmd, chaves de API.
    [GeneratedRegex(@"(?ix)
        (pass(word)?|pwd|secret|token|api[-_]?key|bearer|authorization)\s*[=:]
      | \b(server|host|data\s+source|user\s+id|uid)\s*=\s*[^;\s]+\s*;
      | (^|\s)-p\S+
      | \bPGPASSWORD\b | \bMYSQL_PWD\b
      | \b(sk|ghp|gho|xox[abp])[-_][A-Za-z0-9_-]{10,}
      | \beyJ[A-Za-z0-9_-]{10,}\.
    ")]
    private static partial Regex SecretPattern();
}
