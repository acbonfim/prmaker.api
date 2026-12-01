using System.Text.Json;
using System.Text.RegularExpressions;

namespace solvace.governance.domain.Flows;

/// <summary>Tipos de fluxo da 0113 (a sub-aba Fluxos agrupa por eles).</summary>
public static class FlowType
{
    public const string Bug = "bug";
    public const string Us = "us";
    public const string Rca = "rca";

    public static readonly IReadOnlyList<string> All = [Bug, Us, Rca];

    public static string Label(string type) => type switch { Bug => "Bug", Us => "US", Rca => "RCA", _ => type };
}

/// <summary>Quem faz a etapa no fluxo: o Claude, a pessoa ou o PRMake sozinho (merge, Dev Test in QA, mapear o deploy).</summary>
public static class FlowExecutor
{
    public const string Claude = "claude";
    public const string User = "user";
    public const string Auto = "auto";

    public static readonly IReadOnlySet<string> All = new HashSet<string> { Claude, User, Auto };
}

/// <summary>Tipo da etapa — o mesmo do plano (o chamado destrava pela resolução, o PR pelo merge).</summary>
public static class FlowStageKind
{
    public static readonly IReadOnlySet<string> All = new HashSet<string> { "task", "code", "pr", "ticket", "question", "validation" };
}

/// <summary>Uma etapa do fluxo conhecido. <see cref="Key"/> é a chave da etapa no plano e pode ter <c>*</c> (<c>chamado-*</c>).</summary>
public sealed record FlowStage
{
    public string Key { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Kind { get; init; } = "task";
    public string Executor { get; init; } = FlowExecutor.Claude;
    /// <summary>O que destrava/conclui a etapa ("sai quando").</summary>
    public string? Unblock { get; init; }
    /// <summary>Estado do card no DevOps quando a etapa acontece (ex.: Dev Test in QA, Ready for QA).</summary>
    public string? DevopsState { get; init; }
    public bool Optional { get; init; }
    public string? Notes { get; init; }
}

/// <summary>Desvio conhecido: o que fazer quando o caso sai do normal (ex.: script recusado no chamado).</summary>
public sealed record FlowDetour
{
    public string When { get; init; } = string.Empty;
    public string Then { get; init; } = string.Empty;
}

/// <summary>
/// 0113: um fluxo conhecido (Bug por tipo de solução, US, RCA) — as etapas em ordem, quem faz, o que destrava cada espera,
/// os desvios conhecidos e o fechamento. O padrão está em <see cref="KnownFlows"/>; a governança personaliza sem deploy.
/// </summary>
public sealed partial record FlowDefinition
{
    public const int MaxStages = 30;
    public const int MaxDetours = 30;
    public const int MaxText = 2000;
    public const int MaxTitle = 200;

    public string Key { get; init; } = string.Empty;
    public string Type { get; init; } = FlowType.Bug;
    public string Title { get; init; } = string.Empty;
    /// <summary>Quando o fluxo vale (texto para pessoa e para o Claude).</summary>
    public string When { get; init; } = string.Empty;
    /// <summary>Sinais que apontam o fluxo (classificação, tipo de card, palavras do título).</summary>
    public List<string> Signals { get; init; } = [];
    public List<FlowStage> Stages { get; init; } = [];
    public List<FlowDetour> Detours { get; init; } = [];
    /// <summary>Como o card fecha (estado final no DevOps, classificação).</summary>
    public string? Closing { get; init; }

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static FlowDefinition FromJson(string json) =>
        JsonSerializer.Deserialize<FlowDefinition>(json, Json) ?? throw new DomainException("Fluxo vazio.");

    public static bool IsValidKey(string? key) => key is not null && KeyPattern().IsMatch(key);

    /// <summary>Confere e devolve o fluxo limpo (espaços, minúsculas nas chaves). A chave do fluxo vem de quem chama.</summary>
    public FlowDefinition Normalized(string key)
    {
        var k = (key ?? string.Empty).Trim().ToLowerInvariant();
        if (!IsValidKey(k))
            throw new DomainException($"Chave de fluxo inválida: '{key}' (minúsculas, números e hífen, ex.: bug-script-chamado).");
        var type = (Type ?? string.Empty).Trim().ToLowerInvariant();
        if (!FlowType.All.Contains(type))
            throw new DomainException($"Tipo de fluxo inválido: '{Type}' (bug, us ou rca).");
        var title = Text(Title, MaxTitle) ?? throw new DomainException("Informe o título do fluxo.");
        var when = Text(When, MaxText) ?? throw new DomainException("Diga quando o fluxo vale (ex.: dados apagados por engano, restaurados por script via chamado).");
        if ((Stages ?? []).Count == 0)
            throw new DomainException("O fluxo precisa de pelo menos uma etapa.");
        if (Stages!.Count > MaxStages)
            throw new DomainException($"Fluxo com etapas demais ({Stages.Count}; o máximo é {MaxStages}).");
        if ((Detours ?? []).Count > MaxDetours)
            throw new DomainException($"Desvios demais ({Detours!.Count}; o máximo é {MaxDetours}).");

        var stages = new List<FlowStage>();
        foreach (var (s, i) in Stages.Select((s, i) => (s, i + 1)))
        {
            var sk = (s.Key ?? string.Empty).Trim().ToLowerInvariant();
            if (!StageKeyPattern().IsMatch(sk))
                throw new DomainException($"Etapa {i}: chave inválida '{s.Key}' (minúsculas, números, hífen e * — ex.: chamado-*).");
            if (stages.Any(x => x.Key == sk))
                throw new DomainException($"Etapa {i}: a chave '{sk}' já existe no fluxo.");
            var kind = (s.Kind ?? "task").Trim().ToLowerInvariant();
            if (!FlowStageKind.All.Contains(kind))
                throw new DomainException($"Etapa {i} ({sk}): tipo inválido '{s.Kind}' (task, code, pr, ticket, question ou validation).");
            var executor = (s.Executor ?? FlowExecutor.Claude).Trim().ToLowerInvariant();
            if (!FlowExecutor.All.Contains(executor))
                throw new DomainException($"Etapa {i} ({sk}): quem faz inválido '{s.Executor}' (claude, user ou auto).");
            stages.Add(new FlowStage
            {
                Key = sk, Kind = kind, Executor = executor, Optional = s.Optional,
                Title = Text(s.Title, MaxTitle) ?? throw new DomainException($"Etapa {i} ({sk}): informe o título."),
                Unblock = Text(s.Unblock, MaxText), DevopsState = Text(s.DevopsState, MaxTitle), Notes = Text(s.Notes, MaxText),
            });
        }
        var detours = (Detours ?? []).Select((d, i) => new FlowDetour
        {
            When = Text(d.When, MaxText) ?? throw new DomainException($"Desvio {i + 1}: diga quando acontece."),
            Then = Text(d.Then, MaxText) ?? throw new DomainException($"Desvio {i + 1}: diga o que fazer."),
        }).ToList();
        var signals = (Signals ?? []).Select(x => Text(x, MaxTitle)).Where(x => x is not null).Select(x => x!).Distinct().ToList();
        var all = string.Join('\n', new[] { title, when, Closing ?? string.Empty }.Concat(stages.Select(s => $"{s.Unblock}\n{s.Notes}"))
            .Concat(detours.Select(d => $"{d.When}\n{d.Then}")));
        if (Entities.GovernanceLesson.LoosensFixedRules(all))
            throw new DomainException("O fluxo não pode liberar o que as regras fixas proíbem (mesclar/aprovar PR, senha, gravar fora do PRMake).");

        return this with
        {
            Key = k, Type = type, Title = title, When = when, Signals = signals, Stages = stages, Detours = detours,
            Closing = Text(Closing, MaxText),
        };
    }

    /// <summary>A etapa do fluxo que corresponde à chave de uma etapa do plano (<c>chamado-*</c> casa <c>chamado-restaurar-rnc</c>).</summary>
    public FlowStage? StageFor(string stepKey)
    {
        var key = (stepKey ?? string.Empty).Trim().ToLowerInvariant();
        return Stages.FirstOrDefault(s => s.Key == key)
               ?? Stages.FirstOrDefault(s => s.Key.EndsWith('*') && key.StartsWith(s.Key[..^1], StringComparison.Ordinal));
    }

    private static string? Text(string? value, int max)
    {
        var t = value?.Replace("\r\n", "\n").Trim();
        if (string.IsNullOrEmpty(t)) return null;
        if (t.Length > max) throw new DomainException($"Texto grande demais ({t.Length} caracteres; o máximo é {max}): \"{t[..40]}…\"");
        return t;
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,59}$")]
    private static partial Regex KeyPattern();

    [GeneratedRegex("^[a-z0-9][a-z0-9*-]{0,59}$")]
    private static partial Regex StageKeyPattern();
}
