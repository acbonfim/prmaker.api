using System.Diagnostics;
using System.Security.Claims;
using Microsoft.Extensions.Options;
using solvace.executionplans.application;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.github.application.Contract;
using solvace.prform.application.UserIntegrations;
using solvace.prform.domain.Extensions;

namespace solvace.prform.Mako;

/// <summary>O que o vigia do relay precisa para olhar o GitHub e o DevOps (só leitura).</summary>
public sealed class MakoWatchConfig
{
    public bool Enabled { get; set; }
    /// <summary>De quanto em quanto tempo o relay olha (PRs e cards).</summary>
    public int PollSeconds { get; set; } = 60;
    /// <summary>Cards mudaram: acorda a API no máximo a cada tanto (os monitores de card não precisam do minuto).</summary>
    public int CardWakeSeconds { get; set; } = (int)MakoCatalog.CardWatchInterval.TotalSeconds;
    /// <summary>Sem mudança nenhuma: acorda a API mesmo assim a cada tanto (monitores pela agenda, lembretes vencidos).</summary>
    public int HeartbeatSeconds { get; set; } = 1800;
    /// <summary>De quanto em quanto tempo o relay pede esta configuração de novo (token renovado, repositórios novos).</summary>
    public int ConfigSeconds { get; set; } = 1800;
    public MakoWatchGitHub? GitHub { get; set; }
    public MakoWatchDevOps? DevOps { get; set; }
    public string? Note { get; set; }
}

public sealed class MakoWatchGitHub
{
    public string ApiBase { get; set; } = "https://api.github.com/";
    public string Token { get; set; } = string.Empty;
    /// <summary>"dono/nome".</summary>
    public List<string> Repos { get; set; } = [];
    /// <summary>global | pessoal — de onde veio o token (o vigia só lê).</summary>
    public string Source { get; set; } = "global";
}

public sealed class MakoWatchDevOps
{
    public string Organization { get; set; } = string.Empty;
    public string Project { get; set; } = string.Empty;
    public string Token { get; set; } = string.Empty;
}

/// <summary>O relay viu mudança: repositórios com PR novo/alterado/fechado e cards alterados (ou só o batimento).</summary>
public sealed class MakoWatchWakeRequest
{
    public List<string>? Repos { get; set; }
    public List<int>? Cards { get; set; }
    public bool Heartbeat { get; set; }
}

public sealed record MakoWatchWakeResult(int People, int Findings, int Reminders, long ElapsedMs, bool Busy = false);

/// <summary>
/// 0133: vigia do Mako na máquina do relay (MonsterASP, sempre ligado). O relay olha o GitHub (lista de PRs abertos com ETag —
/// o 304 não gasta o limite) e o DevOps (ids alterados) a cada minuto e só acorda a API quando algo mudou — o Cloud Run não fica
/// acordado 24 h. Aqui: a configuração que o relay usa e a varredura que o "wake" dispara — os monitores de cada pessoa rodam
/// com a identidade dela (as integrações pessoais dela), sem a tela aberta, e o novo vai para o feed com aviso em tempo real.
/// </summary>
public sealed class MakoWatch(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<MakoWatch> logger)
{
    /// <summary>Tempo máximo de uma varredura (o resto fica para o próximo wake: os mais antigos primeiro).</summary>
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(45);
    /// <summary>A mesma pessoa não é varrida de novo antes disso (wakes em sequência, duas instâncias).</summary>
    public static readonly TimeSpan PersonCooldown = TimeSpan.FromSeconds(20);
    public const int MaxPeople = 60;

    private readonly SemaphoreSlim _running = new(1, 1);

    /// <summary>A chave do relay confere (a mesma do POST /publish).</summary>
    public bool Authorized(string? provided)
    {
        var expected = configuration["RealTime:RelayKey"];
        if (string.IsNullOrWhiteSpace(expected) || string.IsNullOrEmpty(provided)) return false;
        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(provided), System.Text.Encoding.UTF8.GetBytes(expected));
    }

    // ── Configuração para o relay ────────────────────────────────────────────────────────────────

    public async Task<MakoWatchConfig> ConfigAsync(CancellationToken ct)
    {
        var config = new MakoWatchConfig();
        await using var scope = scopes.CreateAsyncScope();
        var repo = scope.ServiceProvider.GetRequiredService<IMakoRepository>();
        var prMonitors = await repo.GetEnabledTasksOfTemplateAsync(MakoCatalog.PrReviewTemplate, ct);
        var cardMonitors = new List<MakoTask>();
        foreach (var key in new[] { MakoCatalog.MentionsTemplate, MakoCatalog.WaitingTemplate, MakoCatalog.UnassignedTemplate })
            cardMonitors.AddRange(await repo.GetEnabledTasksOfTemplateAsync(key, ct));

        if (prMonitors.Count > 0) config.GitHub = await GitHubAsync(prMonitors, ct);
        if (cardMonitors.Count > 0) config.DevOps = await DevOpsAsync(cardMonitors, ct);
        config.Enabled = config.GitHub is not null || config.DevOps is not null || prMonitors.Count + cardMonitors.Count > 0;
        if (prMonitors.Count > 0 && config.GitHub is null) config.Note = "Nenhuma integração do GitHub válida para olhar os PRs.";
        return config;
    }

    /// <summary>
    /// Token só de leitura para o vigia: primeiro o acesso GLOBAL (o <c>GitHub:Token</c> do servidor ou o plugin do GitHub quando
    /// não é de uso pessoal) — o global é só para consulta; o vigia só lista PRs abertos. Sem global, o de quem tem o monitor
    /// ligado (o mais recente que funcionar). Escrever no GitHub nunca é com o global (<c>GitHubService</c> recusa).
    /// </summary>
    private async Task<MakoWatchGitHub?> GitHubAsync(List<MakoTask> monitors, CancellationToken ct)
    {
        var global = configuration.GetValue<string>("GitHub:Token");
        foreach (var owner in monitors.Select(t => t.UserId).Distinct().Take(5).Prepend(Guid.Empty))
        {
            try
            {
                var found = await RunAsAsync(owner, "watch", [], async sp =>
                {
                    var inbox = sp.GetRequiredService<PrInbox>();
                    var repos = (await inbox.TeamReposAsync(ct)).ToList();
                    foreach (var t in monitors)
                        repos.AddRange(t.Options().Repos ?? []);
                    if (owner == Guid.Empty && !string.IsNullOrWhiteSpace(global))
                        return new MakoWatchGitHub { ApiBase = configuration.GetValue<string>("GitHub:ApiBaseUrl") ?? "https://api.github.com/", Token = global,
                            Repos = Qualify(repos, configuration.GetValue<string>("GitHub:Owner")), Source = "global" };
                    // Sem pessoa (owner vazio): só resolve quando o plugin do GitHub é global; pessoal = PersonalIntegrationRequired → próximo.
                    var (apiBase, token, defaultOwner) = await sp.GetRequiredService<IGitHubService>().GetAccessAsync(ct);
                    return new MakoWatchGitHub { ApiBase = apiBase, Token = token, Repos = Qualify(repos, defaultOwner), Source = owner == Guid.Empty ? "global" : "pessoal" };
                });
                if (found is { Token.Length: > 0 }) return found;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogInformation(e, "0133: acesso do GitHub {Owner} não serviu ao vigia", owner == Guid.Empty ? "global" : owner.ToString());
            }
        }
        return null;
    }

    /// <summary>Repositórios como "dono/nome" (o registro guarda só o nome quando é do dono do plugin).</summary>
    public static List<string> Qualify(IEnumerable<string> repos, string? owner) =>
        repos.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim())
            .Select(r => r.Contains('/') ? r : string.IsNullOrWhiteSpace(owner) ? r : $"{owner.Trim()}/{r}")
            .Where(r => r.Contains('/')).Distinct(StringComparer.OrdinalIgnoreCase).Take(40).ToList();

    private async Task<MakoWatchDevOps?> DevOpsAsync(List<MakoTask> monitors, CancellationToken ct)
    {
        var pat = configuration.GetValue<string>("AzureDevOps:PersonalAccessToken");
        if (!string.IsNullOrWhiteSpace(pat) && configuration.GetValue<string>("AzureDevOps:Organization") is { Length: > 0 } org
            && configuration.GetValue<string>("AzureDevOps:Project") is { Length: > 0 } project)
            return new MakoWatchDevOps { Organization = org, Project = project, Token = pat };
        // Sem PAT global na configuração: o plugin do DevOps quando é global (escopo sem pessoa) e, por último, o de quem tem o monitor.
        foreach (var owner in monitors.OrderByDescending(t => t.LastRunAt).Select(t => t.UserId).Distinct().Take(5).Prepend(Guid.Empty))
        {
            try
            {
                var found = await RunAsAsync(owner, "watch", [], async sp =>
                {
                    var c = await sp.GetRequiredService<IPluginConfigurationResolver>().GetEffectiveConfigurationAsync("AzureDevOps Configurations", ct);
                    return new MakoWatchDevOps
                    {
                        Organization = c.GetConfigurationValue("Organization")?.Trim() ?? string.Empty,
                        Project = c.GetConfigurationValue("Project")?.Trim() ?? string.Empty,
                        Token = c.GetConfigurationValue("PersonalAccessToken")?.Trim() ?? string.Empty
                    };
                });
                if (found is { Token.Length: > 0, Organization.Length: > 0, Project.Length: > 0 }) return found;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogInformation(e, "0133: integração do DevOps de {User} não serviu ao vigia", owner);
            }
        }
        return null;
    }

    // ── Varredura (wake) ─────────────────────────────────────────────────────────────────────────

    public async Task<MakoWatchWakeResult> WakeAsync(MakoWatchWakeRequest request, CancellationToken ct)
    {
        // Um wake por vez nesta instância (o relay manda no máximo um por minuto; se o anterior ainda roda, este sobra).
        if (!await _running.WaitAsync(0, ct)) return new MakoWatchWakeResult(0, 0, 0, 0, Busy: true);
        try
        {
            var clock = Stopwatch.StartNew();
            var wake = new MakoWake(request.Repos is { Count: > 0 }, request.Cards is { Count: > 0 });
            var now = DateTimeOffset.UtcNow;
            List<MakoProfile> people;
            await using (var scope = scopes.CreateAsyncScope())
            {
                var mako = scope.ServiceProvider.GetRequiredService<MakoApplication>();
                // As tarefas com IA que venceram (o mesmo tique dos executores) — sem executor ligado, só entram na fila.
                try { await mako.ReleaseDueAsync(ct); }
                catch (Exception e) when (e is not OperationCanceledException) { logger.LogWarning(e, "0133: liberar tarefas do Mako falhou"); }
                people = await scope.ServiceProvider.GetRequiredService<IMakoRepository>().GetSweepCandidatesAsync(now - PersonCooldown, MaxPeople, ct);
            }
            int done = 0, findings = 0, reminders = 0;
            foreach (var person in people)
            {
                if (clock.Elapsed > Budget) break;
                try
                {
                    var (f, r) = await RunAsAsync(person.UserId, person.Name, person.RoleList(), async sp =>
                    {
                        var repo = sp.GetRequiredService<IMakoRepository>();
                        if (!await repo.ClaimSweepAsync(person.UserId, DateTimeOffset.UtcNow - PersonCooldown, DateTimeOffset.UtcNow, ct)) return (0, 0);
                        var mako = sp.GetRequiredService<MakoApplication>();
                        var actor = new MakoActor(person.UserId, person.Name, person.RoleList());
                        if (wake.Prs || person.GitHubLogin is null) await LearnLoginAsync(sp, mako, person.UserId, ct);
                        var found = await mako.RunDueMonitorsAsync(actor, sp.GetRequiredService<IMakoRadar>(), ct, wake);
                        var resolved = await mako.ResolvePastRemindersAsync(person.UserId, ct);
                        return (found, resolved);
                    });
                    done++;
                    findings += f;
                    reminders += r;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    logger.LogWarning(e, "0133: varredura do Mako de {User} falhou", person.UserId);
                }
            }
            if (findings > 0 || reminders > 0)
                logger.LogInformation("0133: vigia do Mako — {People} pessoa(s), {Findings} aviso(s) novo(s), {Reminders} lembrete(s) vencido(s) em {Ms} ms",
                    done, findings, reminders, clock.ElapsedMilliseconds);
            return new MakoWatchWakeResult(done, findings, reminders, clock.ElapsedMilliseconds);
        }
        finally { _running.Release(); }
    }

    /// <summary>Login do GitHub da pessoa (o token dela) — liga os PRs abertos direto no GitHub a quem abriu.</summary>
    private async Task LearnLoginAsync(IServiceProvider sp, MakoApplication mako, Guid userId, CancellationToken ct)
    {
        try { await mako.SetGitHubLoginAsync(userId, await sp.GetRequiredService<IGitHubService>().GetViewerLoginAsync(ct), ct); }
        catch (Exception e) when (e is not OperationCanceledException) { logger.LogDebug(e, "0133: login do GitHub de {User} indisponível", userId); }
    }

    /// <summary>
    /// Roda <paramref name="work"/> num escopo novo com a identidade da pessoa (as integrações pessoais leem a claim ExternalId).
    /// O fluxo é separado (sem o contexto do pedido do relay): trocar o HttpContext aqui não mexe no pedido que chamou.
    /// <paramref name="userId"/> vazio = sem pessoa (só o que é global).
    /// </summary>
    private Task<T> RunAsAsync<T>(Guid userId, string name, IReadOnlyList<string> roles, Func<IServiceProvider, Task<T>> work)
    {
        Task<T> task;
        using (ExecutionContext.SuppressFlow())
        {
            task = Task.Run(async () =>
            {
                await using var scope = scopes.CreateAsyncScope();
                var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
                accessor.HttpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider, User = Principal(userId, name, roles) };
                try { return await work(scope.ServiceProvider); }
                finally { accessor.HttpContext = null; }
            });
        }
        return task;
    }

    public static ClaimsPrincipal Principal(Guid userId, string name, IReadOnlyList<string> roles)
    {
        if (userId == Guid.Empty) return new ClaimsPrincipal(new ClaimsIdentity());
        var claims = new List<Claim> { new("ExternalId", userId.ToString()), new(ClaimTypes.Name, name), new("name", name), new("tokenType", "mako-watch") };
        claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "MakoWatch"));
    }
}
