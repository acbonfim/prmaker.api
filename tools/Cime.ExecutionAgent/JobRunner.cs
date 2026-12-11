using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Cime.ExecutionAgent;

/// <summary>
/// Um pedido rodando: sobe <c>claude -p</c> (stream-json) na pasta certa, avisa o PRMake, manda heartbeat a cada 30 s
/// (cancelar, pausa longa, tempo máximo), lê o resultado (custo, turnos) e diz como terminou.
/// </summary>
public sealed class JobRunner(AgentConfig config, PrmakeClient client, ClaimResponse claim)
{
    private static readonly TimeSpan HeartbeatEvery = TimeSpan.FromSeconds(30);
    /// <summary>0050: atividade nova vai na hora, mas no máximo um envio a cada 3 s.</summary>
    private static readonly TimeSpan ActivityMinInterval = TimeSpan.FromSeconds(3);
    private const int StderrLines = 60;

    private readonly Queue<string> _stderr = new();
    private readonly ActivityTracker _activity = new();
    /// <summary>0124: o texto da resposta do especialista/Mako chegando aos pedaços (o "digitando" da tela).</summary>
    private readonly ReplyDraft _draft = new();
    private static readonly TimeSpan DraftEvery = TimeSpan.FromMilliseconds(700);
    /// <summary>Rótulo de cada tool_use pelo id (para "Falhou: …" quando o resultado volta com erro).</summary>
    private readonly Dictionary<string, ActivityItem> _toolUses = new();
    private IReadOnlyList<RepoMapEntry> _repos = [];
    private string _workspace = string.Empty;
    private readonly CancellationTokenSource _kill = new();
    private string? _killReason;
    private bool _killedByServer;
    private bool _killedByPause;
    private bool _killedByTimeout;

    private JsonElement? _result;
    private string? _sessionFromStream;
    /// <summary>0047: modelo que o Claude Code usou nesta execução (evento <c>system/init</c>).</summary>
    private string? _modelFromStream;
    private string? _sessionId;
    /// <summary>Texto de limite da conta visto na saída (mensagem de erro sintética do Claude Code).</summary>
    private string? _limitText;

    /// <summary>0041: a conta do Claude bateu o limite — a máquina não pega pedidos até aqui.</summary>
    public DateTimeOffset? ThrottledUntil { get; private set; }

    public Guid RequestId => claim.Request.Id;
    /// <summary>0080: resposta do Especialista do caso (pista própria, token do caso, MCP só do caso).</summary>
    public bool IsSpecialist => claim.Request.Kind == "specialist";
    /// <summary>0085: item de trabalho (executar/desfazer) — job comum (MCP normal do executor, sem o guard do especialista), em vagas próprias.</summary>
    public bool IsWorkItem => claim.Request.Kind is "work-item" or "work-item-undo";
    /// <summary>
    /// 0102: pergunta da Base Solvace (Pergunte pelo executor) — token só das ferramentas da Base, MCP só do PRMake, perfil sem
    /// commit/push, pasta neutra, modelo básico com pouco esforço; vagas próprias.
    /// </summary>
    public bool IsBaseAsk => claim.Request.Kind == "base-ask";
    /// <summary>
    /// 0111: ação de IA da tela (descrição do PR, Root Cause, resumos…) — o prompt vem pela entrada padrão, sem ferramentas nem
    /// MCP, perfil sem hooks, pasta neutra; o texto final volta no fim do pedido. Mesma pista das perguntas da Base.
    /// </summary>
    public bool IsAiGenerate => claim.Request.Kind == "ai-generate";
    /// <summary>0111: alguém espera o texto na tela (o PRMake desiste antes e cancela).</summary>
    private static readonly TimeSpan AiGenerateTimeout = TimeSpan.FromMinutes(5);
    /// <summary>0111: o texto devolvido não passa disso (o PRMake guarda até 400 mil caracteres).</summary>
    private const int MaxResultChars = 400_000;
    /// <summary>0080: uma resposta do especialista não deveria passar disso.</summary>
    private static readonly TimeSpan SpecialistTimeout = TimeSpan.FromMinutes(20);
    // 79047: investigar (reproduzir com diagnóstico, logs, esteira) não cabe em 20 min.
    private static readonly TimeSpan SpecialistDeepTimeout = TimeSpan.FromMinutes(45);
    /// <summary>0102: alguém está esperando a resposta na tela.</summary>
    private static readonly TimeSpan BaseAskTimeout = TimeSpan.FromMinutes(10);
    /// <summary>0102: efforts que o Claude Code aceita (o PRMake já confere; aqui só não passa lixo para a linha de comando).</summary>
    private static readonly HashSet<string> Efforts = new(StringComparer.Ordinal) { "low", "medium", "high", "xhigh", "max" };
    /// <summary>0102: "a fundo" pode confirmar no código da máquina (Grep/Glob/Read nos repositórios do mapa).</summary>
    private bool IsBaseAskDeep => IsBaseAsk && claim.Phase == "base-ask-deep";

    /// <summary>
    /// 1.9.1: o prompt de sistema padrão do Claude Code, as skills e as ferramentas que a pergunta não usa custavam ~25 mil
    /// tokens por turno e um turno a mais (ToolSearch) — a pergunta vem toda no prompt do PRMake.
    /// </summary>
    public const string BaseAskSystemPrompt =
        "Voce e o assistente da Base Solvace no executor do PRMake: responde perguntas sobre os sistemas da Solvace consultando a " +
        "Base pelas ferramentas MCP do PRMake (prmake_base_*), segue as instrucoes do pedido e grava a resposta com " +
        "prmake_base_answer. Sem terminal: nao faca perguntas, responda e encerre. Escreva em portugues do Brasil.";

    /// <summary>0102/1.9.1: argumentos da pergunta da Base (antes do prompt e do MCP, que são comuns).</summary>
    public static List<string> BaseAskArgs(bool deep, string settings) =>
    [
        "--output-format", "stream-json", "--verbose", "--permission-mode", "dontAsk",
        // só as configurações deste perfil: os hooks e plugins do ~/.claude da pessoa (SessionStart, governança) ficam de fora
        "--setting-sources", "project", "--settings", settings,
        "--tools", deep ? "Read,Grep,Glob" : "Read", "--disable-slash-commands", "--system-prompt", BaseAskSystemPrompt
    ];
    /// <summary>0111: prompt de sistema curto da ação de IA da tela (o pedido inteiro vem pela entrada padrão).</summary>
    public const string AiGenerateSystemPrompt =
        "Voce gera textos para o PRMake (descricao de PR, Root Cause, resumos, estimativas) no executor, sem ferramentas: siga " +
        "exatamente as instrucoes do texto recebido e responda SO com o resultado pedido, no formato pedido, sem comentarios antes " +
        "ou depois. Sem terminal: nao faca perguntas.";

    /// <summary>0111: argumentos da ação de IA da tela — sem ferramentas (<c>--tools ""</c>), sem MCP e sem os settings da pessoa.</summary>
    public static List<string> AiGenerateArgs(string settings) =>
    [
        "--output-format", "stream-json", "--verbose", "--permission-mode", "dontAsk",
        "--setting-sources", "project", "--settings", settings,
        "--tools", "", "--disable-slash-commands", "--system-prompt", AiGenerateSystemPrompt, "--strict-mcp-config"
    ];

    private string? _filesDir;
    public string Card => claim.Request.CardNumber;
    public int? Pid { get; private set; }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar),
            Paths.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Encerra o processo (cancelamento local, desligando o executor).</summary>
    public void Kill(string reason)
    {
        _killReason ??= reason;
        _kill.Cancel();
    }

    public async Task RunAsync(CancellationToken stopping)
    {
        var r = claim.Request;
        var claudePath = ClaudeLocator.Find(config);
        if (claudePath is null)
        {
            await FinishAsync(new FinishRequest
            {
                Outcome = "failed", Retryable = false,
                Error = FixCodes.Tag(FixCodes.ClaudeMissing,
                    "O Claude Code não está instalado nesta máquina — o PRMake instala pelo botão Instalar o Claude Code")
            });
            return;
        }

        var workspace = ConfigStore.ResolveWorkspace(config);
        _workspace = workspace;
        _repos = RepoMap.Load()?.Repos ?? [];
        // 0099 (ajustes 2): pedido de épico (E…) roda na pasta neutra da Mesa, sem workspace/repositórios.
        // 0102: a pergunta da Base também roda na pasta neutra (não é card; lê a Base pelo MCP e, a fundo, os repositórios do mapa).
        // 0111: a ação de IA da tela também (não lê nada da máquina).
        // 0123: o Mako também (assistente pessoal: PRMake, Base e conectores da máquina — sem repositórios).
        var mako = Paths.IsMakoKey(r.CardNumber);
        var desk = Paths.IsEpicKey(r.CardNumber) || IsBaseAsk || IsAiGenerate || mako;
        if ((IsSpecialist || IsBaseAsk) && string.IsNullOrEmpty(claim.CaseToken))
        {
            await FinishAsync(new FinishRequest { Outcome = "failed", Retryable = false,
                Error = IsBaseAsk ? "O PRMake não mandou o token da pergunta" : "O PRMake não mandou o token do caso para o especialista" });
            return;
        }
        // 0080: o especialista retoma a sessão do caso (a conversa continua de onde parou).
        var resume = (r.Kind == "resume" || IsSpecialist) && !string.IsNullOrEmpty(r.SessionId) && ClaudeLocator.TranscriptExists(r.SessionId);
        var sessionId = resume ? r.SessionId! : Guid.NewGuid().ToString();
        _sessionId = sessionId;
        var home = mako ? Paths.EnsureMakoRoot() : desk ? Paths.EnsureDeskRoot() : workspace;
        var cwd = resume && r.SessionCwd is { Length: > 0 } sc && Directory.Exists(sc) ? sc : home;

        // 0111: o prompt da ação de IA vai pela entrada padrão (pode ter os diffs do PR — não cabe na linha de comando do Windows).
        var args = IsAiGenerate ? new List<string> { "-p" } : new List<string> { "-p", resume ? claim.ResumePrompt : claim.FreshPrompt };
        args.AddRange(resume ? ["--resume", sessionId] : ["--session-id", sessionId]);
        if (IsAiGenerate)
            args.AddRange(AiGenerateArgs(ClaudeSettings.EnsureBaseAsk()));
        else if (IsBaseAsk)
            args.AddRange(BaseAskArgs(IsBaseAskDeep, ClaudeSettings.EnsureBaseAsk()));
        else
        {
            args.AddRange(["--output-format", "stream-json", "--verbose", "--permission-mode", "dontAsk",
                "--settings", ClaudeSettings.Ensure(IsSpecialist), "--add-dir", Paths.ClaudeHome, "--add-dir", Paths.EnsureCardsRoot()]);
            // 0124: especialista/Mako com o texto da resposta aos pedaços — a tela mostra ele "digitando".
            if (IsSpecialist) args.Add("--include-partial-messages");
        }
        string? caseMcp = null;
        if (IsSpecialist || IsBaseAsk)
        {
            // 0080: só o MCP do PRMake com o token do caso (o do usuário, com o token pessoal, fica de fora).
            caseMcp = CaseMcpConfig(ConfigStore.ResolveApiBase(config), claim.CaseToken!, r.Id);
            _caseMcp = caseMcp;
            args.AddRange(["--mcp-config", caseMcp, "--strict-mcp-config"]);
        }
        // 0099 (ajustes 2): no épico o workspace só entra se for de verdade (sem código na máquina ele cai na home, que
        // não é liberada); os repositórios do mapa entram como sempre (máquina de PO/gestor não tem mapa).
        // 1.9.1: a pergunta rápida da Base não lê código — sem workspace nem repositórios.
        var addWorkspace = (!desk || !SamePath(workspace, Paths.Home)) && (!IsBaseAsk || IsBaseAskDeep) && !IsAiGenerate && !mako;
        if (addWorkspace && !SamePath(cwd, workspace))
            args.AddRange(["--add-dir", workspace]);
        // 0048: repositórios do mapa fora do workspace (em dontAsk o Claude não lê fora das pastas liberadas).
        // 0110: + a pasta dos gerenciados (~/.prmake/repos): o repositório que o executor clonar no meio da sessão já é legível.
        if ((!IsBaseAsk || IsBaseAskDeep) && !IsAiGenerate && !mako)
            foreach (var dir in RepoMap.ExtraDirs(workspace, [.. RepoMap.Folders(RepoMap.Load()), ManagedRepos.EnsureRoot()]))
                args.AddRange(["--add-dir", dir]);
        // 0047: o PRMake escolhe o modelo pela fase do card (Opus na análise, Sonnet na correção); retomar a mesma sessão
        // com outro modelo é suportado pelo Claude Code.
        if (!string.IsNullOrWhiteSpace(claim.Model))
            args.AddRange(["--model", claim.Model.Trim()]);
        // 0102: esforço do pedido (perguntas da Base: low; a fundo: medium).
        if (claim.Effort?.Trim().ToLowerInvariant() is { } effort && Efforts.Contains(effort))
            args.AddRange(["--effort", effort]);
        // 0102: anexos da pergunta numa pasta do pedido (o Claude lê com Read).
        if (claim.Files is { Count: > 0 } files)
        {
            _filesDir = WriteFiles(r.Id, files);
            args.AddRange(["--add-dir", _filesDir]);
        }
        if (claim.RemainingBudgetUsd is { } budget && budget > 0)
            args.AddRange(["--max-budget-usd", budget.ToString("0.00", CultureInfo.InvariantCulture)]);

        // Card 80284: a skill do pedido no prompt de sistema (o prompt do PRMake já diz que ela está lá).
        if (!IsAiGenerate && !IsBaseAsk && claim.SystemSkill is { Length: > 0 } systemSkill)
        {
            if (await SystemSkill.EnsureAsync(systemSkill, stopping) is { } skillFile)
                args.AddRange(["--append-system-prompt-file", skillFile]);
            else
                args[1] += SystemSkill.Fallback(systemSkill);
        }

        // 0110: antes de cada trabalho de card, fetch dos repositórios gerenciados (pulado se recente; prazo curto). O
        // especialista e a pergunta da Base são conversas rápidas: não esperam.
        if (!IsSpecialist && !IsBaseAsk && !desk)
            await ManagedRepos.FetchAllAsync(TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(60), stopping);

        // 0130: chave curta da pessoa só para este pedido (revogada no fim) — as skills não leem mais o prmake-token.txt.
        var jobToken = IsSpecialist || IsBaseAsk || IsAiGenerate ? null : await JobTokens.IssueAsync(client, r.Id, stopping);

        var psi = ClaudeLocator.StartInfo(claudePath, args);
        psi.WorkingDirectory = cwd;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.RedirectStandardInput = true;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.Environment["PRMAKE_EXECUTOR"] = "1";
        psi.Environment["PRMAKE_REQUEST_ID"] = r.Id.ToString();
        psi.Environment["PRMAKE_CARD"] = r.CardNumber;
        psi.Environment["PRMAKE_WORKSPACE"] = workspace;
        if (Environment.GetEnvironmentVariable("PRMAKE_API_BASE") is null)
            psi.Environment["PRMAKE_API_BASE"] = ConfigStore.ResolveApiBase(config);
        // 0098: o hook de governança do settings do executor faz o trabalho; o do ~/.claude/settings.json da pessoa não repete.
        if (GovernanceHook.Command() is not null)
            psi.Environment[GovernanceHook.EnvName] = "executor";
        if (jobToken is not null)
            psi.Environment["PRMAKE_TOKEN"] = jobToken;
        if (IsSpecialist)
        {
            psi.Environment["PRMAKE_SPECIALIST"] = "1";
            psi.Environment["PRMAKE_TOKEN"] = claim.CaseToken;
        }
        if (_filesDir is not null)
            psi.Environment["PRMAKE_FILES_DIR"] = _filesDir;
        // 1.9.1: as 5 ferramentas da Base já vêm carregadas (sem o turno do ToolSearch).
        if (IsBaseAsk || IsAiGenerate)
            psi.Environment["ENABLE_TOOL_SEARCH"] = "false";
        if (IsAiGenerate)
            psi.StandardInputEncoding = new System.Text.UTF8Encoding(false);

        Log.Info($"card {r.CardNumber}: {(resume ? $"retomando a sessão {sessionId}" : $"sessão nova {sessionId}")} em {cwd} (pedido {r.Id}, tentativa {r.Attempts}/{r.MaxAttempts})");

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        try
        {
            process.Start();
        }
        catch (Exception e)
        {
            await FinishAsync(new FinishRequest { Outcome = "failed", Retryable = false, Error = $"Não consegui iniciar o Claude Code ({claudePath}): {e.Message}" });
            return;
        }
        Pid = process.Id;
        if (IsAiGenerate)
            _ = WritePromptAsync(process, claim.FreshPrompt);
        else
            process.StandardInput.Close();

        try
        {
            await client.StartAsync(r.Id, new StartRequest { Pid = process.Id, SessionId = sessionId }, stopping);
        }
        catch (Exception e)
        {
            Log.Warn($"card {r.CardNumber}: o PRMake recusou o início ({e.Message}) — encerrando o processo");
            KillTree(process);
            return;
        }

        var stdout = ReadStdoutAsync(process);
        var stderr = ReadStderrAsync(process);
        var started = DateTimeOffset.UtcNow;
        DateTimeOffset? pausedSince = null;

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(stopping, _kill.Token);
        var exit = process.WaitForExitAsync(CancellationToken.None);
        // 0124: especialista/Mako — o rascunho da resposta vai à tela a cada ~0,7 s enquanto o Claude escreve.
        var drafts = IsSpecialist ? SendDraftsAsync(r.Id, exit, stop.Token) : Task.CompletedTask;
        var lastBeat = DateTimeOffset.UtcNow;
        while (!exit.IsCompleted)
        {
            // 0050: heartbeat a cada 30 s, ou antes quando o Claude começa outra atividade (mínimo 5 s entre envios).
            var due = lastBeat + HeartbeatEvery;
            if (_activity.Dirty && lastBeat + ActivityMinInterval < due) due = lastBeat + ActivityMinInterval;
            var wait = due - DateTimeOffset.UtcNow;
            var tick = Task.Delay(wait > TimeSpan.Zero ? wait : TimeSpan.Zero, stop.Token);
            await Task.WhenAny(exit, tick, _activity.Changed());
            if (exit.IsCompleted) break;

            if (stop.IsCancellationRequested)
            {
                KillTree(process);
                break;
            }
            if (!tick.IsCompleted) continue; // atividade nova: recalcula quando mandar

            if (DateTimeOffset.UtcNow - started > MaxRuntime)
            {
                _killedByTimeout = true;
                KillTree(process);
                break;
            }

            try
            {
                var (current, recent) = _activity.Take();
                lastBeat = DateTimeOffset.UtcNow;
                var hb = await client.HeartbeatAsync(r.Id, new HeartbeatRequest
                {
                    Pid = process.Id, StderrTail = StderrTail(), Activity = current, Recent = recent
                }, stopping);
                if (hb.Action == "cancel")
                {
                    Log.Info($"card {r.CardNumber}: cancelado pelo PRMake ({hb.Reason}) — encerrando o Claude");
                    _killedByServer = true;
                    KillTree(process);
                    break;
                }
                if (hb.PlanStatus == "paused")
                {
                    pausedSince ??= DateTimeOffset.UtcNow;
                    if (DateTimeOffset.UtcNow - pausedSince > TimeSpan.FromMinutes(Math.Max(1, config.PauseGraceMinutes)))
                    {
                        Log.Info($"card {r.CardNumber}: plano pausado há mais de {config.PauseGraceMinutes} min — encerrando (a sessão continua no próximo 'Continuar')");
                        _killedByPause = true;
                        KillTree(process);
                        break;
                    }
                }
                else
                {
                    pausedSince = null;
                }
            }
            catch (PrmakeException e) when (e.Status == System.Net.HttpStatusCode.Unauthorized)
            {
                Log.Error($"card {r.CardNumber}: credencial do executor revogada — encerrando o Claude");
                _killedByServer = true;
                KillTree(process);
                break;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Rede caiu: o processo segue; se a trava vencer, o PRMake devolve o pedido e o próximo heartbeat cancela.
                Log.Warn($"card {r.CardNumber}: heartbeat falhou ({e.Message})");
            }
        }

        await exit;
        await Task.WhenAll(stdout, stderr);
        var outcome = Outcome(process);
        await FinishAsync(outcome);
        Log.Info($"card {r.CardNumber}: terminou (código {SafeExitCode(process)})");
        // 0085: item de trabalho que terminou bem — os worktrees dele (.prmake-wt/<card>/item-<n>/) saem na hora.
        if (IsWorkItem && outcome.Outcome == "done" && claim.WorkItemNumber is { } itemNumber)
            await Worktrees.CleanItemAsync(config, r.CardNumber, itemNumber, CancellationToken.None);
        await NotifyIfNeededAsync();
    }

    /// <summary>0111: manda o prompt pela entrada padrão e fecha (em segundo plano: a saída já está sendo lida).</summary>
    private async Task WritePromptAsync(Process process, string prompt)
    {
        try
        {
            await process.StandardInput.WriteAsync(prompt);
            await process.StandardInput.FlushAsync();
        }
        catch (Exception e)
        {
            Log.Warn($"card {Card}: não consegui mandar o prompt ao Claude ({e.Message})");
        }
        finally
        {
            try { process.StandardInput.Close(); } catch { /* processo já saiu */ }
        }
    }

    /// <summary>0111: o texto final do Claude (o <c>result</c> do stream-json), cortado no teto.</summary>
    public static string? ResultText(JsonElement? result)
    {
        if (result is not { } res || !res.TryGetProperty("result", out var r) || r.ValueKind != JsonValueKind.String) return null;
        var text = r.GetString();
        if (string.IsNullOrWhiteSpace(text)) return null;
        return text.Length <= MaxResultChars ? text : text[..MaxResultChars];
    }

    private FinishRequest Outcome(Process process)
    {
        var code = SafeExitCode(process);
        var finish = new FinishRequest { ExitCode = code, StderrTail = StderrTail() };
        if (_result is { } res)
        {
            finish.CostUsd = res.TryGetProperty("total_cost_usd", out var cost) && cost.TryGetDecimal(out var c) ? c : null;
            finish.Turns = res.TryGetProperty("num_turns", out var turns) && turns.TryGetInt32(out var t) ? t : null;
            if (res.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                long Sum(params string[] names) => names.Sum(n => usage.TryGetProperty(n, out var v) && v.TryGetInt64(out var x) ? x : 0);
                finish.InputTokens = Sum("input_tokens", "cache_read_input_tokens", "cache_creation_input_tokens");
                finish.OutputTokens = Sum("output_tokens");
                finish.FreshInputTokens = Sum("input_tokens");
                finish.CacheReadTokens = Sum("cache_read_input_tokens");
                finish.CacheWriteTokens = Sum("cache_creation_input_tokens");
            }
            // 0047: o modelo desta execução (o modelUsage de uma sessão retomada acumula os modelos das execuções anteriores).
            finish.Model = _modelFromStream?.Split('[')[0];
            // modelUsage: {"claude-opus-5-5[1m]": {...}} — sem o init, o modelo que mais saída gerou.
            if (finish.Model is null && res.TryGetProperty("modelUsage", out var models) && models.ValueKind == JsonValueKind.Object)
                finish.Model = models.EnumerateObject()
                    .OrderByDescending(m => m.Value.TryGetProperty("outputTokens", out var o) && o.TryGetInt64(out var x) ? x : 0)
                    .Select(m => m.Name.Split('[')[0]).FirstOrDefault();
        }
        var session = _sessionFromStream ?? _sessionId;
        if (!string.IsNullOrEmpty(session))
        {
            finish.SessionId = session;
            finish.SessionUsage = TranscriptUsage.Read(session, Paths.HostName);
            finish.Model ??= finish.SessionUsage?.Model;
        }

        if (_killedByServer)
            return With(finish, "done", "Encerrado: cancelado pelo PRMake", null, false);
        if (_killedByPause)
            return With(finish, "done", "Plano pausado pela tela — a sessão continua no próximo 'Continuar'", null, false);
        if (_killedByTimeout)
            return With(finish, "failed", null, $"Passou do tempo máximo de {MaxRuntime.TotalMinutes:0} min", false);
        if (_killReason is not null)
            return With(finish, "failed", null, $"Executor encerrado ({_killReason})", true);

        // 0041: limite da conta visto na saída vale mesmo com o resultado marcado como sucesso (a resposta foi o aviso).
        if (_limitText is not null && AccountLimit.RetryAt(_limitText, DateTimeOffset.UtcNow) is { } limitedUntil)
        {
            ThrottledUntil = limitedUntil;
            finish.RetryAt = limitedUntil;
            return With(finish, "failed", null, _limitText, true);
        }

        var subtype = _result?.TryGetProperty("subtype", out var st) == true ? st.GetString() : null;
        var isError = _result?.TryGetProperty("is_error", out var ie) == true && ie.ValueKind == JsonValueKind.True;
        if (_result is not null && !isError && subtype == "success" && IsAiGenerate)
        {
            // 0111: o texto é a resposta da ação de IA; sem texto, falha (a tela mostra o motivo).
            finish.ResultText = ResultText(_result);
            return finish.ResultText is null
                ? With(finish, "failed", null, "O Claude Code terminou sem devolver o texto", false)
                : With(finish, "done", "Texto gerado", null, false);
        }
        if (_result is not null && !isError && subtype == "success")
            // 0044: sem o custo no texto — o Claude Code informa o acumulado da sessão; o do pedido aparece à parte na tela.
            return With(finish, "done", $"A sessão encerrou a vez ({finish.Turns ?? 0} turnos)", null, false);
        if (subtype?.Contains("budget", StringComparison.OrdinalIgnoreCase) == true)
            return With(finish, "failed", null, "Orçamento do dia atingido durante a sessão", false);
        if (subtype == "error_max_turns")
            return With(finish, "done", "A sessão atingiu o máximo de turnos — continua no próximo pedido", null, false);

        var detail = _result?.TryGetProperty("result", out var rt) == true ? rt.GetString() : null;
        var error = !string.IsNullOrWhiteSpace(detail) ? detail : LastStderrLine() ?? $"O Claude Code saiu com código {code}";

        // 0041: limite de uso da conta — espera o reset em vez de gastar as tentativas.
        var limitSource = string.Join("\n", new[] { _limitText, detail, StderrTail() }.Where(t => !string.IsNullOrWhiteSpace(t)));
        if (AccountLimit.RetryAt(limitSource, DateTimeOffset.UtcNow) is { } retryAt)
        {
            ThrottledUntil = retryAt;
            finish.RetryAt = retryAt;
            return With(finish, "failed", null, _limitText ?? error, true);
        }
        // Login expirado/sem login não se resolve sozinho: não adianta tentar de novo.
        var retryable = !(error.Contains("login", StringComparison.OrdinalIgnoreCase) || error.Contains("auth", StringComparison.OrdinalIgnoreCase)
                          || error.Contains("credit", StringComparison.OrdinalIgnoreCase));
        // 0134: sem login no Claude → a tela mostra o botão Entrar no Claude.
        if (IsClaudeLoggedOut(error))
            error = FixCodes.Tag(FixCodes.ClaudeLogin, "O Claude Code desta máquina está sem login — clique em Entrar no Claude. (" + error + ")");
        return With(finish, "failed", null, error, retryable);
    }

    /// <summary>0134: o Claude Code recusou por falta de login (sem conta, token vencido).</summary>
    public static bool IsClaudeLoggedOut(string? error) =>
        error is not null && (error.Contains("not logged in", StringComparison.OrdinalIgnoreCase)
                              || error.Contains("Please run /login", StringComparison.OrdinalIgnoreCase)
                              || error.Contains("Invalid API key", StringComparison.OrdinalIgnoreCase)
                              || error.Contains("OAuth token has expired", StringComparison.OrdinalIgnoreCase));

    private static FinishRequest With(FinishRequest f, string outcome, string? reason, string? error, bool retryable)
    {
        f.Outcome = outcome;
        f.Reason = reason;
        f.Error = error;
        f.Retryable = retryable;
        return f;
    }

    private async Task FinishAsync(FinishRequest finish)
    {
        DeleteCaseMcp();
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            try
            {
                await client.FinishAsync(RequestId, finish, CancellationToken.None);
                return;
            }
            catch (PrmakeException e) when ((int)e.Status is >= 400 and < 500)
            {
                Log.Warn($"card {Card}: o PRMake recusou o fim ({e.Message})");
                return;
            }
            catch (Exception e)
            {
                Log.Warn($"card {Card}: falha ao avisar o fim (tentativa {attempt}/5): {e.Message}");
                await Task.Delay(TimeSpan.FromSeconds(5 * attempt));
            }
        }
    }

    private async Task NotifyIfNeededAsync()
    {
        if (!config.Notifications || _killedByServer) return;
        try
        {
            var plan = await client.CurrentPlanAsync(Card, CancellationToken.None);
            if (plan is not null && plan.UserActions.Count > 0)
                Shell.Notify("PRMake", $"Card {Card}: {plan.UserActions.Count} {(plan.UserActions.Count == 1 ? "ação aguardando" : "ações aguardando")} você");
        }
        catch
        {
            // cortesia
        }
    }

    /// <summary>0124: manda o rascunho novo (se houver) a cada <see cref="DraftEvery"/> até o processo acabar. Falha não para nada.</summary>
    private async Task SendDraftsAsync(Guid id, Task exit, CancellationToken ct)
    {
        while (!exit.IsCompleted && !ct.IsCancellationRequested)
        {
            try { await Task.WhenAny(exit, Task.Delay(DraftEvery, ct)); }
            catch (OperationCanceledException) { return; }
            if (_draft.Next() is not { } next) continue;
            try
            {
                await client.DraftAsync(id, new DraftRequest { Text = next.Text, Done = next.Done }, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // rascunho é cortesia: a resposta gravada chega do mesmo jeito
            }
        }
    }

    private async Task ReadStdoutAsync(Process process)
    {
        try
        {
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (line.Length == 0 || line[0] != '{') continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;
                    if (type == "stream_event")
                    {
                        if (IsSpecialist && root.TryGetProperty("event", out var ev)) _draft.OnStreamEvent(ev);
                    }
                    else if (type == "result")
                        _result = root.Clone();
                    else if (type == "assistant")
                    {
                        TrackAssistant(root);
                        if (!line.Contains("\"tool_use\"", StringComparison.Ordinal) && line.Contains("limit", StringComparison.OrdinalIgnoreCase)
                            && AccountLimit.RetryAt(line, DateTimeOffset.UtcNow) is not null)
                            _limitText = ExtractText(root) ?? line;
                    }
                    else if (type == "user" && line.Contains("\"is_error\":true", StringComparison.Ordinal))
                        TrackErrors(root);
                    else if (type == "system")
                    {
                        if (root.TryGetProperty("session_id", out var sid)) _sessionFromStream = sid.GetString();
                        if (root.TryGetProperty("model", out var md) && md.ValueKind == JsonValueKind.String) _modelFromStream = md.GetString();
                    }
                }
                catch (JsonException)
                {
                    // linha que não é JSON: ignora
                }
            }
        }
        catch (Exception e)
        {
            Log.Warn($"card {Card}: leitura da saída do Claude falhou: {e.Message}");
        }
    }

    /// <summary>
    /// 0050: cada ferramenta usada vira um rótulo para a tela (nunca o comando); sessão ao vivo: o que o Claude escreve
    /// entre as ferramentas também entra no feed, como no Claude Code.
    /// </summary>
    private void TrackAssistant(JsonElement root)
    {
        if (!root.TryGetProperty("message", out var m) || !m.TryGetProperty("content", out var c) || c.ValueKind != JsonValueKind.Array)
            return;
        foreach (var part in c.EnumerateArray())
        {
            try
            {
                switch (part.TryGetProperty("type", out var t) ? t.GetString() : null)
                {
                    case "text" when ActivityLabel.Said(part.TryGetProperty("text", out var text) ? text.GetString() : null) is { } said:
                        _activity.Add(said);
                        break;
                    case "tool_use" when ActivityLabel.From(part, _repos, _workspace) is { } item:
                        _activity.Add(item);
                        if (part.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } key)
                        {
                            if (_toolUses.Count > 500) _toolUses.Clear();
                            _toolUses[key] = item;
                        }
                        break;
                }
            }
            catch
            {
                // rótulo é cortesia: nunca atrapalha a execução
            }
        }
    }

    /// <summary>Resultado de ferramenta com erro: "Falhou: &lt;rótulo&gt;" no feed (a mensagem do erro não vai).</summary>
    private void TrackErrors(JsonElement root)
    {
        if (!root.TryGetProperty("message", out var m) || !m.TryGetProperty("content", out var c) || c.ValueKind != JsonValueKind.Array)
            return;
        foreach (var part in c.EnumerateArray())
        {
            if (part.TryGetProperty("type", out var t) && t.GetString() == "tool_result"
                && part.TryGetProperty("is_error", out var err) && err.ValueKind == JsonValueKind.True
                && part.TryGetProperty("tool_use_id", out var id) && id.GetString() is { } key && _toolUses.TryGetValue(key, out var item))
                _activity.Add(ActivityLabel.Failed(item));
        }
    }

    private static string? ExtractText(JsonElement root)
    {
        if (!root.TryGetProperty("message", out var m) || !m.TryGetProperty("content", out var c) || c.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var part in c.EnumerateArray())
            if (part.TryGetProperty("type", out var t) && t.GetString() == "text" && part.TryGetProperty("text", out var text))
                return text.GetString();
        return null;
    }

    private async Task ReadStderrAsync(Process process)
    {
        try
        {
            while (await process.StandardError.ReadLineAsync() is { } line)
            {
                lock (_stderr)
                {
                    _stderr.Enqueue(Redact(line));
                    while (_stderr.Count > StderrLines) _stderr.Dequeue();
                }
            }
        }
        catch
        {
            // processo morreu
        }
    }

    private string? StderrTail()
    {
        lock (_stderr)
            return _stderr.Count == 0 ? null : string.Join('\n', _stderr);
    }

    private string? LastStderrLine()
    {
        lock (_stderr)
            return _stderr.LastOrDefault(l => !string.IsNullOrWhiteSpace(l));
    }

    /// <summary>Nada de token/segredo no stderr que vai para o PRMake.</summary>
    private static string Redact(string line) =>
        System.Text.RegularExpressions.Regex.Replace(line,
            @"(eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]+|sk-ant-[A-Za-z0-9_\-]+|ghp_[A-Za-z0-9]+|(password|senha|token|secret)\s*[=:]\s*\S+)",
            "[oculto]", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private TimeSpan MaxRuntime
    {
        get
        {
            var configured = TimeSpan.FromMinutes(Math.Max(5, config.TimeoutMinutes));
            if (IsBaseAsk && configured > BaseAskTimeout) return BaseAskTimeout;
            if (IsAiGenerate && configured > AiGenerateTimeout) return AiGenerateTimeout;
            var specialistCap = claim.Request.Deep ? SpecialistDeepTimeout : SpecialistTimeout;
            return IsSpecialist && configured > specialistCap ? specialistCap : configured;
        }
    }

    private string? _caseMcp;

    /// <summary>
    /// 0080: config de MCP só com o PRMake e o token do caso (arquivo 0600, apagado no fim). O endereço segue o
    /// instalador das skills: a base da API sem o /api/vN, mais /mcp.
    /// </summary>
    private static string CaseMcpConfig(string apiBase, string token, Guid requestId)
    {
        var trimmed = apiBase.TrimEnd('/');
        var cut = System.Text.RegularExpressions.Regex.Match(trimmed, "/api/v[^/]*$");
        var mcp = (cut.Success ? trimmed[..cut.Index] : trimmed) + "/mcp";
        var path = Path.Combine(Paths.Root, $"case-mcp-{requestId:N}.json");
        File.WriteAllText(path, CaseMcpJson(mcp, token));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return path;
    }

    /// <summary>
    /// JSON do <c>--mcp-config</c> escrito à mão: o executor publicado é trimmed e sem serialização por reflexão
    /// (<c>JsonSerializerIsReflectionEnabledByDefault=false</c>), então objeto anônimo quebra com
    /// JsonSerializerIsReflectionDisabled.
    /// </summary>
    public static string CaseMcpJson(string mcpUrl, string token)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteStartObject("mcpServers");
            w.WriteStartObject("prmake");
            w.WriteString("type", "http");
            w.WriteString("url", mcpUrl);
            w.WriteStartObject("headers");
            w.WriteString("x-api-key", token);
            w.WriteEndObject();
            w.WriteEndObject();
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    private void DeleteCaseMcp()
    {
        if (_filesDir is not null)
        {
            try { Directory.Delete(_filesDir, recursive: true); } catch { /* a faxina do executor apaga depois */ }
            _filesDir = null;
        }
        if (_caseMcp is null) return;
        try { File.Delete(_caseMcp); } catch { /* fica na pasta do executor (0600) */ }
        _caseMcp = null;
    }

    /// <summary>0102: grava os anexos (nome já saneado pelo PRMake; aqui de novo, sem pasta) em <c>~/.prmake-agent/files/&lt;pedido&gt;</c>.</summary>
    public static string WriteFiles(Guid requestId, IReadOnlyList<ClaimFile> files)
    {
        var dir = Path.Combine(Paths.Root, "files", requestId.ToString("N"));
        Directory.CreateDirectory(dir);
        foreach (var f in files)
        {
            var name = Path.GetFileName(f.Name.Replace('\\', '/'));
            if (string.IsNullOrWhiteSpace(name) || name is "." or "..") continue;
            try
            {
                File.WriteAllBytes(Path.Combine(dir, name), Convert.FromBase64String(f.Data));
            }
            catch (FormatException)
            {
                Log.Warn($"anexo {name} com base64 inválido — ignorado");
            }
        }
        return dir;
    }

    private static int? SafeExitCode(Process p)
    {
        try { return p.HasExited ? p.ExitCode : null; } catch { return null; }
    }

    private static void KillTree(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch
        {
            // já saiu
        }
    }
}

/// <summary>0130: chave curta do pedido (servidor sem a 0130 = segue como antes, com o arquivo da máquina).</summary>
public static class JobTokens
{
    private static bool _warned;

    public static async Task<string?> IssueAsync(PrmakeClient client, Guid requestId, CancellationToken ct)
    {
        try
        {
            return (await client.UserTokenAsync(requestId, ct)) is { Token.Length: > 0 } t ? t.Token : null;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            if (!_warned)
            {
                _warned = true;
                Log.Warn($"chave do pedido indisponível ({e.Message}) — as skills usam a chave da máquina");
            }
            return null;
        }
    }
}

/// <summary>Onde está o Claude Code e as sessões dele nesta máquina.</summary>
public static class ClaudeLocator
{
    public static string? Find(AgentConfig config)
    {
        if (config.ClaudePath is { Length: > 0 } configured && Shell.IsUsableFile(configured)) return configured;
        if (Shell.Which("claude") is { } inPath) return inPath;
        var home = Paths.Home;
        string[] candidates = Paths.IsWindows
            ? [Path.Combine(home, ".local", "bin", "claude.exe"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "claude.cmd")]
            : [Path.Combine(home, ".local", "bin", "claude"), Path.Combine(home, ".claude", "local", "claude"), "/opt/homebrew/bin/claude", "/usr/local/bin/claude"];
        return candidates.FirstOrDefault(Shell.IsUsableFile);
    }

    /// <summary>Claude instalado pelo npm no Windows é um .cmd: roda pelo cmd.</summary>
    public static ProcessStartInfo StartInfo(string claudePath, IEnumerable<string> args)
    {
        if (Paths.IsWindows && claudePath.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
        {
            var psi = new ProcessStartInfo("cmd.exe");
            psi.ArgumentList.Add("/d");
            psi.ArgumentList.Add("/s");
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(claudePath);
            foreach (var a in args) psi.ArgumentList.Add(a);
            return psi;
        }
        var direct = new ProcessStartInfo(claudePath);
        foreach (var a in args) direct.ArgumentList.Add(a);
        return direct;
    }

    /// <summary>O transcript da sessão está nesta máquina (dá para <c>--resume</c>)?</summary>
    public static bool TranscriptExists(string sessionId)
    {
        var projects = Path.Combine(Paths.ClaudeHome, "projects");
        if (!Directory.Exists(projects)) return false;
        try
        {
            return Directory.EnumerateDirectories(projects).Any(d => File.Exists(Path.Combine(d, sessionId + ".jsonl")));
        }
        catch
        {
            return false;
        }
    }

    public static async Task<string?> VersionAsync(AgentConfig config)
    {
        if (Find(config) is not { } path) return null;
        var psi = StartInfo(path, ["--version"]);
        var (code, output) = await Shell.RunAsync(psi.FileName, psi.ArgumentList, timeout: TimeSpan.FromSeconds(20));
        return code == 0 ? output.Split('\n')[0].Trim() : null;
    }
}
