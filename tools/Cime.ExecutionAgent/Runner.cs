using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;

namespace Cime.ExecutionAgent;

/// <summary>
/// O laço do executor: pergunta ao PRMake se há pedido para esta máquina quando o relay de tempo real ou o sinal de vida
/// avisam (0068), roda até a concorrência
/// configurada, manda o sinal de vida a cada minuto (com versões e o que a máquina alcança), reconcilia pedidos que o
/// PRMake acha que estão aqui mas não estão, roda o doctor a cada 6 h, limpa worktrees e se atualiza sozinho.
/// </summary>
public sealed class Runner(AgentConfig config)
{
    private static readonly TimeSpan ReportEvery = TimeSpan.FromSeconds(60);
    /// <summary>Doctor de hora em hora (e na hora quando a tela pede): um resultado velho confundia a tela.</summary>
    private static readonly TimeSpan DoctorEvery = TimeSpan.FromHours(1);
    private static readonly TimeSpan JanitorEvery = TimeSpan.FromHours(12);

    private readonly ConcurrentDictionary<Guid, (JobRunner Job, Task Task)> _jobs = new();
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _recent = new();
    private WorkerState _state = new();
    private volatile bool _revoked;
    /// <summary>0041: limite da conta do Claude — sem pegar pedidos até aqui (o PRMake também segura).</summary>
    private DateTimeOffset _throttledUntil = DateTimeOffset.MinValue;
    private int _doctorRunning;
    /// <summary>0068: aviso de que pode haver pedido (relay, sinal de vida) — o laço principal consulta a fila.</summary>
    private readonly SemaphoreSlim _wake = new(0, 1);
    /// <summary>0074: aviso para a promoção de PRs (o mesmo sinal do relay; o laço da promoção é independente do limite de pedidos do Claude).</summary>
    private readonly SemaphoreSlim _wakePromotion = new(0, 1);
    private readonly SemaphoreSlim _wakeAws = new(0, 1);
    /// <summary>0121: aviso para o laço da VPN (pedido da tela).</summary>
    private readonly SemaphoreSlim _wakeVpn = new(0, 1);
    private RelayListener? _relay;
    private SetupEngine _setup = null!;

    public async Task<int> RunAsync(CancellationToken stopping)
    {
        if (config.Token is null || config.WorkerId is null)
        {
            Log.Error("executor não registrado — rode: prmake-agent register");
            return 2;
        }

        using var instance = SingleInstance.TryAcquire();
        if (instance is null)
        {
            Log.Error($"já existe um executor rodando nesta máquina (lock {Paths.Lock})");
            return 3;
        }

        using var client = new PrmakeClient(ConfigStore.ResolveApiBase(config), config.Token);
        Log.Info($"executor {Agent.Version} iniciado em {Paths.HostName} (workspace {ConfigStore.ResolveWorkspace(config)})");
        // O job auxiliar derruba e sobe o serviço em ~2 s: espera sem pegar pedido; se nada acontecer, segue.
        if (await Service.FixMacProcessTypeAsync())
            await Delay(TimeSpan.FromSeconds(30), stopping);
        ClaudeSettings.Ensure();
        // 0130: credencial antiga (sem validade) vira o formato novo logo na partida; a nova é renovada na metade da validade.
        await CredentialKeeper.EnsureFreshAsync(config, client, stopping);
        // 0048: sem mapa de repositórios (instalação antiga, executor atualizado antes das skills) → monta agora.
        _ = RepoMap.EnsureAsync(stopping);

        // 0132: máquina recém-conectada pelo Permitir — a preparação automática roda uma vez, já com a tela acompanhando.
        _setup = SetupEngine.ForMachine(config, client);
        if (config.SetupPending)
        {
            config.SetupPending = false;
            ConfigStore.Save(config);
            _ = Task.Run(() => _setup.RunAllAsync(stopping), stopping);
        }
        else
            // Leitor de vídeos das evidências: instala sozinho em segundo plano se faltar (máquinas antigas, sem a pessoa).
            _ = Task.Run(() => _setup.EnsureAsync(FfmpegStep.StepId, stopping), stopping);

        _relay = new RelayListener(client, Wake);
        var background = Task.WhenAll(
            _relay.RunAsync(stopping),
            // 0108: canal local tela ↔ executor (/local/*) no mesmo servidor da tela ao vivo.
            // 0109: + "Meus acessos" (senhas de banco e de ambiente só nesta máquina).
            // 0110: + "Repositórios" (clonar agora, atualizar o gerenciado, escolher entre dois clones).
            // 0121: + "Preparar esta máquina" no painel da VPN.
            new LiveView(config, new LocalChannel([new GitHubLocal(client), new CredentialsLocal(apiBase: ConfigStore.ResolveApiBase(config)),
                new ReposLocal(client), new VpnLocal(config.WorkerId),
                new ClaudeLocal(config, machineKey: client.ClaudeKeyAsync),
                // 0132: "Preparando esta máquina" (Primeiros passos) — ferramentas, Claude Code, login, skills, PRMake no Claude, repositórios.
                new SetupLocal(_setup)], client, config.Name)).RunAsync(stopping),
            Every(() => ReportInterval(_state), () => ReportAsync(client, stopping), stopping),
            Every(DoctorEvery, () => DoctorAsync(client, stopping), stopping, initialDelay: TimeSpan.FromSeconds(5)),
            Every(JanitorEvery, () => Worktrees.CleanAsync(config, client, stopping), stopping, initialDelay: TimeSpan.FromMinutes(2)),
            PromotionLoopAsync(client, stopping),
            AwsDeployLoopAsync(client, stopping),
            // 0121: VPN pela barra do topo (pedido da tela + conferência a cada 15 s).
            VpnLoopAsync(client, stopping),
            // 0126: agenda ao vivo do Mako (Calendário ligado) — a cada 5 min, sem o Claude; manda só quando muda.
            Every(AgendaWatch.Every, () => AgendaTickAsync(client, stopping), stopping, initialDelay: TimeSpan.FromMinutes(1)),
            // 0110: clones adiantados (ManagedRepositoriesPrefetch) logo depois de ligar e a cada 6 h — vazio = nada.
            Every(ManagedPrefetchEvery, () => ManagedPrefetchAsync(client, stopping), stopping, initialDelay: TimeSpan.FromSeconds(30)));

        var failures = 0;
        while (!stopping.IsCancellationRequested)
        {
            if (_revoked)
            {
                await Delay(TimeSpan.FromMinutes(5), stopping);
                continue;
            }
            if (DateTimeOffset.UtcNow < _throttledUntil)
            {
                await Delay(TimeSpan.FromSeconds(30), stopping);
                continue;
            }
            // 0080: pistas — a principal (limite da máquina), a do Especialista do caso (respostas curtas, até 2) e (0085) a
            // dos itens de trabalho (vagas próprias, padrão 2). O PRMake só entrega o que cabe em alguma pista livre.
            var specialists = _jobs.Values.Count(j => j.Job.IsSpecialist);
            var workItems = _jobs.Values.Count(j => j.Job.IsWorkItem);
            // 0102: perguntas da Base Solvace — vagas próprias (alguém espera na tela). 0111: e as ações de IA da tela.
            var baseAsks = _jobs.Values.Count(j => j.Job.IsBaseAsk || j.Job.IsAiGenerate);
            var mainFull = _jobs.Count - specialists - workItems - baseAsks >= Math.Max(1, _state.MaxConcurrency);
            var workItemsFull = workItems >= Math.Max(1, _state.WorkItemSlots);
            if (_state.Status != "active" || (mainFull && specialists >= SpecialistSlots && workItemsFull && baseAsks >= BaseAskSlots))
            {
                await Delay(TimeSpan.FromSeconds(5), stopping);
                continue;
            }

            try
            {
                // 0057: sem long-poll (requisição aberta mantinha a instância cobrada 24 h). 0068: conectado ao relay, só
                // pergunta de novo quando o PRMake avisa; sem relay, a cada 10 s.
                var claim = await client.NextAsync(0, stopping);
                failures = 0;
                if (claim is null)
                {
                    await IdleAsync(client, stopping);
                    continue;
                }
                StartJob(client, claim, stopping);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                break;
            }
            catch (PrmakeException e) when (e.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                _revoked = true;
                Log.Error($"credencial do executor recusada ({e.Message}) — registre a máquina de novo: prmake-agent register");
                Shell.Notify("PRMake", "O executor desta máquina foi revogado — rode: prmake-agent register");
            }
            catch (Exception e)
            {
                failures++;
                var wait = TimeSpan.FromSeconds(Math.Min(60, 2 << Math.Min(failures, 5)));
                Log.Warn($"PRMake indisponível ({e.Message}) — nova tentativa em {wait.TotalSeconds:0} s");
                await Delay(wait, stopping);
            }
        }

        Log.Info("encerrando: devolvendo os pedidos em andamento para a fila");
        foreach (var (job, _) in _jobs.Values) job.Kill("executor desligado");
        await Task.WhenAll(_jobs.Values.Select(j => j.Task));
        try { await background; } catch { /* encerrando */ }
        return 0;
    }

    private static readonly TimeSpan ManagedPrefetchEvery = TimeSpan.FromHours(6);

    /// <summary>0110: clona em segundo plano os repositórios adiantados que faltam no mapa (o da pessoa vence).</summary>
    private async Task ManagedPrefetchAsync(PrmakeClient client, CancellationToken ct)
    {
        if (_revoked || !config.ManagedRepos) return;
        try
        {
            var cloned = await ManagedRepos.PrefetchAsync(client, ct);
            if (cloned > 0) Log.Info($"repositórios gerenciados: {cloned} clone(s) adiantado(s)");
        }
        catch (PrmakeException e) when (e.Status == HttpStatusCode.NotFound)
        {
            // API ainda sem a 0110
        }
    }

    /// <summary>0080: respostas do especialista ao mesmo tempo (o PRMake confere a mesma regra).</summary>
    private const int SpecialistSlots = 2;
    /// <summary>0102: perguntas da Base ao mesmo tempo (o PRMake confere a mesma regra).</summary>
    private const int BaseAskSlots = 2;

    private void StartJob(PrmakeClient client, ClaimResponse claim, CancellationToken stopping)
    {
        var job = new JobRunner(config, client, claim);
        _recent[claim.Request.Id] = DateTimeOffset.UtcNow;
        var task = Task.Run(async () =>
        {
            try
            {
                await job.RunAsync(stopping);
                if (job.ThrottledUntil is { } until && until > _throttledUntil)
                {
                    _throttledUntil = until;
                    var local = until.ToLocalTime();
                    Log.Warn($"limite de uso da conta do Claude — sem pegar pedidos até {local:dd/MM HH:mm}");
                    Shell.Notify("PRMake", $"Limite da conta do Claude atingido — o executor volta às {local:HH:mm}");
                }
            }
            catch (Exception e)
            {
                Log.Error($"card {claim.Request.CardNumber}: erro inesperado no executor: {e}");
                try
                {
                    await client.FinishAsync(claim.Request.Id, new FinishRequest
                    {
                        Outcome = "failed", Retryable = true, Error = $"Erro no executor: {e.Message}"
                    }, CancellationToken.None);
                }
                catch
                {
                    // a trava vence e o PRMake devolve o pedido
                }
            }
            finally
            {
                _jobs.TryRemove(claim.Request.Id, out _);
            }
        }, CancellationToken.None);
        _jobs[claim.Request.Id] = (job, task);
    }

    private async Task ReportAsync(PrmakeClient client, CancellationToken ct)
    {
        try
        {
            var state = await client.ReportAsync(new ReportRequest
            {
                AgentVersion = Agent.Version,
                ClaudeVersion = await ClaudeLocator.VersionAsync(config),
                SkillsVersion = SkillsVersion(),
                Workspace = ConfigStore.ResolveWorkspace(config),
                Capabilities = Capabilities()
            }, ct);
            _state = state;
            _revoked = false;
            if (state.QueueReady) Wake();
            if (state.DoctorRequested)
            {
                Log.Info("diagnóstico pedido pela tela — rodando agora");
                _ = DoctorAsync(client, ct);
            }

            // O PRMake acha que um pedido está aqui, mas não há processo (o executor reiniciou): devolve para a fila.
            foreach (var id in state.ActiveRequestIds.Where(id => !_jobs.ContainsKey(id)))
            {
                if (_recent.TryGetValue(id, out var at) && DateTimeOffset.UtcNow - at < TimeSpan.FromMinutes(1)) continue;
                Log.Warn($"pedido {id} constava neste executor sem processo — devolvendo para a fila");
                await client.FinishAsync(id, new FinishRequest { Outcome = "failed", Retryable = true, Error = "O executor reiniciou durante a execução" }, ct);
            }
            foreach (var old in _recent.Where(kv => DateTimeOffset.UtcNow - kv.Value > TimeSpan.FromMinutes(10)).Select(kv => kv.Key).ToList())
                _recent.TryRemove(old, out _);

            // A api-key da máquina passou a ser de outra pessoa (instalou as skills aqui): registra para ela e reinicia com a
            // credencial nova — sem pedido rodando, para não largar trabalho de quem estava antes no meio.
            if (_jobs.IsEmpty && Registration.OwnerChanged(config.Token, ConfigStore.UserToken()))
            {
                var before = config.WorkerId;
                await Registration.EnsureOwnerAsync(config, ct);
                if (config.WorkerId != before)
                    Updater.Restart();
            }

            await KeysMaintenanceAsync(client, ct);

            if (config.AutoUpdate && _jobs.IsEmpty && state.LatestAgentVersion is { Length: > 0 } latest && Updater.IsNewer(latest, Agent.Version))
            {
                Log.Info($"versão nova do executor publicada ({latest}) — atualizando");
                if (await Updater.UpdateAsync(client, ct))
                    Updater.Restart();
            }
        }
        catch (PrmakeException e) when (e.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            _revoked = true;
        }
        // timeout do HttpClient também é OperationCanceledException: só o desligamento (ct) interrompe
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            Log.Warn($"sinal de vida falhou: {e.Message}");
        }
    }

    /// <summary>
    /// 0130: chaves com validade — renova a credencial do executor, mantém a chave do MCP do Claude Code e, quando nada mais
    /// depende dele, apaga o <c>prmake-token.txt</c>. Falha aqui nunca derruba o sinal de vida.
    /// </summary>
    private async Task KeysMaintenanceAsync(PrmakeClient client, CancellationToken ct)
    {
        try
        {
            await CredentialKeeper.EnsureFreshAsync(config, client, ct);
            await ClaudeMcpKey.EnsureAsync(config, client, ct);
            await LegacyTokenFile.TryRetireAsync(config, client, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            Log.Warn($"manutenção das chaves falhou: {e.Message}");
        }
    }

    private async Task DoctorAsync(PrmakeClient client, CancellationToken ct)
    {
        // Um de cada vez (o pedido da tela pode chegar junto com o de hora em hora).
        if (Interlocked.Exchange(ref _doctorRunning, 1) == 1) return;
        try
        {
            var checks = await Doctor.RunChecksAsync(config, client, ct);
            await client.DoctorAsync(new DoctorRequest { Checks = checks }, ct);
            var problems = checks.Where(c => !c.Ok && c.Severity != "warning").Select(c => c.Name).ToList();
            if (problems.Count > 0)
                Log.Warn($"doctor: problemas em {string.Join(", ", problems)}");
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            Log.Warn($"doctor falhou: {e.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _doctorRunning, 0);
        }
    }

    /// <summary>
    /// Repositórios git na raiz do workspace (e um nível abaixo) e, desde a 0048, o mapa de repositórios da máquina
    /// (<c>repoMap</c>) — a tela mostra o que a máquina alcança.
    /// </summary>
    private JsonElement Capabilities()
    {
        var workspace = ConfigStore.ResolveWorkspace(config);
        var repos = new List<string>();
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(workspace))
            {
                if (Directory.Exists(Path.Combine(dir, ".git"))) repos.Add(Path.GetFileName(dir));
                else if (repos.Count < 200)
                    repos.AddRange(Directory.EnumerateDirectories(dir).Where(d => Directory.Exists(Path.Combine(d, ".git")))
                        .Select(d => Path.GetFileName(dir) + "/" + Path.GetFileName(d)).Take(100));
            }
        }
        catch
        {
            // workspace sumiu
        }
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteStartArray("repos");
            foreach (var r in repos.Take(200)) w.WriteStringValue(r);
            w.WriteEndArray();
            w.WriteString("os", Paths.OsDescription);
            w.WriteBoolean("realtime", _relay?.Connected == true);
            RepoMap.WriteCapabilities(w, RepoMap.Load());
            w.WriteEndObject();
        }
        using var doc = JsonDocument.Parse(buffer.ToArray());
        return doc.RootElement.Clone();
    }

    public static string? SkillsVersion()
    {
        var manifest = Path.Combine(Paths.ClaudeHome, "skills", "analisar-bug", ".prmake-skill.json");
        if (!File.Exists(manifest)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(manifest));
            return doc.RootElement.TryGetProperty("version", out var v) ? v.GetString() : null;
        }
        catch
        {
            return null;
        }
    }

    private static Task Every(TimeSpan interval, Func<Task> action, CancellationToken ct, TimeSpan? initialDelay = null) =>
        Every(() => interval, action, ct, initialDelay);

    /// <summary>Sinal de vida: 60 s; mais cedo quando o PRMake pede (relay falhando — o aviso de fila pode não chegar).</summary>
    private static TimeSpan ReportInterval(WorkerState state) =>
        state.ReportEverySeconds is int s and > 0 ? TimeSpan.FromSeconds(Math.Clamp(s, 10, 120)) : ReportEvery;

    private static async Task Every(Func<TimeSpan> interval, Func<Task> action, CancellationToken ct, TimeSpan? initialDelay = null)
    {
        await Delay(initialDelay ?? TimeSpan.Zero, ct);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await action();
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                // um laço de fundo nunca morre (sem o sinal de vida o executor não se atualiza nem se reporta)
                Log.Warn($"tarefa de fundo falhou: {e.Message}");
            }
            await Delay(interval(), ct);
        }
    }

    /// <summary>
    /// Espera com a fila vazia. 1.9.1: com o relay conectado mas o PRMake avisando que ele está falhando
    /// (<c>reportEverySeconds</c>), o aviso de "tem pedido" pode não chegar — a pergunta da Base ficou 71 s na fila (2026-11-25):
    /// consulta a cada <see cref="NextPollEvery"/>, como sem relay.
    /// </summary>
    public static TimeSpan IdleWait(bool relayConnected, WorkerState state) =>
        relayConnected && state.ReportEverySeconds is not > 0 ? IdleWithRelay : NextPollEvery;

    /// <summary>1.9.2: com o relay falhando, pergunta "tem pedido?" (1 consulta) a cada <see cref="ReadyPollEvery"/>.</summary>
    public static readonly TimeSpan ReadyPollEvery = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Fila vazia. Relay em ordem: espera o aviso (ou a reserva). Relay falhando: a cada <see cref="ReadyPollEvery"/> pergunta
    /// ao PRMake se há pedido (o next completo custa ~11 consultas e passava a cada 10 s — 15 s de fila numa pergunta da Base).
    /// </summary>
    private async Task IdleAsync(PrmakeClient client, CancellationToken stopping)
    {
        var wait = IdleWait(_relay?.Connected == true, _state);
        if (_state.ReportEverySeconds is not > 0)
        {
            await WaitWakeAsync(wait, stopping);
            return;
        }
        var until = DateTimeOffset.UtcNow + wait;
        while (!stopping.IsCancellationRequested && DateTimeOffset.UtcNow < until)
        {
            if (await WaitWakeAsync(ReadyPollEvery, stopping)) return;
            try
            {
                if (await client.ReadyAsync(stopping)) return;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return; // o next mostra o erro (e espera do jeito de sempre)
            }
            if (_state.ReportEverySeconds is not > 0) return; // o relay voltou
        }
    }

    /// <summary>Intervalo entre consultas da fila quando está vazia e o relay de tempo real não está conectado.</summary>
    private static readonly TimeSpan NextPollEvery = TimeSpan.FromSeconds(10);
    /// <summary>Conectado ao relay: reserva (o aviso do relay e o queueReady do sinal de vida, a cada minuto, vêm antes).</summary>
    private static readonly TimeSpan IdleWithRelay = TimeSpan.FromMinutes(10);

    private void Wake()
    {
        try
        {
            if (_wake.CurrentCount == 0) _wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // já avisado
        }
        try
        {
            if (_wakePromotion.CurrentCount == 0) _wakePromotion.Release();
        }
        catch (SemaphoreFullException)
        {
            // já avisado
        }
        try
        {
            if (_wakeAws.CurrentCount == 0) _wakeAws.Release();
        }
        catch (SemaphoreFullException)
        {
            // já avisado
        }
        try
        {
            if (_wakeVpn.CurrentCount == 0) _wakeVpn.Release();
        }
        catch (SemaphoreFullException)
        {
            // já avisado
        }
    }

    /// <summary>
    /// 0121: VPN pela barra do topo. Laço próprio, sem o Claude: o pedido da tela (acordado pelo relay; sem ele, a cada
    /// conferência) e a conferência do estado a cada 15 s — o PRMake só recebe quando muda.
    /// </summary>
    private AgendaWatch? _agenda;

    /// <summary>0126: um passo do vigia da agenda (nunca derruba o executor).</summary>
    private async Task AgendaTickAsync(PrmakeClient client, CancellationToken stopping)
    {
        if (_revoked) return;
        _agenda ??= new AgendaWatch(client);
        try { await _agenda.TickAsync(stopping); }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        catch (Exception e) { Log.Warn($"agenda do Mako: {e.Message}"); }
    }

    private async Task VpnLoopAsync(PrmakeClient client, CancellationToken stopping)
    {
        var runner = new VpnRunner(client, () => VpnSettings.Load(), s => new VpnEngine(s), VpnDetector.DetectAsync);
        await Delay(TimeSpan.FromSeconds(10), stopping);
        var woke = true;
        var failures = 0;
        var lastPoll = DateTimeOffset.MinValue;
        while (!stopping.IsCancellationRequested)
        {
            if (_revoked)
            {
                await Delay(TimeSpan.FromMinutes(5), stopping);
                continue;
            }
            try
            {
                // Com o relay, só pergunta pelo pedido quando acordado; sem ele, a cada 15 s (a conferência é a cada 5 s).
                var poll = woke || (_relay?.Connected != true && DateTimeOffset.UtcNow - lastPoll >= VpnRunner.CommandPollEvery);
                if (poll) lastPoll = DateTimeOffset.UtcNow;
                await runner.TickAsync(poll, stopping);
                failures = 0;
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                break;
            }
            catch (PrmakeException e) when (e.Status == HttpStatusCode.NotFound)
            {
                // API ainda sem a 0121
                await Delay(TimeSpan.FromMinutes(30), stopping);
                continue;
            }
            catch (Exception e)
            {
                // A VPN acabou de cair ou subir: a rede troca de caminho e a primeira chamada costuma falhar — tenta logo.
                failures++;
                var wait = TimeSpan.FromSeconds(Math.Min(120, 3 << Math.Min(failures - 1, 5)));
                Log.Warn($"VPN: {e.Message} — nova tentativa em {wait.TotalSeconds:0} s");
                await Delay(wait, stopping);
                continue;
            }
            try { woke = await _wakeVpn.WaitAsync(VpnRunner.CheckEvery, stopping); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>
    /// 0100: coletas da AWS pedidas pela aba AWS da Bancada (ou o acompanhamento do deploy). Laço próprio, sem o Claude —
    /// não ocupa vaga de execução nem espera o limite da conta. Acordado pelo relay; sem ele, no ritmo da fila.
    /// </summary>
    private async Task AwsDeployLoopAsync(PrmakeClient client, CancellationToken stopping)
    {
        var runner = new AwsDeployRunner(config, client);
        await Delay(TimeSpan.FromSeconds(20), stopping);
        var failures = 0;
        while (!stopping.IsCancellationRequested)
        {
            if (_revoked || _state.Status != "active")
            {
                await Delay(TimeSpan.FromSeconds(30), stopping);
                continue;
            }
            try
            {
                if (await runner.RunNextAsync(stopping))
                {
                    failures = 0;
                    continue;
                }
                failures = 0;
                try { await _wakeAws.WaitAsync(_relay?.Connected == true ? IdleWithRelay : NextPollEvery, stopping); }
                catch (OperationCanceledException) { }
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                break;
            }
            catch (PrmakeException e) when (e.Status == System.Net.HttpStatusCode.NotFound)
            {
                // API ainda sem a 0100: tenta de novo bem mais tarde
                await Delay(TimeSpan.FromMinutes(30), stopping);
            }
            catch (Exception e)
            {
                failures++;
                var wait = TimeSpan.FromSeconds(Math.Min(120, 5 << Math.Min(failures, 5)));
                Log.Warn($"coleta AWS: {e.Message} — nova tentativa em {wait.TotalSeconds:0} s");
                await Delay(wait, stopping);
            }
        }
    }

    /// <summary>
    /// 0074: promoção de PRs em lote (cherry-pick com git local). Laço próprio — um item por vez nesta máquina — para não
    /// esperar o limite de pedidos do Claude. Acordado pelo relay; sem ele, consulta no mesmo ritmo da fila.
    /// </summary>
    private async Task PromotionLoopAsync(PrmakeClient client, CancellationToken stopping)
    {
        var runner = new PromotionRunner(config, client);
        // Nenhum git pode parar pedindo senha: sem terminal, falha com a mensagem.
        Environment.SetEnvironmentVariable("GIT_TERMINAL_PROMPT", "0");
        await Delay(TimeSpan.FromSeconds(15), stopping);
        var failures = 0;
        while (!stopping.IsCancellationRequested)
        {
            if (_revoked || _state.Status != "active")
            {
                await Delay(TimeSpan.FromSeconds(30), stopping);
                continue;
            }
            try
            {
                if (await runner.RunNextAsync(stopping))
                {
                    failures = 0;
                    continue; // pode ter mais itens na fila
                }
                failures = 0;
                try { await _wakePromotion.WaitAsync(_relay?.Connected == true ? IdleWithRelay : NextPollEvery, stopping); }
                catch (OperationCanceledException) { }
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                failures++;
                var wait = TimeSpan.FromSeconds(Math.Min(120, 5 << Math.Min(failures, 5)));
                Log.Warn($"promoção: {e.Message} — nova tentativa em {wait.TotalSeconds:0} s");
                await Delay(wait, stopping);
            }
        }
    }

    /// <summary>true = acordado (aviso do relay ou queueReady do sinal de vida); false = venceu o tempo.</summary>
    private async Task<bool> WaitWakeAsync(TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            return await _wake.WaitAsync(timeout, ct);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private static async Task Delay(TimeSpan delay, CancellationToken ct)
    {
        if (delay <= TimeSpan.Zero) return;
        try
        {
            await Task.Delay(delay, ct);
        }
        catch (OperationCanceledException)
        {
        }
    }
}

/// <summary>Um executor por máquina (lock exclusivo num arquivo).</summary>
public static class SingleInstance
{
    public static IDisposable? TryAcquire()
    {
        Directory.CreateDirectory(Paths.Root);
        try
        {
            return new FileStream(Paths.Lock, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
    }
}
