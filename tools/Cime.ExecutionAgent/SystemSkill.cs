using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Cime.ExecutionAgent;

/// <summary>
/// Card 80284 (custo): a skill do pedido vai no prompt de sistema (<c>--append-system-prompt-file</c>) em vez de o Claude ler
/// o SKILL.md com <c>cat</c> — o de 77 KB do especialista virava arquivo salvo pelo Claude Code e era lido de novo, inteiro e
/// em trecho (três voltas, ~28 mil tokens relidos em toda chamada seguinte). No prompt de sistema ele entra uma vez, no cache.
/// O hook SessionStart (que atualiza as skills) roda depois do prompt de sistema montado: o executor atualiza antes.
/// </summary>
public static partial class SystemSkill
{
    private static readonly ConcurrentDictionary<string, DateTimeOffset> Updated = new();
    private static readonly TimeSpan UpdateEvery = TimeSpan.FromMinutes(10);

    public static string PathOf(string skill) => Path.Combine(Paths.ClaudeHome, "skills", skill, "SKILL.md");

    public static bool ValidName(string? skill) => skill is not null && SkillName().IsMatch(skill);

    /// <summary>Caminho do SKILL.md em dia (atualiza no máximo a cada 10 min; falta → instala); null = não deu.</summary>
    public static async Task<string?> EnsureAsync(string skill, CancellationToken ct)
    {
        if (!ValidName(skill)) return null;
        var file = PathOf(skill);
        var now = DateTimeOffset.UtcNow;
        if (!File.Exists(file) || !Updated.TryGetValue(skill, out var at) || now - at >= UpdateEvery)
        {
            var tool = Path.Combine(Paths.ClaudeHome, "skills", ".prmake", "prmake-skills.sh");
            if (File.Exists(tool) && Shell.Bash() is { } bash)
            {
                var (code, output) = await Shell.RunAsync(bash, [tool, "update", "--quiet", skill], timeout: TimeSpan.FromSeconds(90), ct: ct);
                if (code != 0) Log.Warn($"skill {skill}: atualização falhou ({code}): {output.Split('\n').LastOrDefault()}");
            }
            Updated[skill] = now;
        }
        return File.Exists(file) ? file : null;
    }

    /// <summary>Sem o arquivo: o prompt manda ler o SKILL.md (o servidor disse que ele estaria no prompt de sistema).</summary>
    public static string Fallback(string skill) =>
        $"\n\n(Atencao: as instrucoes da skill {skill} NAO vieram no prompt de sistema desta maquina — leia com " +
        $"`cat ~/.claude/skills/{skill}/SKILL.md` (Bash) antes de comecar e siga-as.)";

    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{0,59}$")]
    private static partial Regex SkillName();
}
