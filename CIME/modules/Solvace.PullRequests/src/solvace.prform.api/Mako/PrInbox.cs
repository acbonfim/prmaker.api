using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.Responses;
using solvace.github.application.Contract;
using solvace.github.domain.Responses;
using solvace.prform.Infra.Contexts;

namespace solvace.prform.Mako;

/// <summary>Um PR aberto na caixa de PRs (barra do topo e monitor "PRs para revisar").</summary>
public sealed class PrInboxItem
{
    public string Repository { get; set; } = string.Empty;
    public int Number { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    /// <summary>Login do GitHub de quem abriu.</summary>
    public string Author { get; set; } = string.Empty;
    /// <summary>Nome no PRMake (quando sabemos quem é) ou o login.</summary>
    public string AuthorName { get; set; } = string.Empty;
    public Guid? AuthorUserId { get; set; }
    public string? AuthorAvatar { get; set; }
    public string Source { get; set; } = string.Empty;
    public string Target { get; set; } = string.Empty;
    public bool Draft { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string? Card { get; set; }
    /// <summary>Registro do PR no PRMake (aberto pelo PRMake); null = aberto direto no GitHub.</summary>
    public int? PrId { get; set; }
    public string? AutoMerge { get; set; }
    public string? AutoMergeBy { get; set; }
    public List<string> RequestedReviewers { get; set; } = [];
    /// <summary>Pediram a sua revisão no GitHub.</summary>
    public bool ReviewRequested { get; set; }
    public bool Mine { get; set; }
    public PullRequestReviewSummary? Reviews { get; set; }
    /// <summary>O que o GitHub deixa fazer agora (aprovar, mesclar, auto-merge, fechar…) e por quê.</summary>
    public PrInboxRules? Rules { get; set; }

    /// <summary>Assinatura no feed do Mako: o PR do PRMake mantém a de antes (<c>pr:{id}</c>).</summary>
    public string Signature => PrId is { } id ? $"pr:{id}" : PrInbox.GitHubSignature(Repository, Number);
}

public sealed class PrInboxResponse
{
    /// <summary>PRs de outras pessoas do time, abertos e fora de rascunho — os mais novos primeiro.</summary>
    public List<PrInboxItem> ToReview { get; set; } = [];
    /// <summary>Os seus PRs abertos (para acompanhar aprovação, mesclar, auto-merge).</summary>
    public List<PrInboxItem> Mine { get; set; } = [];
    public List<string> Repos { get; set; } = [];
    /// <summary>Repositórios que o GitHub não deixou ler (sem acesso, renomeado).</summary>
    public List<string> Errors { get; set; } = [];
    public string? Viewer { get; set; }
    /// <summary>Os filtros do Mako aplicados ("2 autor(es) de PR · repositórios x").</summary>
    public string? Filters { get; set; }
    public DateTimeOffset CheckedAt { get; set; }
}

/// <summary>
/// 0133: caixa de PRs — os PRs abertos nos repositórios do time, inclusive os abertos direto no GitHub (antes só os do PRMake
/// chegavam ao Mako), com os filtros do monitor "PRs para revisar" (autores, repositórios). Lê pela integração do GitHub de quem
/// pede, com ETag (o 304 não gasta o limite) — dá para olhar a cada minuto.
/// </summary>
public sealed partial class PrInbox(IGitHubService github, DefaultContext db, IMakoRepository mako,
    solvace.timeline.application.Contracts.IUserRepository users, ILogger<PrInbox> logger)
{
    /// <summary>Repositórios do time: os que tiveram PR pelo PRMake nestes dias.</summary>
    public static readonly TimeSpan TeamWindow = TimeSpan.FromDays(90);
    public const int MaxRepos = 20;
    public const int MaxReviews = 40;
    private static readonly ConcurrentDictionary<string, (List<string> Repos, DateTimeOffset At)> TeamCache = new();

    public static string GitHubSignature(string repository, int number) => $"gh:{Short(repository).ToLowerInvariant()}#{number}";

    public static string Short(string repository) =>
        repository.Contains('/') ? repository[(repository.LastIndexOf('/') + 1)..] : repository;

    /// <summary>Repositórios do time (os com PR pelo PRMake nos últimos 90 dias, os mais usados primeiro) — cache de 10 min.</summary>
    public async Task<List<string>> TeamReposAsync(CancellationToken ct)
    {
        if (TeamCache.TryGetValue("team", out var c) && DateTimeOffset.UtcNow - c.At < TimeSpan.FromMinutes(10)) return c.Repos;
        var since = DateTimeOffset.UtcNow - TeamWindow;
        var rows = await db.PullRequestsGithub.AsNoTracking().Where(p => p.CreatedAt >= since && p.RepositoryId != "")
            .GroupBy(p => p.RepositoryId).Select(g => new { Repo = g.Key, Count = g.Count() }).ToListAsync(ct);
        var repos = rows.OrderByDescending(r => r.Count).Select(r => r.Repo.Trim())
            .DistinctBy(r => Short(r).ToLowerInvariant()).Take(MaxRepos).ToList();
        TeamCache["team"] = (repos, DateTimeOffset.UtcNow);
        return repos;
    }

    /// <summary>
    /// A caixa de <paramref name="me"/>: PRs abertos dos repositórios (os do filtro ou os do time), separados em "para revisar"
    /// (de outras pessoas, sem rascunho, dos autores escolhidos) e "seus". <paramref name="reviews"/> lê a revisão de cada um.
    /// </summary>
    public async Task<PrInboxResponse> ListAsync(Guid me, MakoTaskOptions options, bool reviews, CancellationToken ct)
    {
        var repos = options.Repos is { Count: > 0 } chosen ? chosen.ToList() : await TeamReposAsync(ct);
        var result = new PrInboxResponse { Repos = repos, Filters = options.Describe(), CheckedAt = DateTimeOffset.UtcNow };
        if (repos.Count == 0) return result;
        // A primeira chamada resolve a integração (fora do paralelo: o serviço guarda o cliente).
        result.Viewer = await github.GetViewerLoginAsync(ct);

        var open = new ConcurrentBag<OpenPullRequestResponse>();
        var errors = new ConcurrentBag<string>();
        using var gate = new SemaphoreSlim(4);
        await Task.WhenAll(repos.Select(async repo =>
        {
            await gate.WaitAsync(ct);
            try
            {
                foreach (var pr in await github.ListOpenPullRequestsAsync(repo, ct)) open.Add(pr);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogInformation(e, "0133: PRs abertos de {Repo} indisponíveis", repo);
                errors.Add(repo);
            }
            finally { gate.Release(); }
        }));
        result.Errors = errors.OrderBy(e => e).ToList();
        if (open.IsEmpty) return result;

        // PRs abertos pelo PRMake: o registro (card, quem abriu) — casados por repositório (nome) + número.
        var numbers = open.Select(p => p.Number).Distinct().ToList();
        var prmake = (await db.PullRequestsGithub.AsNoTracking()
                .Where(p => p.GithubPrNumber != null && numbers.Contains(p.GithubPrNumber.Value))
                .Select(p => new { p.Id, p.RepositoryId, Number = p.GithubPrNumber!.Value, p.CardNumber, p.UserId, p.CreatedAt })
                .ToListAsync(ct))
            .GroupBy(p => (Short(p.RepositoryId).ToLowerInvariant(), p.Number))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.CreatedAt).First());
        // Login do GitHub → pessoa do PRMake (aprendido pela varredura e pelos PRs do PRMake).
        var byLogin = (await mako.GetGitHubLoginsAsync(ct))
            .GroupBy(kv => kv.Value, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Key, StringComparer.OrdinalIgnoreCase);
        var names = new Dictionary<Guid, string?>();

        foreach (var pr in open.OrderByDescending(p => p.CreatedAt))
        {
            prmake.TryGetValue((Short(pr.Repository).ToLowerInvariant(), pr.Number), out var row);
            Guid? who = row?.UserId is { } u && u != Guid.Empty ? u : byLogin.TryGetValue(pr.Author, out var l) ? l : null;
            var mine = who == me || (result.Viewer is { Length: > 0 } v && string.Equals(v, pr.Author, StringComparison.OrdinalIgnoreCase));
            if (!mine && (pr.Draft || !options.AcceptsPrAuthor(who, pr.Author))) continue;
            string? name = null;
            if (who is { } id)
            {
                if (!names.TryGetValue(id, out name))
                {
                    try { name = await users.GetFullNameAsync(id, ct); }
                    catch (Exception e) when (e is not OperationCanceledException) { name = null; }
                    names[id] = name;
                }
            }
            var item = new PrInboxItem
            {
                Repository = pr.Repository, Number = pr.Number, Title = pr.Title, Url = pr.Url, Author = pr.Author,
                AuthorName = string.IsNullOrWhiteSpace(name) ? pr.Author : name.Trim(), AuthorUserId = who, AuthorAvatar = pr.AuthorAvatar,
                Source = pr.Head, Target = pr.Base, Draft = pr.Draft, CreatedAt = pr.CreatedAt, UpdatedAt = pr.UpdatedAt,
                Card = row?.CardNumber is { Length: > 0 } card ? card : CardOf(pr.Head, pr.Title), PrId = row?.Id,
                AutoMerge = pr.AutoMerge, AutoMergeBy = pr.AutoMergeBy, RequestedReviewers = pr.RequestedReviewers,
                ReviewRequested = result.Viewer is { Length: > 0 } vw && pr.RequestedReviewers.Contains(vw, StringComparer.OrdinalIgnoreCase),
                Mine = mine
            };
            (mine ? result.Mine : result.ToReview).Add(item);
        }

        if (reviews)
        {
            using var rgate = new SemaphoreSlim(4);
            await Task.WhenAll(result.ToReview.Concat(result.Mine).Take(MaxReviews).Select(async item =>
            {
                await rgate.WaitAsync(ct);
                try { item.Reviews = await github.GetPullRequestReviewSummaryAsync(item.Repository, item.Number, result.Viewer, ct); }
                catch (Exception e) when (e is not OperationCanceledException) { logger.LogDebug(e, "0133: revisões do PR indisponíveis"); }
                finally { rgate.Release(); }
            }));
        }

        // As regras do GitHub para os botões: uma consulta por repositório com PR na tela.
        var rules = new ConcurrentDictionary<string, RepositoryMergeInfo?>(StringComparer.OrdinalIgnoreCase);
        if (reviews)
        {
            using var mgate = new SemaphoreSlim(4);
            await Task.WhenAll(result.ToReview.Concat(result.Mine).Select(i => i.Repository).Distinct(StringComparer.OrdinalIgnoreCase).Select(async repo =>
            {
                await mgate.WaitAsync(ct);
                try { rules[repo] = await github.GetMergeInfoAsync(repo, ct); }
                catch (Exception e) when (e is not OperationCanceledException) { logger.LogDebug(e, "Regras de merge de {Repo} indisponíveis", repo); }
                finally { mgate.Release(); }
            }));
        }
        foreach (var item in result.ToReview.Concat(result.Mine))
            item.Rules = PrInboxRules.Of(item, rules.TryGetValue(item.Repository, out var info) ? info : null);
        return result;
    }

    /// <summary>
    /// De quem receber os PRs para revisar (tela e Mako): quem abriu PR pelo PRMake em 90 dias, as pessoas com login do GitHub
    /// conhecido e os autores dos PRs abertos agora nos repositórios do time — antes só a primeira parte, e quem abre PR direto
    /// no GitHub aparecia na caixa sem poder ser escolhido. Sem GitHub agora, sai sem os abertos.
    /// </summary>
    public async Task<List<MakoPrAuthor>> AuthorsAsync(Guid me, CancellationToken ct)
    {
        var since = DateTimeOffset.UtcNow - TeamWindow;
        var registered = await db.PullRequestsGithub.AsNoTracking().Where(p => p.CreatedAt >= since && p.UserId != Guid.Empty)
            .GroupBy(p => p.UserId).Select(g => new { UserId = g.Key, Prs = g.Count(), LastAt = g.Max(p => p.CreatedAt) }).ToListAsync(ct);
        var logins = await mako.GetGitHubLoginsAsync(ct);
        PrInboxResponse? inbox = null;
        try { inbox = await ListAsync(me, new MakoTaskOptions(), false, ct); }
        catch (Exception e) when (e is not OperationCanceledException) { logger.LogInformation(e, "PRs abertos indisponíveis para a lista de autores"); }

        var members = await MembersAsync(ct);
        var list = new List<MakoPrAuthor>();
        foreach (var a in WithMembers(MergeAuthors(me, inbox?.Viewer, registered.Select(r => (r.UserId, r.Prs, r.LastAt)), logins, inbox?.ToReview ?? []),
                     members, logins, me, inbox?.Viewer))
        {
            var name = a.Name;
            if (a.UserId is { } id)
            {
                try { name = await users.GetFullNameAsync(id, ct) ?? name; }
                catch (Exception e) when (e is not OperationCanceledException) { logger.LogDebug(e, "nome do autor indisponível"); }
            }
            list.Add(a with { Name = string.IsNullOrWhiteSpace(name) ? a.Login ?? "Pessoa sem nome" : name.Trim() });
        }
        return list.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Junta as fontes de <see cref="AuthorsAsync"/> sem repetir ninguém: pessoa do PRMake pelo id (com o login, se sabemos) e,
    /// para o PR de autor que o PRMake não conhece, o login. Fora: você mesmo (id ou login do GitHub).
    /// </summary>
    public static List<MakoPrAuthor> MergeAuthors(Guid me, string? viewer, IEnumerable<(Guid UserId, int Prs, DateTimeOffset LastAt)> registered,
        IReadOnlyDictionary<Guid, string> logins, IEnumerable<PrInboxItem> open)
    {
        static DateTimeOffset? Latest(DateTimeOffset? a, DateTimeOffset b) => a is { } x && x > b ? x : b;
        var byUser = new Dictionary<Guid, MakoPrAuthor>();
        var byLogin = new Dictionary<string, MakoPrAuthor>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in registered.Where(r => r.UserId != me && r.UserId != Guid.Empty))
            byUser[r.UserId] = new MakoPrAuthor(r.UserId, logins.GetValueOrDefault(r.UserId), string.Empty, r.Prs, 0, r.LastAt);
        foreach (var (id, login) in logins.Where(kv => kv.Key != me && kv.Key != Guid.Empty && !byUser.ContainsKey(kv.Key)))
            byUser[id] = new MakoPrAuthor(id, login, string.Empty, 0, 0, null);
        foreach (var pr in open.Where(p => !p.Mine))
        {
            if (pr.AuthorUserId is { } id && id != Guid.Empty)
            {
                if (id == me) continue;
                var cur = byUser.GetValueOrDefault(id) ?? new MakoPrAuthor(id, null, string.Empty, 0, 0, null);
                byUser[id] = cur with { Login = cur.Login ?? pr.Author, Name = cur.Name.Length > 0 ? cur.Name : pr.AuthorName, Open = cur.Open + 1, LastAt = Latest(cur.LastAt, pr.CreatedAt) };
            }
            else if (!string.IsNullOrWhiteSpace(pr.Author) && !string.Equals(pr.Author, viewer, StringComparison.OrdinalIgnoreCase))
            {
                var cur = byLogin.GetValueOrDefault(pr.Author) ?? new MakoPrAuthor(null, pr.Author, pr.AuthorName, 0, 0, null);
                byLogin[pr.Author] = cur with { Open = cur.Open + 1, LastAt = Latest(cur.LastAt, pr.CreatedAt) };
            }
        }
        var known = byUser.Values.Select(a => a.Login).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. byUser.Values, .. byLogin.Values.Where(a => !known.Contains(a.Login!))];
    }

    /// <summary>
    /// Membros das organizações dos repositórios do time (o dono do plugin e os donos dos repositórios) — todo mundo da
    /// organização pode ser escolhido, não só quem já abriu PR. Sem acesso aos membros (token sem permissão): nenhum.
    /// </summary>
    private async Task<List<string>> MembersAsync(CancellationToken ct)
    {
        try
        {
            var (_, _, owner) = await github.GetAccessAsync(ct);
            var orgs = (await TeamReposAsync(ct)).Select(r => r.Contains('/') ? r[..r.IndexOf('/')] : owner)
                .Prepend(owner).Where(o => !string.IsNullOrWhiteSpace(o)).Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToList();
            var all = new List<string>();
            foreach (var org in orgs)
                all.AddRange((await github.ListOrganizationMembersAsync(org, ct)).Select(m => m.Login));
            return all.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogInformation(e, "Membros da organização do GitHub indisponíveis para a lista de autores");
            return [];
        }
    }

    /// <summary>
    /// Acrescenta os membros da organização que ainda não estão na lista (pelo login): quem já usa o PRMake entra pela pessoa
    /// (id), o resto pelo login. Fora: você mesmo.
    /// </summary>
    public static List<MakoPrAuthor> WithMembers(List<MakoPrAuthor> authors, IEnumerable<string> members, IReadOnlyDictionary<Guid, string> logins,
        Guid me, string? viewer)
    {
        var known = authors.Select(a => a.Login).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var people = authors.Select(a => a.UserId).OfType<Guid>().ToHashSet();
        var byLogin = logins.GroupBy(kv => kv.Value, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Key, StringComparer.OrdinalIgnoreCase);
        var result = new List<MakoPrAuthor>(authors);
        foreach (var login in members)
        {
            if (string.IsNullOrWhiteSpace(login) || known.Contains(login) || string.Equals(login, viewer, StringComparison.OrdinalIgnoreCase)) continue;
            var id = byLogin.TryGetValue(login, out var u) ? u : (Guid?)null;
            if (id == me || (id is { } p && people.Contains(p))) continue;
            result.Add(new MakoPrAuthor(id, login, id is null ? login : string.Empty, 0, 0, null));
            known.Add(login);
        }
        return result;
    }

    /// <summary>Card pelo nome da branch (hotfix/12345, bugfix/…, feature/…) ou pelo título (AB#12345).</summary>
    public static string? CardOf(string? branch, string? title)
    {
        if (branch is { Length: > 0 } && BranchCard().Match(branch) is { Success: true } b) return b.Groups[1].Value;
        if (title is { Length: > 0 } && TitleCard().Match(title) is { Success: true } t) return t.Groups[1].Value;
        return null;
    }

    [GeneratedRegex(@"(?:^|/)(?:hotfix|bugfix|feature|fix|story|us|bug)[/_-](\d{4,7})(?:\D|$)", RegexOptions.IgnoreCase)]
    private static partial Regex BranchCard();

    [GeneratedRegex(@"(?:AB#|#|\b)(\d{5,7})\b")]
    private static partial Regex TitleCard();
}
