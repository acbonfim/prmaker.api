using System.ComponentModel;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.github.application.Contract;
using solvace.github.domain.Responses;
using solvace.prform.application.UserIntegrations;
using solvace.prform.domain.Extensions;
using solvace.prform.Skills;

namespace solvace.prform.Execution;

/// <summary>
/// 0115: código pelo GitHub do PRMake, com a integração do GitHub de quem pediu — buscar, ler linhas de um arquivo e gravar
/// a fotografia do trecho citado (capturada pelo servidor). É o caminho do perfil de gestão (sem clone na máquina) e vale para
/// qualquer perfil. Só leitura no GitHub; a fotografia gravada pelo especialista (token do caso) fica no card como da
/// conversa (o <c>/clear</c> apaga; item/plano que a cita a promove).
/// </summary>
[McpServerToolType]
public class GitHubCodeMcpTools(
    IServiceProvider services,
    IExecutionPlanApplication plans,
    IPluginConfigurationResolver resolver,
    IHttpContextAccessor http,
    solvace.timeline.application.Contracts.IUserRepository users)
{
    private const int MaxReadLines = 400;
    private const int MaxFindHits = 40;
    private const int DefaultContext = 30;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    [McpServerTool(Name = "prmake_github_search", ReadOnly = true)]
    [Description("0115: busca codigo no GitHub (branch padrao) com a integracao do GitHub de quem pediu — sem clone na maquina. " +
                 "Use DEPOIS da Base Solvace (o 'Onde:' do item da engenharia reversa ja diz o arquivo): aqui so para achar o arquivo " +
                 "quando a Base nao diz. Volta caminho + trechos (sem numero de linha: leia com prmake_github_file, find=<termo>).")]
    public Task<string> Search(string card,
        [Description("O que procurar (termos; aspas para frase exata; qualificadores do GitHub como extension:ts, path:src/ valem)")] string query,
        [Description("Repositorio (ex.: edv-solvace, revamp_separado); vazio = todos da organizacao")] string? repository = null,
        [Description("Maximo de resultados (1-30, padrao 10)")] int max = 10,
        CancellationToken ct = default) => Safe(async () =>
    {
        Card(card);
        var hits = await GitHub().SearchCodeAsync(repository, query, max, ct);
        if (hits.Count == 0) return "Nada encontrado (a busca do GitHub so olha a branch padrao e ignora arquivos grandes).";
        return JsonSerializer.Serialize(hits, Json);
    });

    [McpServerTool(Name = "prmake_github_file", ReadOnly = true)]
    [Description("0115: le linhas de um arquivo no GitHub (numa branch ou commit; padrao: a branch padrao) com a integracao do GitHub " +
                 "de quem pediu — sem clone na maquina. Linhas numeradas (ate 400 por vez). find=<termo> lista as linhas que contem o " +
                 "termo (com o numero) para achar o trecho. Para citar o trecho na resposta, grave a fotografia com prmake_github_code_ref.")]
    public Task<string> File(string card,
        [Description("Repositorio (ex.: edv-solvace)")] string repository,
        [Description("Caminho do arquivo no repositorio")] string path,
        [Description("Branch ou commit (padrao: a branch padrao do repositorio; diga qual na resposta)")] string? branch = null,
        [Description("Primeira linha (padrao 1)")] int? startLine = null,
        [Description("Ultima linha (padrao: start + 199)")] int? endLine = null,
        [Description("Termo para listar as linhas que o contem (ignora maiusculas)")] string? find = null,
        CancellationToken ct = default) => Safe(async () =>
    {
        Card(card);
        var file = await GitHub().GetFileAsync(repository, path, branch, ct);
        var lines = SplitLines(file.Text);
        var sb = new StringBuilder();
        sb.AppendLine($"{file.Repository}:{file.Path} @ {file.Ref} ({Short(file.CommitSha)}) — {lines.Count} linhas");
        if (!string.IsNullOrWhiteSpace(find))
        {
            var term = find.Trim();
            var hits = lines.Select((text, i) => (text, n: i + 1))
                .Where(l => l.text.Contains(term, StringComparison.OrdinalIgnoreCase)).Take(MaxFindHits).ToList();
            if (hits.Count == 0) sb.AppendLine($"Nenhuma linha com \"{term}\".");
            foreach (var (text, n) in hits) sb.AppendLine($"{n,6}  {Clip(text)}");
            return sb.ToString();
        }
        var start = Math.Max(1, startLine ?? 1);
        var end = Math.Min(lines.Count, endLine ?? start + 199);
        if (start > lines.Count) throw new McpException($"O arquivo tem {lines.Count} linhas.");
        if (end - start + 1 > MaxReadLines) end = start + MaxReadLines - 1;
        for (var n = start; n <= end; n++) sb.AppendLine($"{n,6}  {Clip(lines[n - 1])}");
        if (end < lines.Count) sb.AppendLine($"… (continua; leia startLine={end + 1})");
        return sb.ToString();
    });

    [McpServerTool(Name = "prmake_github_code_ref")]
    [Description("0115: grava a FOTOGRAFIA de um trecho de codigo lido no GitHub (o servidor le o arquivo no commit da branch com a " +
                 "integracao do GitHub de quem pediu: foco startLine-endLine + contexto). Use antes de citar codigo na conversa — a " +
                 "resposta com caminho:linhas sem fotografia e recusada. Cite com [caminho:linhas](ref:<reference>). Funciona em card e " +
                 "em epico (E<n>); no especialista, a fotografia e da conversa (o /clear apaga; item/plano que a cita a mantem). " +
                 "Perfil dev com o repositorio na maquina pode usar prmake-plan.sh coderef — mesmo resultado.")]
    public Task<string> CodeRef(string card,
        [Description("Id da fotografia (slug minusculo: opl-office-accept); o texto cita [texto](ref:opl-office-accept)")] string reference,
        [Description("Repositorio (ex.: edv-solvace)")] string repository,
        [Description("Caminho do arquivo no repositorio")] string path,
        [Description("Primeira linha do foco")] int startLine,
        [Description("Ultima linha do foco (padrao: startLine)")] int? endLine = null,
        [Description("Branch ou commit (padrao: a branch padrao do repositorio)")] string? branch = null,
        [Description("Titulo curto (opcional)")] string? title = null,
        [Description("Por que o trecho importa (1-3 frases, opcional)")] string? why = null,
        [Description("read (padrao) | suspect")] string? change = null,
        CancellationToken ct = default) => Safe(async () =>
    {
        var c = Card(card);
        var kind = string.IsNullOrWhiteSpace(change) ? ExecutionCodeChange.Read : change.Trim().ToLowerInvariant();
        if (kind is not (ExecutionCodeChange.Read or ExecutionCodeChange.Suspect))
            throw new McpException("Aqui so read ou suspect — mudanca proposta (change/create/remove) vai pelo prmake-plan.sh coderef --after no worktree.");
        var file = await GitHub().GetFileAsync(repository, path, branch, ct);
        var capture = Capture(file, startLine, endLine ?? startLine, await ContextLinesAsync(ct), kind, title, why);
        // 0116: no especialista, a fotografia é da conversa do token (a principal ou uma a mais).
        var conversation = CaseClaims.SpecialistOf(User) is not null ? CaseClaims.ChatOf(User) ?? c : null;
        var saved = await plans.SaveCardCodeRefAsync(c, reference, capture, await ActorAsync(ct), ct, conversation);
        return JsonSerializer.Serialize(new
        {
            saved.Ref, saved.Repository, saved.Path, saved.StartLine, saved.EndLine, saved.Branch, CommitSha = Short(saved.CommitSha),
            Cite = $"[{saved.Path}:{(saved.StartLine == saved.EndLine ? $"{saved.StartLine}" : $"{saved.StartLine}-{saved.EndLine}")}](ref:{saved.Ref})",
            Conversation = conversation
        }, Json);
    });

    /// <summary>
    /// Fotografia a partir do arquivo lido: foco ± contexto, até 600 linhas e 64 KB (o contexto encolhe antes do foco) — a
    /// mesma regra do <c>coderef.py snapshot</c>. Público para teste.
    /// </summary>
    public static ExecutionCodeCapture Capture(GitHubFileResponse file, int start, int end, int context, string change, string? title, string? why)
    {
        var lines = SplitLines(file.Text);
        if (start < 1 || end < start)
            throw new McpException("Linhas invalidas: startLine >= 1 e endLine >= startLine.");
        if (end > lines.Count)
            throw new McpException($"As linhas {start}-{end} passam do fim do arquivo ({lines.Count} linhas).");
        var focus = end - start + 1;
        if (focus > ExecutionCodeRef.MaxSnapshotLines)
            throw new McpException($"O foco tem {focus} linhas — cite um trecho menor (maximo {ExecutionCodeRef.MaxSnapshotLines} com o contexto).");
        var ctx = Math.Min(Math.Max(0, context), (ExecutionCodeRef.MaxSnapshotLines - focus) / 2);
        var first = Math.Max(1, start - ctx);
        var last = Math.Min(lines.Count, end + ctx);
        var text = string.Join('\n', lines.Skip(first - 1).Take(last - first + 1));
        while (text.Length > ExecutionCodeRef.MaxSnapshotChars && (first < start || last > end))
        {
            first = Math.Min(start, first + 10);
            last = Math.Max(end, last - 10);
            text = string.Join('\n', lines.Skip(first - 1).Take(last - first + 1));
        }
        if (text.Length > ExecutionCodeRef.MaxSnapshotChars)
            throw new McpException("O trecho citado passa de 64 KB — cite um trecho menor.");
        return new ExecutionCodeCapture(file.Repository, file.Path, file.CommitSha, file.Ref, LanguageOf(file.Path),
            start, end, first, text, change, title, why, null, null);
    }

    private static readonly Dictionary<string, string> Languages = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"] = "csharp", [".cshtml"] = "razor", [".ts"] = "typescript", [".tsx"] = "typescript", [".js"] = "javascript",
        [".jsx"] = "javascript", [".mjs"] = "javascript", [".html"] = "html", [".htm"] = "html", [".asp"] = "asp", [".aspx"] = "asp",
        [".inc"] = "asp", [".css"] = "css", [".scss"] = "scss", [".sql"] = "sql", [".json"] = "json", [".java"] = "java", [".py"] = "python",
        [".sh"] = "bash", [".xml"] = "xml", [".config"] = "xml", [".vb"] = "vbnet", [".yml"] = "yaml", [".yaml"] = "yaml", [".md"] = "markdown",
    };

    /// <summary>Linguagem pela extensão (a mesma tabela do <c>coderef.py</c>).</summary>
    public static string? LanguageOf(string path) => Languages.GetValueOrDefault(System.IO.Path.GetExtension(path));

    private static List<string> SplitLines(string text)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    private static string Clip(string line) => line.Length <= 400 ? line : line[..400] + "…";

    private static string Short(string? sha) => string.IsNullOrEmpty(sha) ? string.Empty : sha.Length > 10 ? sha[..10] : sha;

    private static string Card(string card)
    {
        var c = (card ?? string.Empty).Trim().TrimStart('#');
        if (c.Length == 0) throw new McpException("Informe o card (ou a chave do epico, E<n>).");
        return c;
    }

    private const int MaxDiffLinesPerFile = 400;
    private const int MaxDiffChars = 150_000;

    [McpServerTool(Name = "prmake_pr_diff", ReadOnly = true)]
    [Description("Diff completo de um PR aberto no GitHub (o mesmo do 'Files changed'), com a integracao do GitHub de quem pediu — " +
                 "arquivos, +/- e o patch de cada um (ate 400 linhas por arquivo). Use para revisar um PR: leia o diff aqui, confira as " +
                 "regras na Base Solvace e leia o arquivo inteiro com prmake_github_file (branch = a de origem do PR) quando precisar do contexto.")]
    public Task<string> PullRequestDiff(string card,
        [Description("Repositorio (ex.: edv-solvace)")] string repository,
        [Description("Numero do PR")] int number,
        CancellationToken ct = default) => Safe(async () =>
    {
        Card(card);
        var github = GitHub();
        var pr = (await github.ListOpenPullRequestsAsync(repository, ct)).FirstOrDefault(p => p.Number == number)
                 ?? throw new McpException($"PR #{number} nao esta aberto em {repository}.");
        var diff = await github.CompareRefsDiffAsync(pr.Base, pr.Head, ct, repository);
        if (diff is null || !string.IsNullOrEmpty(diff.Error)) throw new McpException(diff?.Error is { Length: > 0 } e ? e : "O GitHub nao devolveu o diff.");
        var sb = new StringBuilder();
        sb.AppendLine($"PR #{pr.Number} {pr.Title} — {repository}: {pr.Head} -> {pr.Base} (por {pr.Author}) {pr.Url}");
        sb.AppendLine($"{diff.Files.Length} arquivo(s), +{diff.Files.Sum(f => f.Additions)} -{diff.Files.Sum(f => f.Deletions)}, {diff.TotalCommits} commit(s)");
        foreach (var f in diff.Files)
        {
            if (sb.Length > MaxDiffChars)
            {
                sb.AppendLine($"\n[diff cortado — faltam arquivos; leia-os com prmake_github_file na branch {pr.Head}]");
                break;
            }
            sb.AppendLine().AppendLine($"### {f.Status} {f.Filename} (+{f.Additions} -{f.Deletions})");
            if (string.IsNullOrEmpty(f.Patch)) { sb.AppendLine("(sem patch de texto: binario ou grande demais)"); continue; }
            var lines = f.Patch.Split('\n');
            sb.AppendLine("```diff");
            foreach (var l in lines.Take(MaxDiffLinesPerFile)) sb.AppendLine(l.TrimEnd('\r'));
            sb.AppendLine("```");
            if (lines.Length > MaxDiffLinesPerFile) sb.AppendLine($"[+{lines.Length - MaxDiffLinesPerFile} linhas — leia o arquivo com prmake_github_file]");
        }
        return sb.ToString();
    });

    /// <summary>Resolvido tarde: sem plugin do GitHub (ou sem a integração pessoal) o erro sai claro na ferramenta.</summary>
    private IGitHubService GitHub() => services.GetRequiredService<IGitHubService>();

    private async Task<int> ContextLinesAsync(CancellationToken ct)
    {
        try
        {
            var config = await resolver.GetEffectiveConfigurationAsync(SkillsConfigurationKeys.PluginName, ct);
            var values = (string.IsNullOrWhiteSpace(config.Options) ? null : config.Options.JsonToListOfDictionaries().FirstOrDefault())
                         ?? new Dictionary<string, string>();
            var raw = values.FirstOrDefault(kv => kv.Key.Equals(SkillsConfigurationKeys.CodeRefContextLines, StringComparison.OrdinalIgnoreCase));
            if (raw.Key is not null && int.TryParse(raw.Value, out var n) && n >= 0) return n;
        }
        catch (Exception e) when (e is InvalidOperationException or PersonalIntegrationRequiredException)
        {
            // sem o plugin das skills: o padrão
        }
        return DefaultContext;
    }

    private ClaimsPrincipal User => http.HttpContext?.User ?? new ClaimsPrincipal();

    private async Task<ExecutionActor> ActorAsync(CancellationToken ct)
    {
        var id = Guid.TryParse(User.FindFirst("ExternalId")?.Value, out var g) && g != Guid.Empty ? g : (Guid?)null;
        var name = CaseClaims.RequestedByOf(User) ?? (id is { } u ? await users.GetFullNameAsync(u, ct) : null) ?? User.FindFirst(ClaimTypes.Name)?.Value;
        return new ExecutionActor(id, string.IsNullOrWhiteSpace(name) ? "Claude" : name.Trim(), false);
    }

    private static async Task<string> Safe(Func<Task<string>> body)
    {
        try
        {
            return await body();
        }
        catch (Exception e) when (e is DomainException or PersonalIntegrationRequiredException or InvalidOperationException or HttpRequestException)
        {
            var hint = e is PersonalIntegrationRequiredException
                ? " Configure o GitHub em Minhas integrações do PRMake (sem ele, responda pela Base Solvace e cite o item UC/RN)."
                : string.Empty;
            throw new McpException(e.Message + hint, e);
        }
    }
}
