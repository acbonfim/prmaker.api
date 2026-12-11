using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Http;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Octokit;
using solvace.github.domain.Options;
using solvace.github.application.Contract;
using solvace.github.domain.Responses;
using solvace.prform.application;
using solvace.prform.application.UserIntegrations;
using Cime.BuildingBlocks.Cache;
using solvace.prform.domain.Entities;
using solvace.prform.domain.Enums;
using solvace.prform.domain.Extensions;

namespace solvace.github.application.Services;

public partial class GitHubService : IGitHubService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private const int RepositoriesCacheMinutes = 10;
    private const int StatusCacheMinutes = 1;
    private const int BaseFailuresCacheMinutes = 10;
    private const int StatusMaxParallelism = 5;
    private const int RateLimitWarningThreshold = 100;
    private static readonly TimeSpan StatusRequestTimeout = TimeSpan.FromSeconds(5);

    private const string PluginName = "Github Configurations";

    private readonly IPluginConfigurationResolver _configurationResolver;
    private readonly ICacheService _cacheService;
    private readonly ILogger<GitHubService> _logger;

    // Configuração e cliente da requisição: token global, ou o do usuário quando o plugin é de uso
    // pessoal (feature 0002). Criados em EnsureClientAsync, no início de cada operação.
    private PluginConfiguration? _config;
    private GitHubClient? _gitHubClient;
    private string _tokenScope = string.Empty;
    private string _token = string.Empty;
    /// <summary>0133: o token é da pessoa da requisição (integração pessoal) — só assim o PRMake altera algo no GitHub.</summary>
    private bool _personal;
    private Uri _apiBase = GitHubClient.GitHubApiUrl;

    private readonly solvace.github.application.Connection.IGitHubConnectionService? _connections;

    public GitHubService(IOptions<GitHubOptions> options, IHttpClientFactory httpClientFactory, IPluginConfigurationResolver configurationResolver, ICacheService cacheService, ILogger<GitHubService> logger,
        solvace.github.application.Connection.IGitHubConnectionService? connections = null)
    {
        _connections = connections;
        _logger = logger;
        _httpClientFactory = httpClientFactory;
        _configurationResolver = configurationResolver;
        _cacheService = cacheService;
    }

    /// <summary>
    /// Resolve a configuração efetiva e cria o cliente com o token dela. Lança
    /// PersonalIntegrationRequiredException (→ 403) se o plugin for pessoal e o usuário não
    /// configurou. Chamar no início de cada operação, fora de try/catch.
    /// </summary>
    private async Task EnsureClientAsync(CancellationToken cancellationToken)
    {
        if (_gitHubClient is not null)
            return;

        _config = await _configurationResolver.GetEffectiveConfigurationAsync(PluginName, cancellationToken);
        _personal = await _configurationResolver.IsUserValueAsync(PluginName, "Token", cancellationToken);
        var token = _config.GetConfigurationValue("Token");
        if (string.IsNullOrEmpty(token))
            throw new InvalidOperationException("Token GitHub não configurado");

        // ApiBaseUrl (opcional no plugin): GitHub Enterprise — padrão https://api.github.com/.
        var apiBase = _config.GetConfigurationValue("ApiBaseUrl");
        _apiBase = Uri.TryCreate(apiBase, UriKind.Absolute, out var customBase) ? customBase : GitHubClient.GitHubApiUrl;
        // 0108: GitHub conectado pelo app OAuth — o token vence em 8 h: renova antes (uma renovação por vez por usuário) e,
        // se o GitHub ainda responder 401, renova e repete a chamada uma vez. Token colado/gh: nada muda.
        var renewable = false;
        if (_connections is not null && _configurationResolver.CurrentUserExternalId is { } user)
            (token, renewable) = await _connections.ResolveTokenAsync(user, token, cancellationToken);
        _token = token;

        if (renewable)
        {
            var refresh = new Connection.OAuthRefreshHandler(
                ct => _connections!.ForceRefreshAsync(_configurationResolver.CurrentUserExternalId!.Value, _token, ct),
                fresh =>
                {
                    _token = fresh;
                    if (_gitHubClient is not null) _gitHubClient.Credentials = new Credentials(fresh);
                })
            {
                InnerHandler = Octokit.Internal.HttpMessageHandlerFactory.CreateDefault()
            };
            _gitHubClient = new GitHubClient(new Octokit.Connection(new ProductHeaderValue("SolvacePRForm"), _apiBase,
                new Octokit.Internal.InMemoryCredentialStore(new Credentials(token)), new Octokit.Internal.HttpClientAdapter(() => refresh),
                new Octokit.Internal.SimpleJsonSerializer()));
        }
        else
        {
            _gitHubClient = new GitHubClient(new ProductHeaderValue("SolvacePRForm"), _apiBase)
            {
                Credentials = new Credentials(token)
            };
        }

        // Caches de repositórios/status separados por token: o que se enxerga depende das permissões dele.
        _tokenScope = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(token)))[..16];
    }

    /// <summary>
    /// 0133: toda operação que ALTERA algo no GitHub (abrir/editar/fechar PR, aprovar, mesclar, auto-merge, comentar, pedir revisão)
    /// só com a integração pessoal de quem pediu — o token global do servidor fica só para consulta. Sem o token da pessoa:
    /// 403 (PERSONAL_INTEGRATION_REQUIRED) e nada é enviado ao GitHub.
    /// </summary>
    private async Task EnsureWriteClientAsync(CancellationToken cancellationToken)
    {
        await EnsureClientAsync(cancellationToken);
        if (!_personal)
            throw new PersonalIntegrationRequiredException([PluginName],
                "Alterações no GitHub (abrir, editar, fechar, aprovar ou mesclar PR, auto-merge, comentar) só são feitas com a sua integração " +
                "pessoal do GitHub — o acesso global do PRMake é só para consulta. Conecte o seu GitHub em Minhas integrações.");
    }

    private PluginConfiguration Config =>
        _config ?? throw new InvalidOperationException("Configuração do GitHub não resolvida");

    private GitHubClient Client =>
        _gitHubClient ?? throw new InvalidOperationException("Cliente do GitHub não inicializado");

    public async Task<PullRequestResponse?> CreatePullRequestAsync(string sourceBranch, string targetBranch, string title, bool draft, string? descriptionRaw, CancellationToken cancellationToken = default, string? repository = null)
    {
        await EnsureWriteClientAsync(cancellationToken);

        var repositoryId = string.IsNullOrWhiteSpace(repository) ? Config.GetConfigurationValue("Repo") : repository.Trim();
        var (owner, repo) = ResolveRepository(repositoryId);
        if (string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(repo))
            return new PullRequestResponse { Error = "Configurações do GitHub (owner/repo) não encontradas" };
        if (string.IsNullOrWhiteSpace(sourceBranch) || string.IsNullOrWhiteSpace(targetBranch) || string.IsNullOrWhiteSpace(title))
            return new PullRequestResponse { Error = "Parâmetro 'sourceBranch', 'targetBranch' ou 'title' é obrigatório" };

        var description = NormalizeBody(descriptionRaw);
        var head = sourceBranch.Replace("refs/heads/", string.Empty);
        var @base = targetBranch.Replace("refs/heads/", string.Empty);

        try
        {
            await Client.Repository.Branch.Get(owner, repo, head);
        }
        catch
        {
            return new PullRequestResponse { Error = $"Branch '{head}' não encontrada no repositório '{repo}'" };
        }

        try
        {
            await Client.Repository.Branch.Get(owner, repo, @base);
        }
        catch
        {
            return new PullRequestResponse { Error = $"Branch '{@base}' não encontrada no repositório '{repo}'" };
        }

        var newPr = new NewPullRequest(title, head, @base)
        {
            Body = description,
            Draft = draft
        };

        try
        {
            var pr = await Client.PullRequest.Create(owner, repo, newPr);
            CacheStatus(pr, repositoryId!);
            return ToPullRequestResponse(pr, repositoryId!);
        }
        catch (ApiValidationException e) when (IsPullRequestAlreadyExists(e))
        {
            // Idempotência: já existe PR aberto para head→base, devolve o existente.
            var existing = await FindOpenPullRequestAsync(owner, repo, head, @base);
            if (existing is null)
                return new PullRequestResponse { Error = $"Já existe um PR para '{head}' → '{@base}', mas não foi possível localizá-lo" };

            CacheStatus(existing, repositoryId!);
            var response = ToPullRequestResponse(existing, repositoryId!);
            response.AlreadyExisted = true;
            return response;
        }
        catch (NotFoundException)
        {
            return new PullRequestResponse { Error = "Repositório ou branches não encontrados" };
        }
        catch (ApiValidationException e)
        {
            return new PullRequestResponse { Error = $"Validação da PR falhou na API: {DescribeApiError(e)}" };
        }
        catch (ApiException e)
        {
            return new PullRequestResponse { Error = $"Erro na API do GitHub: {DescribeApiError(e)}" };
        }
        catch (Exception)
        {
            return new PullRequestResponse { Error = "Erro ao criar PR" };
        }
    }

    public async Task<PullRequestResponse?> UpdatePullRequestAsync(string repository, int number, string title, string? descriptionRaw, CancellationToken cancellationToken = default)
    {
        await EnsureWriteClientAsync(cancellationToken);

        if (string.IsNullOrWhiteSpace(repository) || number <= 0 || string.IsNullOrWhiteSpace(title))
            return new PullRequestResponse { Error = "Parâmetro 'repository', 'number' ou 'title' é obrigatório" };
        var (owner, repo) = ResolveRepository(repository);
        if (string.IsNullOrWhiteSpace(owner))
            return new PullRequestResponse { Error = "Configurações do GitHub (owner) não encontradas" };

        var update = new PullRequestUpdate
        {
            Title = title,
            // String vazia limpa a descrição no GitHub; null manteria a anterior.
            Body = NormalizeBody(descriptionRaw) ?? string.Empty
        };

        try
        {
            var pr = await Client.PullRequest.Update(owner, repo, number, update);
            CacheStatus(pr, repository);
            return ToPullRequestResponse(pr, repository);
        }
        catch (NotFoundException)
        {
            return new PullRequestResponse { Error = $"PR #{number} não encontrado no repositório '{repository}'" };
        }
        catch (ApiException e)
        {
            return new PullRequestResponse { Error = $"Erro na API do GitHub: {DescribeApiError(e)}" };
        }
    }

    /// <summary>
    /// Troca o status do PR no GitHub (feature 0007). CLOSED fecha e OPEN reabre (REST);
    /// DRAFT ↔ OPEN (pronto para revisão) só existe na API GraphQL (convertPullRequestToDraft /
    /// markPullRequestReadyForReview). Mesmo status do atual = nada muda. MERGED não muda.
    /// </summary>
    public async Task<PullRequestResponse?> SetPullRequestStatusAsync(string repository, int number, string targetStatus, CancellationToken cancellationToken = default)
    {
        await EnsureWriteClientAsync(cancellationToken);

        var target = (targetStatus ?? string.Empty).Trim().ToUpperInvariant();
        if (target is not (PullRequestStatusTarget.Open or PullRequestStatusTarget.Draft or PullRequestStatusTarget.Closed))
            return new PullRequestResponse { Error = $"Status '{targetStatus}' inválido — use OPEN, DRAFT ou CLOSED" };
        if (string.IsNullOrWhiteSpace(repository) || number <= 0)
            return new PullRequestResponse { Error = "Parâmetro 'repository' ou 'number' é obrigatório" };
        var (owner, repo) = ResolveRepository(repository);
        if (string.IsNullOrWhiteSpace(owner))
            return new PullRequestResponse { Error = "Configurações do GitHub (owner) não encontradas" };

        try
        {
            var pr = await Client.PullRequest.Get(owner, repo, number);
            if (pr.Merged)
                return new PullRequestResponse { Error = $"PR #{number} já foi mergeado — o status não pode mais mudar" };

            var closed = pr.State.Value == ItemState.Closed;
            var current = closed ? PullRequestStatusTarget.Closed : pr.Draft ? PullRequestStatusTarget.Draft : PullRequestStatusTarget.Open;

            if (current != target)
            {
                if (target == PullRequestStatusTarget.Closed)
                {
                    pr = await Client.PullRequest.Update(owner, repo, number, new PullRequestUpdate { State = ItemState.Closed });
                }
                else
                {
                    // OPEN/DRAFT a partir de CLOSED: reabre antes (a conversão de draft exige PR aberto).
                    if (closed)
                        pr = await Client.PullRequest.Update(owner, repo, number, new PullRequestUpdate { State = ItemState.Open });

                    var wantDraft = target == PullRequestStatusTarget.Draft;
                    if (pr.Draft != wantDraft)
                    {
                        var mutation = wantDraft ? "convertPullRequestToDraft" : "markPullRequestReadyForReview";
                        var error = await RunPullRequestMutationAsync(mutation, pr.NodeId, cancellationToken);
                        if (error is not null)
                            return new PullRequestResponse { Error = error };
                        pr = await Client.PullRequest.Get(owner, repo, number);
                    }
                }
            }

            CacheStatus(pr, repository);
            return ToPullRequestResponse(pr, repository);
        }
        catch (NotFoundException)
        {
            return new PullRequestResponse { Error = $"PR #{number} não encontrado no repositório '{repository}'" };
        }
        catch (ApiException e)
        {
            return new PullRequestResponse { Error = $"Erro na API do GitHub: {DescribeApiError(e)}" };
        }
    }

    /// <summary>Mutação GraphQL sobre um PR (pelo node id). Devolve a mensagem de erro, ou null se deu certo.</summary>
    private async Task<string?> RunPullRequestMutationAsync(string mutation, string nodeId, CancellationToken cancellationToken)
    {
        // api.github.com → https://api.github.com/graphql. GitHub Enterprise: o Octokit usa
        // <host>/api/v3/ para a REST e o GraphQL fica em <host>/api/graphql.
        var graphqlUrl = string.Equals(_apiBase.Host, GitHubClient.GitHubApiUrl.Host, StringComparison.OrdinalIgnoreCase)
            ? new Uri(GitHubClient.GitHubApiUrl, "graphql")
            : new Uri(_apiBase.GetLeftPart(UriPartial.Authority) + "/api/graphql");

        var payload = JsonSerializer.Serialize(new
        {
            query = $"mutation($id: ID!) {{ {mutation}(input: {{ pullRequestId: $id }}) {{ pullRequest {{ isDraft }} }} }}",
            variables = new { id = nodeId }
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, graphqlUrl)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);
        request.Headers.UserAgent.ParseAdd("SolvacePRForm");

        var http = _httpClientFactory.CreateClient();
        http.Timeout = TimeSpan.FromSeconds(30);
        using var response = await http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
            return $"Erro na API do GitHub (GraphQL {(int)response.StatusCode}): {Truncate(body, 300)}";

        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
        {
            var messages = errors.EnumerateArray()
                .Select(e => e.TryGetProperty("message", out var m) ? m.GetString() : null)
                .Where(m => !string.IsNullOrWhiteSpace(m));
            return $"Erro na API do GitHub: {string.Join("; ", messages)}";
        }
        return null;
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max] + "…";

    /// <summary>
    /// Todos os repositórios (não arquivados) que o usuário do token acessa — próprios, de
    /// colaborador e das organizações. Id = nome quando o dono é o Owner do plugin (formato já
    /// usado nos registros existentes) e "dono/nome" para os demais.
    /// </summary>
    public async Task<IReadOnlyList<RepositoryResponse>> ListRepositoriesAsync(CancellationToken cancellationToken = default)
    {
        await EnsureClientAsync(cancellationToken);

        var owner = Config.GetConfigurationValue("Owner") ?? string.Empty;

        return await _cacheService.GetOrCreateAsync<IReadOnlyList<RepositoryResponse>>(
            $"github:repositories:{_tokenScope}:{owner}",
            async () =>
            {
                var repositories = await Client.Repository.GetAllForCurrent(new RepositoryRequest
                {
                    Affiliation = RepositoryAffiliation.All,
                    Sort = RepositorySort.FullName
                });

                return repositories
                    .Where(r => !r.Archived)
                    .Select(r =>
                    {
                        var id = string.Equals(r.Owner?.Login, owner, StringComparison.OrdinalIgnoreCase) ? r.Name : r.FullName;
                        return new RepositoryResponse
                        {
                            Id = id,
                            Label = id,
                            Private = r.Private,
                            DefaultBranch = r.DefaultBranch ?? string.Empty
                        };
                    })
                    // Repos do Owner do plugin primeiro, depois os demais; alfabético dentro de cada grupo.
                    .OrderBy(r => r.Id.Contains('/'))
                    .ThenBy(r => r.Id, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            },
            RepositoriesCacheMinutes);
    }

    public async Task<IReadOnlyList<PullRequestStatusResponse>> GetPullRequestsStatusAsync(IEnumerable<(string Repository, int Number)> pullRequests, CancellationToken cancellationToken = default, bool bypassCache = false)
    {
        await EnsureClientAsync(cancellationToken);

        var owner = Config.GetConfigurationValue("Owner");
        var targets = pullRequests
            .Where(p => !string.IsNullOrWhiteSpace(p.Repository) && p.Number > 0)
            .Distinct()
            .ToList();

        if (targets.Count == 0)
            return Array.Empty<PullRequestStatusResponse>();
        if (string.IsNullOrWhiteSpace(owner))
            return targets.Select(t => new PullRequestStatusResponse
            {
                Repository = t.Repository, Number = t.Number, Error = "Configurações do GitHub (owner) não encontradas"
            }).ToList();

        // Consultas em paralelo com limite, para não estourar o rate limit secundário do GitHub.
        using var throttle = new SemaphoreSlim(StatusMaxParallelism);
        var tasks = targets.Select(async t =>
        {
            var cacheKey = StatusCacheKey(owner, t.Repository, t.Number);
            if (!bypassCache && _cacheService.TryGetValue<PullRequestStatusResponse>(cacheKey, out var cached) && cached is not null)
                return cached;

            await throttle.WaitAsync(cancellationToken);
            try
            {
                // Octokit não aceita CancellationToken: o timeout evita que um PR lento segure a listagem.
                var (prOwner, prRepo) = ResolveRepository(t.Repository);
                var pr = await Client.PullRequest.Get(prOwner, prRepo, t.Number)
                    .WaitAsync(StatusRequestTimeout, cancellationToken);
                var status = new PullRequestStatusResponse
                {
                    Repository = t.Repository,
                    Number = t.Number,
                    Status = PullRequestGithubStatus.From(pr.State.StringValue, pr.Merged),
                    IsDraft = pr.Draft,
                    MergedAt = pr.MergedAt,
                    ClosedAt = pr.ClosedAt
                };
                _cacheService.Set(cacheKey, status, StatusCacheMinutes);
                return status;
            }
            catch (NotFoundException)
            {
                return new PullRequestStatusResponse { Repository = t.Repository, Number = t.Number, Error = "PR não encontrado" };
            }
            catch (ApiException e)
            {
                return new PullRequestStatusResponse { Repository = t.Repository, Number = t.Number, Error = DescribeApiError(e) };
            }
            catch (TimeoutException)
            {
                _logger.LogWarning("Timeout ao consultar status do PR {Repository}#{Number} no GitHub", t.Repository, t.Number);
                return new PullRequestStatusResponse { Repository = t.Repository, Number = t.Number, Error = "Tempo esgotado ao consultar o GitHub" };
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Falha de rede etc.: devolve o item com erro (o chamador usa o status persistido).
                _logger.LogWarning(e, "Falha ao consultar status do PR {Repository}#{Number} no GitHub", t.Repository, t.Number);
                return new PullRequestStatusResponse { Repository = t.Repository, Number = t.Number, Error = "Falha ao consultar o GitHub" };
            }
            finally
            {
                throttle.Release();
            }
        });

        var result = await Task.WhenAll(tasks);
        LogRateLimit();
        return result;
    }

    public async Task<PullRequestChecksResponse> GetPullRequestChecksAsync(string repository, int number, CancellationToken cancellationToken = default)
    {
        await EnsureClientAsync(cancellationToken);
        var owner = Config.GetConfigurationValue("Owner") ?? string.Empty;
        var cacheKey = $"github:pr-checks:{_tokenScope}:{owner}/{repository}#{number}";
        if (_cacheService.TryGetValue<PullRequestChecksResponse>(cacheKey, out var cached) && cached is not null)
            return cached;

        var result = new PullRequestChecksResponse { Repository = repository, Number = number };
        try
        {
            var (prOwner, prRepo) = ResolveRepository(repository);
            var pr = await Client.PullRequest.Get(prOwner, prRepo, number).WaitAsync(StatusRequestTimeout, cancellationToken);
            var sha = pr.Head.Sha;
            result.HeadSha = sha;
            var runs = await Client.Check.Run.GetAllForReference(prOwner, prRepo, sha).WaitAsync(StatusRequestTimeout, cancellationToken);
            var statuses = await Client.Repository.Status.GetCombined(prOwner, prRepo, sha).WaitAsync(StatusRequestTimeout, cancellationToken);

            // Cancelado/ignorado/neutro não é falha (ex.: execução substituída por um push mais novo).
            var failedRuns = runs.CheckRuns.Where(r => r.Status.Value == CheckStatus.Completed && r.Conclusion is { } c
                    && c.Value is CheckConclusion.Failure or CheckConclusion.TimedOut or CheckConclusion.ActionRequired)
                .Select(r => new PullRequestCheckItem { Name = r.Name, Url = r.HtmlUrl ?? r.DetailsUrl });
            var failedStatuses = statuses.Statuses.Where(s => s.State.Value is CommitState.Failure or CommitState.Error)
                .Select(s => new PullRequestCheckItem { Name = s.Context, Url = s.TargetUrl });
            result.Failed = failedRuns.Concat(failedStatuses).ToList();
            if (result.Failed.Count > 0)
            {
                var baseline = await BaseFailuresAsync(prOwner, prRepo, pr.Base.Ref, number, cancellationToken);
                foreach (var f in result.Failed)
                    f.Preexisting = baseline.Contains(f.Name);
            }

            await ReadReviewsAsync(prOwner, prRepo, number, result, cancellationToken);

            var pending = runs.CheckRuns.Any(r => r.Status.Value != CheckStatus.Completed)
                          || statuses.Statuses.Any(s => s.State.Value == CommitState.Pending);
            var any = runs.CheckRuns.Count > 0 || statuses.Statuses.Count > 0;
            result.State = result.Failed.Any(f => !f.Preexisting) ? PullRequestChecksResponse.Failure
                : pending ? PullRequestChecksResponse.Pending
                : any ? PullRequestChecksResponse.Success
                : PullRequestChecksResponse.None;
            _cacheService.Set(cacheKey, result, StatusCacheMinutes);
        }
        catch (NotFoundException)
        {
            result.Error = "PR não encontrado";
        }
        catch (ApiException e)
        {
            result.Error = DescribeApiError(e);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _logger.LogWarning(e, "Falha ao consultar o CI do PR {Repository}#{Number} no GitHub", repository, number);
            result.Error = e is TimeoutException ? "Tempo esgotado ao consultar o GitHub" : "Falha ao consultar o GitHub";
        }
        return result;
    }

    /// <summary>
    /// 0075: revisões do PR para o resumo da situação do card — vale a última revisão de cada pessoa (aprovou, pediu
    /// alteração ou foi dispensada) e os revisores ainda pedidos. Best-effort: sem permissão, fica sem revisões.
    /// </summary>
    private async Task ReadReviewsAsync(string owner, string repo, int number, PullRequestChecksResponse result, CancellationToken cancellationToken)
    {
        try
        {
            var reviews = await Client.PullRequest.Review.GetAll(owner, repo, number).WaitAsync(StatusRequestTimeout, cancellationToken);
            var latest = reviews
                .Where(r => r.User is not null && r.State.Value is PullRequestReviewState.Approved or PullRequestReviewState.ChangesRequested or PullRequestReviewState.Dismissed)
                .GroupBy(r => r.User.Login, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderBy(r => r.SubmittedAt).Last().State.Value)
                .ToList();
            result.Approvals = latest.Count(s => s == PullRequestReviewState.Approved);
            result.ChangesRequested = latest.Count(s => s == PullRequestReviewState.ChangesRequested);
            var requested = await Client.PullRequest.ReviewRequest.Get(owner, repo, number).WaitAsync(StatusRequestTimeout, cancellationToken);
            result.ReviewersPending = requested.Users.Select(u => u.Login)
                .Concat(requested.Teams.Select(t => t.Slug is null ? t.Name : $"@{t.Slug}"))
                .Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _logger.LogInformation("Revisões do PR {Owner}/{Repo}#{Number} indisponíveis: {Error}", owner, repo, number, e.Message);
        }
    }

    /// <summary>
    /// 0069: checks que falham nos PRs recentes para a mesma branch (falha que a base já tem — ex.: os testes de
    /// "users" vermelhos em todo PR para development). Falhou em pelo menos 2 dos 3 últimos PRs com CI (ou em todos,
    /// se houver menos de 2). Cache de 10 min por repositório/branch.
    /// </summary>
    private async Task<HashSet<string>> BaseFailuresAsync(string owner, string repo, string baseBranch, int exceptNumber, CancellationToken cancellationToken)
    {
        var cacheKey = $"github:base-failures:{_tokenScope}:{owner}/{repo}:{baseBranch}";
        if (_cacheService.TryGetValue<HashSet<string>>(cacheKey, out var cached) && cached is not null)
            return cached;
        var failures = new HashSet<string>();
        try
        {
            var recent = await Client.PullRequest.GetAllForRepository(owner, repo,
                    new PullRequestRequest { State = ItemStateFilter.All, Base = baseBranch, SortProperty = PullRequestSort.Updated, SortDirection = SortDirection.Descending },
                    new ApiOptions { PageSize = 8, PageCount = 1 })
                .WaitAsync(StatusRequestTimeout, cancellationToken);
            var counts = new Dictionary<string, int>();
            var sampled = 0;
            foreach (var other in recent.Where(p => p.Number != exceptNumber).Take(3))
            {
                var runs = await Client.Check.Run.GetAllForReference(owner, repo, other.Head.Sha).WaitAsync(StatusRequestTimeout, cancellationToken);
                if (runs.CheckRuns.Count == 0)
                    continue;
                sampled++;
                foreach (var name in runs.CheckRuns.Where(r => r.Status.Value == CheckStatus.Completed && r.Conclusion is { } c
                             && c.Value is CheckConclusion.Failure or CheckConclusion.TimedOut).Select(r => r.Name).Distinct())
                    counts[name] = counts.GetValueOrDefault(name) + 1;
            }
            var needed = Math.Min(2, sampled);
            if (needed > 0)
                failures = counts.Where(kv => kv.Value >= needed).Select(kv => kv.Key).ToHashSet();
            _cacheService.Set(cacheKey, failures, BaseFailuresCacheMinutes);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Sem a base, toda falha conta como do PR (o pior caso é o Claude olhar e registrar que não é dele).
            _logger.LogWarning(e, "Falha ao ler o CI dos PRs recentes de {Owner}/{Repo} para {Base}", owner, repo, baseBranch);
        }
        return failures;
    }

    /// <summary>
    /// Id de repositório do CIME → (dono, nome): "dono/nome" para repositórios de outros donos;
    /// só "nome" para os do Owner configurado no plugin.
    /// </summary>
    private (string Owner, string Repo) ResolveRepository(string? repository)
    {
        var defaultOwner = Config.GetConfigurationValue("Owner") ?? string.Empty;
        var value = repository?.Trim() ?? string.Empty;
        var slash = value.IndexOf('/');
        return slash > 0 && slash < value.Length - 1
            ? (value[..slash], value[(slash + 1)..])
            : (defaultOwner, value);
    }

    /// <summary>Loga o rate limit restante da última chamada (Warning quando está acabando).</summary>
    private void LogRateLimit()
    {
        var rateLimit = Client.GetLastApiInfo()?.RateLimit;
        if (rateLimit is null) return;

        if (rateLimit.Remaining < RateLimitWarningThreshold)
            _logger.LogWarning("Rate limit do GitHub baixo: {Remaining}/{Limit} (reset {Reset:u})", rateLimit.Remaining, rateLimit.Limit, rateLimit.Reset);
        else
            _logger.LogDebug("Rate limit do GitHub: {Remaining}/{Limit}", rateLimit.Remaining, rateLimit.Limit);
    }

    private async Task<PullRequest?> FindOpenPullRequestAsync(string owner, string repo, string head, string @base)
    {
        var request = new PullRequestRequest
        {
            State = ItemStateFilter.Open,
            Head = $"{owner}:{head}",
            Base = @base
        };
        var prs = await Client.PullRequest.GetAllForRepository(owner, repo, request, new ApiOptions { PageSize = 10, PageCount = 1 });
        return prs.FirstOrDefault();
    }

    private static bool IsPullRequestAlreadyExists(ApiValidationException e) =>
        e.ApiError?.Errors?.Any(x => x.Message?.Contains("already exists", StringComparison.OrdinalIgnoreCase) == true) == true;

    private static string DescribeApiError(ApiException e)
    {
        var details = e.ApiError?.Errors?
            .Select(x => x.Message)
            .Where(m => !string.IsNullOrWhiteSpace(m))
            .ToList();
        var message = e.ApiError?.Message ?? e.Message;
        return details is { Count: > 0 } ? $"{message} ({string.Join("; ", details)})" : message;
    }

    private static string? NormalizeBody(string? descriptionRaw) =>
        string.IsNullOrWhiteSpace(descriptionRaw) ? null
            : descriptionRaw.Replace("\u0000", string.Empty).Replace("\r\n", "\n").Replace("\r", "\n").Trim();

    private string StatusCacheKey(string owner, string repository, int number) =>
        $"github:pr-status:{_tokenScope}:{owner}/{repository}#{number}";

    /// <summary>
    /// O CIME acabou de ler o PR (criar/atualizar): grava o status fresco no cache para que uma
    /// listagem logo em seguida não devolva um status antigo (ex.: draft que já virou aberto).
    /// </summary>
    private void CacheStatus(PullRequest pr, string repositoryId)
    {
        var owner = Config.GetConfigurationValue("Owner") ?? string.Empty;
        _cacheService.Set(StatusCacheKey(owner, repositoryId, pr.Number), new PullRequestStatusResponse
        {
            Repository = repositoryId,
            Number = pr.Number,
            Status = PullRequestGithubStatus.From(pr.State.StringValue, pr.Merged),
            IsDraft = pr.Draft,
            MergedAt = pr.MergedAt,
            ClosedAt = pr.ClosedAt
        }, StatusCacheMinutes);
    }

    private static PullRequestResponse ToPullRequestResponse(PullRequest pr, string repository) =>
        new()
        {
            Id = pr.Id,
            Number = pr.Number,
            Repository = repository,
            Title = pr.Title,
            Body = pr.Body,
            State = pr.State.StringValue,
            Status = PullRequestGithubStatus.From(pr.State.StringValue, pr.Merged),
            CreatedAt = pr.CreatedAt.ToString(),
            UpdatedAt = pr.UpdatedAt.ToString() ?? string.Empty,
            ClosedAt = pr.ClosedAt?.ToString() ?? string.Empty,
            MergedAt = pr.MergedAt?.ToString() ?? string.Empty,
            Author = pr.User.Login,
            AuthorAvatarUrl = pr.User.AvatarUrl,
            AuthorUrl = pr.User.HtmlUrl,
            Url = pr.HtmlUrl,
            Head = pr.Head.Label,
            Base = pr.Base.Label,
            IsDraft = pr.Draft
        };

    public async Task<CardReferencesResponse?> GetCardReferencesAsync(string cardNumber, int maxPerType, CancellationToken cancellationToken = default)
    {
        await EnsureClientAsync(cancellationToken);

        var owner = Config.GetConfigurationValue("Owner");
        var repo = Config.GetConfigurationValue("Repo");
        var token = Config.GetConfigurationValue("Token");
        if (string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(repo))
            return new CardReferencesResponse { Error = "Configurações do GitHub (owner/repo) não encontradas" };
        if (string.IsNullOrWhiteSpace(cardNumber))
            return new CardReferencesResponse { Error = "Parâmetro 'cardNumber' é obrigatório" };

        var branchesTask = Client.Repository.Branch.GetAll(owner, repo)
            .ContinueWith(t => t.Result
                .Where(b => b.Name.Contains(cardNumber, StringComparison.OrdinalIgnoreCase))
                .Take(maxPerType)
                .Select(b => new BranchReferenceResponse
                {
                    Name = b.Name,
                    Protected = b.Protected,
                    CommitSha = b.Commit.Sha,
                    Url = $"https://github.com/{owner}/{repo}/tree/{b.Name}"
                })
            .ToArray());

        var commitsTask = Task.Run(async () =>
        {
            using var http = _httpClientFactory.CreateClient();
            http.BaseAddress = new Uri("https://api.github.com/");
            http.DefaultRequestHeaders.UserAgent.ParseAdd("SolvacePRForm");
            http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("token", token);
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github.cloak-preview+json");

            var commitQuery = $"q={Uri.EscapeDataString($"repo:{owner}/{repo} {cardNumber}")}&per_page={maxPerType}";
            var url = $"search/commits?{commitQuery}";
            var resp = await http.GetAsync(url, cancellationToken);
            var json = await resp.Content.ReadAsStringAsync(cancellationToken);

            if (!resp.IsSuccessStatusCode)
                return Array.Empty<CommitReferenceResponse>();

            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("items", out var items))
                return Array.Empty<CommitReferenceResponse>();

            var results = new List<CommitReferenceResponse>();
            foreach (var item in items.EnumerateArray())
            {
                var sha = item.GetProperty("sha").GetString() ?? string.Empty;
                var htmlUrl = item.GetProperty("html_url").GetString() ?? string.Empty;
                var commit = item.GetProperty("commit");
                var message = commit.GetProperty("message").GetString() ?? string.Empty;
                var authorName = commit.TryGetProperty("author", out var author) && author.TryGetProperty("name", out var nameEl)
                    ? nameEl.GetString() ?? string.Empty
                    : string.Empty;
                var authorDate = commit.TryGetProperty("author", out author) && author.TryGetProperty("date", out var dateEl)
                    ? dateEl.GetString() ?? string.Empty
                    : string.Empty;

                results.Add(new CommitReferenceResponse
                {
                    Sha = sha,
                    Parents = Array.Empty<string>(),
                    Message = message,
                    Author = authorName,
                    Date = authorDate,
                    Url = htmlUrl
                });
            }
            return results.ToArray();
        }, cancellationToken);

        var codeQuery = $"repo:{owner}/{repo} \"{cardNumber}\"";
        var codeTask = Client.Search.SearchCode(new SearchCodeRequest(codeQuery))
            .ContinueWith(t => t.Result.Items
                .Take(maxPerType)
                .Select(code => new CodeHitReferenceResponse { Path = code.Path, Repository = code.Repository.FullName, Url = code.HtmlUrl })
                .ToArray());

        await Task.WhenAll(branchesTask, commitsTask, codeTask);

        return new CardReferencesResponse
        {
            CardNumber = cardNumber,
            Patterns = new[] { cardNumber, cardNumber },
            Branches = branchesTask.Result,
            Commits = commitsTask.Result,
            CodeHits = codeTask.Result,
            Limits = new LimitsResponse { MaxPerType = maxPerType }
        };
    }

    public async Task<CommitDiffResponse?> GetCommitDiffAsync(string sha, CancellationToken cancellationToken = default, string? repository = null)
    {
        await EnsureClientAsync(cancellationToken);

        var (owner, repo) = ResolveRepository(repository ?? Config.GetConfigurationValue("Repo"));
        if (string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(repo))
            return new CommitDiffResponse { Error = "Configurações do GitHub (owner/repo) não encontradas" };
        if (string.IsNullOrWhiteSpace(sha))
            return new CommitDiffResponse { Error = "Parâmetro 'sha' é obrigatório" };

        try
        {
            var commit = await Client.Repository.Commit.Get(owner, repo, sha);
            return new CommitDiffResponse
            {
                Sha = commit.Sha,
                Parents = commit.Parents?.Select(p => p.Sha).ToArray() ?? Array.Empty<string>(),
                Additions = commit.Stats?.Additions ?? 0,
                Deletions = commit.Stats?.Deletions ?? 0,
                Total = commit.Stats?.Total ?? 0,
                Files = commit.Files?.Select(f => new CommitFileDiffResponse
                {
                    Filename = f.Filename,
                    Status = f.Status,
                    Additions = f.Additions,
                    Deletions = f.Deletions,
                    Changes = f.Changes,
                    Patch = f.Patch,
                    BlobUrl = f.BlobUrl,
                    RawUrl = f.RawUrl,
                    ContentsUrl = f.ContentsUrl
                }).ToArray() ?? Array.Empty<CommitFileDiffResponse>()
            };
        }
        catch (NotFoundException)
        {
            return new CommitDiffResponse { Error = "Commit não encontrado" };
        }
        catch (ApiException e)
        {
            return new CommitDiffResponse { Error = "Erro ao acessar GitHub API" };
        }
        catch (Exception e)
        {
            throw new Exception($"Erro ao buscar commit diff: {e.Message}");
        }
    }

    public async Task<List<BranchCommitResponse>> GetBranchCommitsAsync(string repository, string branch, CancellationToken cancellationToken = default)
    {
        await EnsureClientAsync(cancellationToken);

        var (owner, repo) = ResolveRepository(string.IsNullOrWhiteSpace(repository)
            ? Config.GetConfigurationValue("Repo")
            : repository);

        var request = new CommitRequest { Sha = branch };
        var options = new ApiOptions { PageSize = 20, PageCount = 1 };

        var commits = await Client.Repository.Commit.GetAll(owner, repo, request, options);

        return commits.Select(c =>
        {
            var message = c.Commit.Message ?? string.Empty;
            var lines = message.Split('\n', 2, StringSplitOptions.None);
            var title = lines[0].Trim();
            var description = lines.Length > 1 ? lines[1].Trim() : null;
            if (string.IsNullOrWhiteSpace(description))
                description = null;

            return new BranchCommitResponse
            {
                Sha = c.Sha,
                Title = title,
                Description = description,
                Author = c.Commit.Author?.Name ?? c.Author?.Login ?? string.Empty,
                Date = c.Commit.Author?.Date.ToString("o") ?? string.Empty,
                Url = c.HtmlUrl
            };
        }).ToList();
    }

    private const int BranchesCacheMinutes = 5;

    public async Task<IReadOnlyList<string>> ListBranchesAsync(string repository, CancellationToken cancellationToken = default, bool bypassCache = false)
    {
        await EnsureClientAsync(cancellationToken);
        var (owner, repo) = ResolveRepository(string.IsNullOrWhiteSpace(repository) ? Config.GetConfigurationValue("Repo") : repository);

        var key = $"github:branches:{_tokenScope}:{owner}/{repo}".ToLowerInvariant();
        if (!bypassCache && _cacheService.TryGetValue<List<string>>(key, out var cached) && cached is not null)
            return cached;

        var branches = await Client.Repository.Branch.GetAll(owner, repo, new ApiOptions { PageSize = 100 });
        var names = branches.Select(b => b.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        _cacheService.Set(key, names, BranchesCacheMinutes);
        LogRateLimit();
        return names;
    }

    private const int BranchInfosCacheMinutes = 1;

    public async Task<IReadOnlyList<BranchInfoResponse>> ListBranchInfosAsync(string repository, CancellationToken cancellationToken = default)
    {
        await EnsureClientAsync(cancellationToken);
        var (owner, repo) = ResolveRepository(string.IsNullOrWhiteSpace(repository) ? Config.GetConfigurationValue("Repo") : repository);

        var key = $"github:branch-infos:{_tokenScope}:{owner}/{repo}".ToLowerInvariant();
        if (_cacheService.TryGetValue<List<BranchInfoResponse>>(key, out var cached) && cached is not null)
            return cached;

        var repositoryTask = Client.Repository.Get(owner, repo);
        var branchesTask = Client.Repository.Branch.GetAll(owner, repo, new ApiOptions { PageSize = 100 });
        await Task.WhenAll(repositoryTask, branchesTask);
        var defaultBranch = repositoryTask.Result.DefaultBranch;
        var infos = branchesTask.Result
            .Select(b => new BranchInfoResponse
            {
                Name = b.Name,
                Protected = b.Protected,
                IsDefault = string.Equals(b.Name, defaultBranch, StringComparison.Ordinal)
            })
            .OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        _cacheService.Set(key, infos, BranchInfosCacheMinutes);
        LogRateLimit();
        return infos;
    }

    public async Task<bool> BranchExistsAsync(string repository, string branch, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(branch))
            return false;
        await EnsureClientAsync(cancellationToken);
        var (owner, repo) = ResolveRepository(string.IsNullOrWhiteSpace(repository) ? Config.GetConfigurationValue("Repo") : repository);
        try
        {
            await Client.Git.Reference.Get(owner, repo, $"heads/{branch.Trim()}");
            return true;
        }
        catch (NotFoundException)
        {
            return false;
        }
    }

    public async Task<BranchDeltaResponse?> GetBranchDeltaAsync(string repository, string @base, string head, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(@base) || string.IsNullOrWhiteSpace(head))
            return null;
        await EnsureClientAsync(cancellationToken);
        var (owner, repo) = ResolveRepository(string.IsNullOrWhiteSpace(repository) ? Config.GetConfigurationValue("Repo") : repository);

        CompareResult compare;
        try
        {
            compare = await Client.Repository.Commit.Compare(owner, repo, @base.Trim(), head.Trim());
        }
        catch (NotFoundException)
        {
            return null;
        }

        var commits = (compare.Commits ?? [])
            .Where(c => c.Parents is null || c.Parents.Count <= 1) // merge não entra no cherry-pick
            .Select(c =>
            {
                var message = c.Commit.Message ?? string.Empty;
                return new BranchDeltaCommit
                {
                    Sha = c.Sha,
                    Title = message.Split('\n', 2)[0].Trim(),
                    Author = c.Commit.Author?.Name ?? c.Author?.Login ?? string.Empty,
                    Date = c.Commit.Author?.Date.ToString("o") ?? string.Empty,
                    Url = c.HtmlUrl
                };
            })
            .ToList();

        return new BranchDeltaResponse
        {
            Base = @base.Trim(),
            Head = head.Trim(),
            MergeBaseSha = compare.MergeBaseCommit?.Sha,
            AheadBy = compare.AheadBy,
            BehindBy = compare.BehindBy,
            Commits = commits,
            Truncated = compare.AheadBy > (compare.Commits?.Count ?? 0)
        };
    }

    public async Task<CompareDiffResponse?> CompareRefsDiffAsync(string @base, string head, CancellationToken cancellationToken = default, string? repository = null)
    {
        await EnsureClientAsync(cancellationToken);

        var owner = Config.GetConfigurationValue("Owner");
        var repo = Config.GetConfigurationValue("Repo");
        if (!string.IsNullOrWhiteSpace(repository))
            (owner, repo) = ResolveRepository(repository);
        if (string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(repo))
            return new CompareDiffResponse { Error = "Configurações do GitHub (owner/repo) não encontradas" };
        if (string.IsNullOrWhiteSpace(@base) || string.IsNullOrWhiteSpace(head))
            return new CompareDiffResponse { Error = "Parâmetro '@base' ou 'head' é obrigatório" };

        try
        {
            var compare = await Client.Repository.Commit.Compare(owner, repo, @base, head);
            return new CompareDiffResponse
            {
                Url = compare.Url,
                HtmlUrl = compare.HtmlUrl,
                PermalinkUrl = compare.PermalinkUrl,
                TotalCommits = compare.TotalCommits,
                AheadBy = compare.AheadBy,
                BehindBy = compare.BehindBy,
                Status = compare.Status,
                Files = compare.Files?.Select(f => new CommitFileDiffResponse
                {
                    Filename = f.Filename,
                    Status = f.Status,
                    Additions = f.Additions,
                    Deletions = f.Deletions,
                    Changes = f.Changes,
                    Patch = f.Patch,
                    BlobUrl = f.BlobUrl,
                    RawUrl = f.RawUrl,
                    ContentsUrl = f.ContentsUrl
                }).ToArray() ?? Array.Empty<CommitFileDiffResponse>()
            };
        }
        catch (NotFoundException)
        {
            return new CompareDiffResponse { Error = "Commit não encontrado" };
        }
        catch (ApiException)
        {
            return new CompareDiffResponse { Error = "Erro ao acessar GitHub API" };
        }
        catch (Exception)
        {
            return new CompareDiffResponse { Error = "Erro ao buscar commit diff" };
        }
    }
}

/// <summary>Status que o usuário pode escolher ao trocar o status de um PR (feature 0007).</summary>
public static class PullRequestStatusTarget
{
    public const string Open = "OPEN";
    public const string Draft = "DRAFT";
    public const string Closed = "CLOSED";
}
