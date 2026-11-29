using System.Text.Json;
using System.Text.RegularExpressions;

namespace solvace.prform.Execution;

/// <summary>
/// 0110: repositórios gerenciados pelo executor — o que a máquina precisa saber para clonar sozinha o que falta no mapa
/// dela (<c>~/.prmake/repos.json</c>): organização e host do GitHub, os padrões de repositório do <c>BranchStrategy</c>
/// (só o que casa com eles é clonado sob demanda) e a lista de clones adiantados (<c>ManagedRepositoriesPrefetch</c>).
/// Nada de segredo aqui: o token vai só pelo <c>ExecutionWorker/git-credential</c>, para a credencial do executor.
/// </summary>
public static partial class ManagedRepositories
{
    /// <summary>Nome de repositório aceito (<c>repo</c> ou <c>owner/repo</c>), sem caminho nem ponto no início.</summary>
    [GeneratedRegex(@"^([A-Za-z0-9][A-Za-z0-9-]{0,38}/)?[A-Za-z0-9_][A-Za-z0-9._-]{0,99}$")]
    private static partial Regex NameRegex();

    public static bool IsValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && NameRegex().IsMatch(name.Trim()) && !name.Contains("..", StringComparison.Ordinal);

    /// <summary>Lista do admin (vírgula, ponto e vírgula, linha ou JSON <c>["a","b"]</c>) → nomes válidos, sem repetir.</summary>
    public static List<string> ParsePrefetch(string? value)
    {
        var raw = new List<string>();
        var text = value?.Trim() ?? string.Empty;
        if (text.StartsWith('['))
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                foreach (var item in doc.RootElement.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.String) raw.Add(item.GetString()!);
                    else if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String)
                        raw.Add(n.GetString()!);
            }
            catch (JsonException)
            {
                // não é JSON: cai na lista separada
            }
        }
        if (raw.Count == 0)
            raw.AddRange(text.Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return raw.Select(r => r.Trim()).Where(IsValidName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Padrões <c>{match, kind}</c> do <c>BranchStrategy.repositories</c> (JSON objeto ou texto com JSON).</summary>
    public static List<ManagedRepositoryPattern> ParsePatterns(string? branchStrategy)
    {
        var result = new List<ManagedRepositoryPattern>();
        if (string.IsNullOrWhiteSpace(branchStrategy)) return result;
        try
        {
            using var doc = JsonDocument.Parse(branchStrategy);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.String && root.GetString() is { } inner)
                return ParsePatterns(inner);
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("repositories", out var repos) || repos.ValueKind != JsonValueKind.Array)
                return result;
            foreach (var r in repos.EnumerateArray())
            {
                if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("match", out var m) || m.ValueKind != JsonValueKind.String) continue;
                var match = m.GetString()!.Trim();
                if (match.Length == 0) continue;
                var kind = r.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
                result.Add(new ManagedRepositoryPattern { Match = match, Kind = kind });
            }
        }
        catch (JsonException)
        {
            // configuração inválida: sem padrões (o executor não clona nada sob demanda)
        }
        return result;
    }

    /// <summary>Endereço web do GitHub a partir da base da API REST (api.github.com → https://github.com; Enterprise → o host).</summary>
    public static string WebBase(Uri? apiBase)
    {
        if (apiBase is null || string.Equals(apiBase.Host, "api.github.com", StringComparison.OrdinalIgnoreCase))
            return "https://github.com";
        return $"{apiBase.Scheme}://{apiBase.Authority}";
    }
}

public sealed class ManagedRepositoryPattern
{
    public string Match { get; set; } = string.Empty;
    public string? Kind { get; set; }
}

/// <summary>0110: <c>GET ExecutionWorker/repositories</c> — sem segredo.</summary>
public sealed class ManagedRepositoriesResponse
{
    /// <summary>Organização/dono dos repositórios no GitHub (Owner da integração do GitHub); null = não configurado.</summary>
    public string? Owner { get; set; }
    /// <summary>Endereço web do GitHub (clone por HTTPS: <c>{host}/{owner}/{repo}.git</c>).</summary>
    public string Host { get; set; } = "https://github.com";
    /// <summary>Clones adiantados (vazio = nenhum).</summary>
    public List<string> Prefetch { get; set; } = [];
    /// <summary>Padrões do BranchStrategy: só o que casa com eles é clonado sob demanda.</summary>
    public List<ManagedRepositoryPattern> Patterns { get; set; } = [];
    /// <summary>A pessoa tem o GitHub conectado no PRMake (o executor pode pedir o token para o git, se o dela não servir).</summary>
    public bool GitHubConnected { get; set; }
}

/// <summary>0110: <c>POST ExecutionWorker/git-credential</c> — o token do GitHub do DONO do executor, só para o git da máquina dele.</summary>
public sealed class ExecutorGitCredentialResponse
{
    public string Token { get; set; } = string.Empty;
    public string? Login { get; set; }
    public string? Method { get; set; }
}
