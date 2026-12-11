namespace Cime.ExecutionAgent;

// ── Contrato com o PRMake (0100) — o mesmo de AwsDeployExecutorController ────────────────────────

public sealed class AwsRefreshClaim
{
    public Guid Id { get; set; }
    public string Card { get; set; } = string.Empty;
    public string RequestedBy { get; set; } = string.Empty;
    public int Attempt { get; set; }
    /// <summary>button | follow | task.</summary>
    public string Source { get; set; } = "button";
}

public sealed class AwsRefreshReport
{
    /// <summary>done | failed.</summary>
    public string Status { get; set; } = "done";
    public string? Error { get; set; }
    public long? DurationMs { get; set; }
}

public sealed class AwsRefreshHeartbeat
{
    public bool Stop { get; set; }
}

/// <summary>
/// 0100: coleta das esteiras do card na AWS, sem o Claude — roda o script da skill <c>aws-deploy</c> (só leitura: CLI da
/// AWS + git local), que grava o retrato no PRMake com a api-key da pessoa. O pedido só chega ao executor de quem clicou
/// em Atualizar (o servidor escolhe). Um pedido por vez nesta máquina.
/// </summary>
public sealed class AwsDeployRunner(AgentConfig config, PrmakeClient client)
{
    private static readonly TimeSpan HeartbeatEvery = TimeSpan.FromSeconds(60);
    /// <summary>Primeira carga do índice (~1.100 pipelines) leva ~6 min; com folga.</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(20);

    public static string Script => Path.Combine(Paths.ClaudeHome, "skills", "aws-deploy", "scripts", "aws.sh");

    /// <summary>Roda o próximo pedido, se houver. Devolve true quando processou um (vale tentar o seguinte).</summary>
    public async Task<bool> RunNextAsync(CancellationToken ct)
    {
        var claim = await client.NextAwsRefreshAsync(ct);
        if (claim is null)
            return false;

        Log.Info($"AWS: card {claim.Card} ({claim.Source}, pedido de {claim.RequestedBy})");
        using var beat = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var job = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var heartbeat = Task.Run(() => HeartbeatLoopAsync(claim.Id, beat.Token, job), CancellationToken.None);
        var started = DateTimeOffset.UtcNow;
        AwsRefreshReport? report = null;
        try
        {
            report = await CollectAsync(claim, job.Token);
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested)
        {
            // desligando ou o pedido saiu desta máquina — tratado abaixo
        }
        catch (Exception e)
        {
            Log.Error($"AWS {claim.Card}: erro inesperado: {e}");
            report = new AwsRefreshReport { Status = "failed", Error = $"Erro no executor: {e.Message}" };
        }
        finally
        {
            beat.Cancel();
            try { await heartbeat; } catch { /* encerrando */ }
        }
        if (ct.IsCancellationRequested)
            return false; // desligando: a trava vence e o pedido volta para a fila
        if (report is null || job.IsCancellationRequested)
        {
            // O PRMake disse que o pedido não é mais desta máquina (cancelado, vencido ou concluído por outro caminho):
            // o destino dele já foi decidido lá — não reporta falha por cima.
            Log.Info($"AWS {claim.Card}: coleta interrompida — o pedido não é mais desta máquina");
            return true;
        }

        report.DurationMs = (long)(DateTimeOffset.UtcNow - started).TotalMilliseconds;
        try
        {
            await client.ReportAwsRefreshAsync(claim.Id, report, ct);
            Log.Info($"AWS {claim.Card}: {report.Status}{(report.Error is { } e ? " — " + e : "")}");
        }
        catch (PrmakeException e)
        {
            Log.Warn($"AWS {claim.Card}: não consegui informar o resultado ({e.Message})");
        }
        return true;
    }

    private async Task<AwsRefreshReport> CollectAsync(AwsRefreshClaim claim, CancellationToken ct)
    {
        if (!int.TryParse(claim.Card, out var card) || card <= 0)
            return Failed($"Card inválido: '{claim.Card}'.");
        if (Shell.Bash() is not { } bash)
            return Failed("bash não encontrado (no Windows: Git Bash).");
        await EnsureSkillAsync(bash, ct);
        if (!File.Exists(Script))
            return Failed("A skill aws-deploy não está nesta máquina e a instalação automática falhou — rode: bash ~/.claude/skills/.prmake/prmake-skills.sh update aws-deploy");
        // A coleta grava como a pessoa (0130: chave curta pedida ao executor; antes, a api-key das skills); sem ela, com a
        // credencial do executor (AwsDeploy liberado).
        var token = await UserTokens.ResolveAsync(config, ct, client) ?? config.Token;
        if (string.IsNullOrWhiteSpace(token))
            return Failed("Esta máquina está sem chave do PRMake — refaça a instalação pela tela Skills.");

        var env = new Dictionary<string, string>
        {
            ["PRMAKE_TOKEN"] = token,
            ["PRMAKE_API_BASE"] = ConfigStore.ResolveApiBase(config),
            ["GIT_TERMINAL_PROMPT"] = "0"
        };
        var (code, output) = await Shell.RunAsync(bash, [Script, "collect", card.ToString(), "--request", claim.Id.ToString()],
            ConfigStore.ResolveWorkspace(config), Timeout, ct, env);
        if (code == 0)
            return new AwsRefreshReport { Status = "done" };
        var tail = output.Trim();
        // 0134: "ERRO[código]: texto" do script vira "[fix:código] texto" (a aba AWS mostra o botão da correção).
        var error = FixCodes.FromScriptOutput(tail) ?? tail;
        return Failed(code == -2 ? $"A coleta passou de {Timeout.TotalMinutes:0} min."
            : error.Length <= 400 ? error
            : error.StartsWith("[fix:", StringComparison.Ordinal) ? error[..400] + "…" : "…" + error[^400..]);
    }

    private static DateTimeOffset _lastSkillUpdate = DateTimeOffset.MinValue;
    private static readonly TimeSpan SkillUpdateEvery = TimeSpan.FromMinutes(30);

    /// <summary>
    /// A coleta não abre sessão do Claude, então o hook SessionStart (que atualiza as skills) não roda: o próprio
    /// executor instala a aws-deploy quando falta e a mantém em dia (no máximo a cada 30 min).
    /// </summary>
    private static async Task EnsureSkillAsync(string bash, CancellationToken ct)
    {
        if (File.Exists(Script) && DateTimeOffset.UtcNow - _lastSkillUpdate < SkillUpdateEvery) return;
        var tool = Path.Combine(Paths.ClaudeHome, "skills", ".prmake", "prmake-skills.sh");
        if (!File.Exists(tool))
        {
            Log.Warn("AWS: ferramenta das skills ausente — instale as skills pela tela Skills do PRMake");
            return;
        }
        var missing = !File.Exists(Script);
        var (code, output) = await Shell.RunAsync(bash, [tool, "update", "--quiet", "aws-deploy"], timeout: TimeSpan.FromMinutes(3), ct: ct);
        _lastSkillUpdate = DateTimeOffset.UtcNow;
        if (code != 0)
            Log.Warn($"AWS: atualização da skill aws-deploy falhou ({code}): {output.Split('\n').LastOrDefault()}");
        else if (missing && File.Exists(Script))
            Log.Info("AWS: skill aws-deploy instalada");
    }

    private static AwsRefreshReport Failed(string message) => new() { Status = "failed", Error = message };

    private async Task HeartbeatLoopAsync(Guid id, CancellationToken ct, CancellationTokenSource job)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(HeartbeatEvery, ct); } catch (OperationCanceledException) { return; }
            try
            {
                if ((await client.AwsRefreshHeartbeatAsync(id, ct)).Stop)
                {
                    Log.Warn("AWS: o pedido não é mais deste executor — coleta interrompida");
                    job.Cancel();
                    return;
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested) { Log.Warn($"heartbeat da coleta AWS falhou: {e.Message}"); }
        }
    }
}
