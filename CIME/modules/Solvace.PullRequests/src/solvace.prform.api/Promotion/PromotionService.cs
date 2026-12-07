using System.Text.RegularExpressions;
using Cime.BuildingBlocks.RealTime;
using Microsoft.EntityFrameworkCore;
using solvace.azure.application.Contract;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.RealTime;
using solvace.github.application.Contract;
using solvace.prform.application.UserIntegrations;
using solvace.prform.domain.Entities;
using solvace.prform.domain.Enums;
using solvace.prform.domain.Extensions;
using solvace.prform.domain.Promotion;
using solvace.prform.domain.Requests;
using solvace.prform.Infra.Contexts;
using solvace.prform.Skills;
using solvace.timeline.application.Contracts;
using solvace.timeline.domain.Requests;
using PrDomainException = solvace.prform.domain.Entities.DomainException;

namespace solvace.prform.Promotion;

/// <summary>
/// 0074: promoção de PRs em lote. A prévia sugere repositório, branch principal, commits e destinos por card; a criação
/// enfileira um item por PR; o executor do usuário faz o cherry-pick (git local) e o PRMake abre o PR com o GitHub do
/// próprio usuário, registrando no card como qualquer outro PR. Nunca mescla.
/// </summary>
public class PromotionService(
    DefaultContext context,
    IGitHubService github,
    IPullRequestGithubApplication githubApplication,
    IAzureService azure,
    ITimelineApplication timeline,
    IPluginConfigurationResolver configurationResolver,
    IExecutionQueueApplication queue,
    IRealTimeNotifier realTime,
    ILogger<PromotionService> logger)
{
    /// <summary>Quantos itens "direct" (só API, sem git) o servidor abre na própria requisição; o resto fica para o executor.</summary>
    private const int MaxInlineDirect = 20;
    private const int MaxCommitsInPreview = 10;
    private static readonly Guid InlineWorker = Guid.Parse("00000000-0000-0000-0000-0000000000a1");

    // ── Configuração ─────────────────────────────────────────────────────────────────────────────

    private record Settings(PromotionProfileSet Profiles, string BranchStrategy, string BranchNamePattern, string PrTitlePattern, string PromotionBranchPattern,
        IReadOnlyDictionary<string, string> Suffixes);

    private async Task<Settings> LoadSettingsAsync(CancellationToken ct)
    {
        try
        {
            var config = await configurationResolver.GetEffectiveConfigurationAsync(SkillsConfigurationKeys.PluginName, ct);
            string V(string key, string fallback = "") => config.GetConfigurationValueOrDefault(key, string.Empty) is { Length: > 0 } v ? v : fallback;
            return new Settings(
                PromotionProfileSet.Parse(V(SkillsConfigurationKeys.PromotionProfiles)),
                V(SkillsConfigurationKeys.BranchStrategy),
                V(SkillsConfigurationKeys.BranchNamePattern, "hotfix/{card}"),
                V(SkillsConfigurationKeys.PrTitlePattern, "AB#{card} {TARGET}"),
                V(SkillsConfigurationKeys.PromotionBranchPattern, "{branch}-{target}"),
                BranchRules.ParseSuffixes(V(SkillsConfigurationKeys.BranchSuffixByTarget)));
        }
        catch (InvalidOperationException)
        {
            // "Skills Configurations" ainda não existe: padrões, sem perfis (a tela avisa).
            return new Settings(PromotionProfileSet.Empty, string.Empty, "hotfix/{card}", "AB#{card} {TARGET}", "{branch}-{target}",
                BranchRules.ParseSuffixes(null));
        }
    }

    // ── Prévia ───────────────────────────────────────────────────────────────────────────────────

    public async Task<PromotionPreviewResponse> PreviewAsync(PromotionPreviewRequest request, Guid userId, CancellationToken ct)
    {
        var version = PromotionTargetResolver.NormalizeVersion(request.Version)
                      ?? throw new PrDomainException("Informe a versão do lote (ex.: 3.274.10).");
        var cards = NormalizeCards(request.Cards);
        if (cards.Count == 0)
            throw new PrDomainException("Informe ao menos um card.");
        if (cards.Count > PromotionBatch.MaxCards)
            throw new PrDomainException($"O lote aceita no máximo {PromotionBatch.MaxCards} cards.");

        var settings = await LoadSettingsAsync(ct);
        var summaries = await CardSummariesAsync(cards.Select(c => c.Card), ct);

        var cardNumbers = cards.Select(c => c.Card).ToList();
        var prRows = await context.PullRequestsGithub.AsNoTracking()
            .Where(x => cardNumbers.Contains(x.CardNumber))
            .Select(x => new KnownPr(x.Id, x.CardNumber, x.RepositoryId, x.BranchPrefix + x.BranchName, x.TargetBranch, x.Status, x.Url))
            .ToListAsync(ct);

        var response = new PromotionPreviewResponse
        {
            Version = version,
            ExecutorOnline = await HasOnlineExecutorAsync(userId, ct),
            Profiles = settings.Profiles.All.Select(p => new PromotionProfileResponse
            {
                Kind = p.Key,
                Label = p.Label,
                Targets = p.Targets.Select(t => new PromotionTargetDto { Branch = t.Branch, Draft = t.Draft, Mode = t.Mode }).ToList()
            }).ToList()
        };

        foreach (var card in cards)
        {
            summaries.TryGetValue(card.Card, out var summary);
            var known = prRows.Where(r => r.Card == card.Card).ToList();
            var options = known.Select(r => r.Repository).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            // Só vale o que o PRMake registrou: sem PR registrado do card não há de onde levar a correção.
            if (options.Count == 0)
            {
                var row = BaseRow(card.Card, summary);
                row.Errors.Add($"O card AB#{card.Card} não tem PR registrado no PRMake. A promoção só usa o que foi feito pelo PRMake: abra os PRs do card pela tela Pull Requests primeiro.");
                response.Rows.Add(row);
                continue;
            }

            var repos = !string.IsNullOrWhiteSpace(card.Repository)
                ? [options.FirstOrDefault(o => string.Equals(o, card.Repository.Trim(), StringComparison.OrdinalIgnoreCase)) ?? card.Repository.Trim()]
                : options;

            foreach (var repo in repos)
            {
                var row = BaseRow(card.Card, summary);
                row.Repository = repo;
                row.RepositoryOptions = options;
                if (!options.Contains(repo, StringComparer.OrdinalIgnoreCase))
                {
                    row.Errors.Add($"O card AB#{card.Card} não tem PR registrado no PRMake em {repo} (só em {string.Join(", ", options)}).");
                    response.Rows.Add(row);
                    continue;
                }
                await FillRowAsync(row, known.Where(r => string.Equals(r.Repository, repo, StringComparison.OrdinalIgnoreCase)).ToList(),
                    settings, version, request.Profiles, request.Refresh, ct);
                response.Rows.Add(row);
            }
        }
        return response;
    }

    private record KnownPr(int Id, string Card, string Repository, string Branch, string Target, string Status, string Url)
    {
        public RegisteredBranch AsRegistered() => new(Id, Branch, Target);
    }

    private static PromotionPreviewRow BaseRow(string card, AzureSummary? summary) => new()
    {
        Card = card,
        Title = summary?.Title ?? string.Empty,
        WorkItemType = summary?.WorkItemType,
        AssignedTo = summary?.AssignedTo,
        State = summary?.State
    };

    private async Task FillRowAsync(PromotionPreviewRow row, List<KnownPr> known, Settings settings, string version,
        Dictionary<string, List<PromotionTargetDto>>? overrides, bool refresh, CancellationToken ct)
    {
        IReadOnlyList<string> branches;
        try
        {
            branches = await github.ListBranchesAsync(row.Repository!, ct, bypassCache: refresh);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "Promoção: não consegui listar as branches de {Repository}", row.Repository);
            row.Errors.Add($"Não consegui consultar o GitHub ({row.Repository}): {e.Message}");
            return;
        }

        // Perfil do tipo do repositório (o lote pode sobrepor o que o PRMake tem).
        var kind = BranchStrategyKinds.KindOf(row.Repository, settings.BranchStrategy);
        row.Kind = kind;
        List<PromotionTarget>? templates = null;
        if (kind is not null && overrides is not null && overrides.FirstOrDefault(o => string.Equals(o.Key, kind, StringComparison.OrdinalIgnoreCase)) is { Value: { Count: > 0 } custom })
        {
            templates = custom.Select(t => new PromotionTarget(t.Branch, t.Draft, PromotionMode.Normalize(t.Mode))).ToList();
            row.ProfileLabel = settings.Profiles.Find(kind)?.Label is { } l ? $"{l} (do lote)" : "Do lote";
        }
        else if (settings.Profiles.Find(kind) is { } profile)
        {
            templates = profile.Targets.ToList();
            row.ProfileLabel = profile.Label;
        }
        else
        {
            row.Warnings.Add(kind is null
                ? $"O repositório {row.Repository} não casa com nenhuma regra do BranchStrategy: escolha os destinos."
                : $"Não há perfil de destino para o tipo '{kind}': escolha os destinos.");
        }

        var suffixes = PromotionSource.Suffixes(settings.BranchStrategy);
        var principals = PromotionSource.Principals(known.Select(k => k.AsRegistered()), suffixes);
        var preferred = settings.BranchNamePattern.Replace("{card}", row.Card, StringComparison.OrdinalIgnoreCase);

        // Branch recém-criada pode não estar na lista em cache (5 min): se algo não foi achado, consulta de novo uma vez.
        if (!refresh && (PromotionSource.ChoosePrincipal(principals, branches.ToList(), preferred) is null || MissingTarget(branches, templates, version)))
        {
            try { branches = await github.ListBranchesAsync(row.Repository!, ct, bypassCache: true); }
            catch (Exception e) when (e is not OperationCanceledException) { logger.LogWarning(e, "Promoção: não consegui atualizar as branches de {Repository}", row.Repository); }
        }

        // Branch de tratamento do card: a que o PRMake registrou (sem o sufixo -dev/-qa) e que existe no repositório.
        var principal = PromotionSource.ChoosePrincipal(principals, branches.ToList(), preferred);
        if (principal is null)
        {
            row.SourceBranch = principals.FirstOrDefault();
            row.Errors.Add(principals.Count == 0
                ? $"Não achei a branch de tratamento do card nos registros do PRMake em {row.Repository}."
                : $"A branch de tratamento registrada no PRMake ({string.Join(", ", principals)}) não existe mais em {row.Repository}.");
        }
        else
        {
            row.SourceBranch = principal;
            row.SourceFound = true;
            // De onde a branch saiu: o que o PRMake registrou (release) ou a base do fluxo de produção — nunca palpite.
            var (baseName, reason) = PromotionSource.BaseOf(principal, known.Select(k => k.AsRegistered()), kind, settings.BranchStrategy);
            var baseBranch = branches.FirstOrDefault(b => string.Equals(b, baseName, StringComparison.Ordinal))
                             ?? branches.FirstOrDefault(b => string.Equals(b, baseName, StringComparison.OrdinalIgnoreCase));
            row.SourceBase = baseBranch ?? baseName;
            row.BaseNote = reason;
            if (baseBranch is null)
                row.Errors.Add($"A base {baseName} ({reason}) não existe em {row.Repository}: não dá para saber quais commits levar.");
            else
                await FillCommitsAsync(row, baseBranch, ct);
        }

        row.Targets.AddRange(BuildTargets(templates ?? [], version, branches, row.SourceBase, row.SourceBranch, known));
    }

    /// <summary>Commits da branch de tratamento em relação à base registrada (sem merges).</summary>
    private async Task FillCommitsAsync(PromotionPreviewRow row, string baseBranch, CancellationToken ct)
    {
        solvace.github.domain.Responses.BranchDeltaResponse? delta;
        try
        {
            delta = await github.GetBranchDeltaAsync(row.Repository!, baseBranch, row.SourceBranch!, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "Promoção: compare {Base}...{Head} falhou em {Repository}", baseBranch, row.SourceBranch, row.Repository);
            row.Errors.Add($"Não consegui comparar {row.SourceBranch} com {baseBranch} no GitHub: {e.Message}");
            return;
        }
        if (delta is null)
        {
            row.Errors.Add($"O GitHub não encontrou {row.SourceBranch} ou {baseBranch} ao comparar as duas.");
            return;
        }

        row.CommitCount = delta.Commits.Count;
        row.CommitsTruncated = delta.Truncated;
        row.Commits = delta.Commits.Take(MaxCommitsInPreview).Select(c => new PromotionCommitResponse { Sha = c.Sha, Title = c.Title }).ToList();
        if (delta.Commits.Count == 0)
        {
            row.Warnings.Add(delta.BehindBy > 0 && delta.AheadBy == 0
                ? $"Tudo o que há em {row.SourceBranch} já está em {baseBranch} (a base registrada): provavelmente a correção já foi mesclada lá, então não há commits para levar aos destinos."
                : $"{row.SourceBranch} não tem commits próprios além de {baseBranch}, que é a base registrada no PRMake: não há o que levar aos destinos.");
        }
        else if (delta.Truncated)
            row.Warnings.Add("A branch tem muitos commits: a lista está cortada (o cherry-pick leva todos).");
    }

    private static bool MissingTarget(IReadOnlyList<string> branches, List<PromotionTarget>? templates, string version) =>
        (templates ?? []).Any(t => PromotionTargetResolver.Resolve(t, version, branches.ToList()).Status != PromotionTargetStatus.Resolved);

    /// <summary>Resolve os modelos de destino contra as branches do remoto e marca o que já tem PR aberto.</summary>
    private static List<PromotionPreviewTarget> BuildTargets(IEnumerable<PromotionTarget> templates, string version, IReadOnlyList<string> branches,
        string? sourceBase, string? sourceBranch, List<KnownPr> known)
    {
        var result = new List<PromotionPreviewTarget>();
        foreach (var template in templates)
        {
            var resolved = PromotionTargetResolver.Resolve(template, version, branches.ToList());
            var target = new PromotionPreviewTarget
            {
                Template = resolved.Template,
                Branch = resolved.Branch,
                Status = resolved.Status,
                Candidates = resolved.Candidates.ToList(),
                Expected = resolved.Expected,
                Draft = resolved.Draft,
                Mode = resolved.Mode
            };

            if (resolved.Branch is not null)
            {
                // A principal nasceu deste destino: cherry-pick sobre ele mesmo não muda nada — o PR é da própria branch.
                if (sourceBase is not null && string.Equals(resolved.Branch, sourceBase, StringComparison.OrdinalIgnoreCase)
                    && target.Mode == PromotionMode.CherryPick)
                {
                    target.Mode = PromotionMode.Direct;
                    target.Note = $"{resolved.Branch} é a base de onde {sourceBranch} saiu (registro do PRMake): PR direto da própria branch, sem cherry-pick.";
                }
                var open = known.FirstOrDefault(k => string.Equals(k.Target, resolved.Branch, StringComparison.OrdinalIgnoreCase)
                                                     && k.Status == PullRequestGithubStatus.Open);
                if (open is not null)
                {
                    target.AlreadyOpen = true;
                    target.ExistingUrl = open.Url;
                }
            }
            result.Add(target);
        }
        return result;
    }

    /// <summary>Branches do repositório para o seletor da tela (filtra por trecho do nome, sem diferenciar maiúsculas).</summary>
    public async Task<List<string>> SearchBranchesAsync(string repository, string? search, int take, bool refresh, CancellationToken ct)
    {
        var repo = repository?.Trim() ?? string.Empty;
        if (repo.Length == 0)
            throw new PrDomainException("Informe o repositório.");
        var branches = await github.ListBranchesAsync(repo, ct, bypassCache: refresh);
        var term = search?.Trim() ?? string.Empty;
        return branches
            .Where(b => term.Length == 0 || b.Contains(term, StringComparison.OrdinalIgnoreCase))
            // o que começa pelo termo vem antes; depois, ordem alfabética
            .OrderBy(b => term.Length > 0 && b.StartsWith(term, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(b => b, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Clamp(take, 1, 100))
            .ToList();
    }

    /// <summary>Resolve destinos digitados na tela (adicionar um destino a uma linha) sem refazer a prévia inteira.</summary>
    public async Task<List<PromotionPreviewTarget>> ResolveAsync(PromotionResolveRequest request, CancellationToken ct)
    {
        var version = PromotionTargetResolver.NormalizeVersion(request.Version)
                      ?? throw new PrDomainException("Informe a versão do lote (ex.: 3.274.10).");
        var repo = request.Repository?.Trim() ?? string.Empty;
        if (repo.Length == 0)
            throw new PrDomainException("Informe o repositório.");
        if (request.Targets.Count == 0 || request.Targets.Count > 8)
            throw new PrDomainException("Informe de 1 a 8 destinos.");

        var card = NormalizeCard(request.Card);
        var known = (await context.PullRequestsGithub.AsNoTracking()
                .Where(x => x.CardNumber == card)
                .Select(x => new KnownPr(x.Id, x.CardNumber, x.RepositoryId, x.BranchPrefix + x.BranchName, x.TargetBranch, x.Status, x.Url))
                .ToListAsync(ct))
            .Where(k => string.Equals(k.Repository, repo, StringComparison.OrdinalIgnoreCase)).ToList();
        var branches = await github.ListBranchesAsync(repo, ct);
        var templates = request.Targets
            .Select(t => new PromotionTarget(PromotionMessageParser.NormalizeTemplate(t.Branch) ?? throw new PrDomainException($"Nome de branch inválido: '{t.Branch}'."),
                t.Draft, PromotionMode.Normalize(t.Mode)))
            .ToList();
        var built = BuildTargets(templates, version, branches, request.SourceBase, request.SourceBranch, known);
        if (built.Any(t => t.Status != PromotionTargetStatus.Resolved))
        {
            // Branch recém-criada pode não estar na lista em cache: consulta de novo uma vez.
            branches = await github.ListBranchesAsync(repo, ct, bypassCache: true);
            built = BuildTargets(templates, version, branches, request.SourceBase, request.SourceBranch, known);
        }
        return built;
    }

    // ── Criação e reenvio ────────────────────────────────────────────────────────────────────────

    public async Task<PromotionBatchResponse> CreateAsync(PromotionCreateRequest request, Guid userId, string userName, CancellationToken ct)
    {
        if (request.Items.Count == 0)
            throw new PrDomainException("O lote está vazio.");
        if (request.Items.Select(i => i.Card.Trim()).Distinct().Count() > PromotionBatch.MaxCards)
            throw new PrDomainException($"O lote aceita no máximo {PromotionBatch.MaxCards} cards.");

        var now = DateTimeOffset.UtcNow;
        var batch = new PromotionBatch(request.Version, request.Kind, userId, userName, now);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var branchesByRepo = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        var suffixes = PromotionSource.Suffixes((await LoadSettingsAsync(ct)).BranchStrategy);
        var cardsInBatch = request.Items.Select(i => NormalizeCard(i.Card)).Distinct().ToList();
        var registered = await context.PullRequestsGithub.AsNoTracking()
            .Where(x => cardsInBatch.Contains(x.CardNumber))
            .Select(x => new KnownPr(x.Id, x.CardNumber, x.RepositoryId, x.BranchPrefix + x.BranchName, x.TargetBranch, x.Status, x.Url))
            .ToListAsync(ct);

        foreach (var item in request.Items)
        {
            var card = NormalizeCard(item.Card);
            var repo = item.Repository?.Trim() ?? string.Empty;
            if (card.Length == 0 || repo.Length == 0)
                throw new PrDomainException("Todo item precisa de card e repositório.");
            if (item.Targets.Count == 0)
                throw new PrDomainException($"O card {card} ({repo}) não tem destino.");

            // A promoção só usa o que o PRMake registrou: o card precisa ter PR neste repositório e a branch de tratamento é a registrada.
            var cardRows = registered.Where(r => r.Card == card && string.Equals(r.Repository, repo, StringComparison.OrdinalIgnoreCase)).Select(r => r.AsRegistered()).ToList();
            if (cardRows.Count == 0)
                throw new PrDomainException($"O card {card} não tem PR registrado no PRMake em {repo}: abra os PRs pelo PRMake antes de promover.");
            if (!PromotionSource.Principals(cardRows, suffixes).Contains(item.SourceBranch?.Trim() ?? string.Empty, StringComparer.Ordinal))
                throw new PrDomainException($"A branch {item.SourceBranch} não é a branch de tratamento registrada no PRMake para o card {card} em {repo}.");

            if (!branchesByRepo.TryGetValue(repo, out var branches))
                branchesByRepo[repo] = branches = await github.ListBranchesAsync(repo, ct);
            var wanted = new[] { item.SourceBranch?.Trim() ?? string.Empty }.Concat(item.Targets.Select(t => t.Branch?.Trim() ?? string.Empty));
            if (wanted.Any(w => !branches.Contains(w, StringComparer.Ordinal)))
                branchesByRepo[repo] = branches = await github.ListBranchesAsync(repo, ct, bypassCache: true); // pode ser branch recém-criada
            if (!branches.Contains(item.SourceBranch?.Trim() ?? string.Empty, StringComparer.Ordinal))
                throw new PrDomainException($"A branch principal {item.SourceBranch} não existe em {repo} (card {card}).");

            foreach (var target in item.Targets)
            {
                var name = target.Branch?.Trim() ?? string.Empty;
                if (!branches.Contains(name, StringComparer.Ordinal))
                    throw new PrDomainException($"A branch de destino '{name}' não existe em {repo} (card {card}).");
                if (!seen.Add($"{card}|{repo}|{name}"))
                    throw new PrDomainException($"O card {card} aparece duas vezes para {name} em {repo}.");

                batch.AddItem(new PromotionItem(card, item.Title, repo, item.SourceBranch!.Trim(), item.SourceBase, name, name,
                    target.Draft, target.Mode, now));
            }
        }

        context.PromotionBatches.Add(batch);
        await context.SaveChangesAsync(ct);
        await DispatchAsync(batch, userId, ct);
        return batch.ToResponse();
    }

    public async Task<PromotionBatchResponse> RetryAsync(Guid batchId, PromotionRetryRequest request, Guid userId, CancellationToken ct)
    {
        var batch = await LoadBatchAsync(batchId, ct);
        EnsureOwner(batch, userId);
        var only = request.ItemIds is { Count: > 0 } ? request.ItemIds.ToHashSet() : null;
        var now = DateTimeOffset.UtcNow;

        var retried = 0;
        foreach (var item in batch.Items.Where(i => i.IsRetryable && (only is null || only.Contains(i.Id))))
        {
            item.Retry(now);
            retried++;
        }
        if (retried == 0)
            throw new PrDomainException("Nada para reenviar neste lote.");

        batch.Refresh(now);
        await context.SaveChangesAsync(ct);
        await DispatchAsync(batch, userId, ct);
        return batch.ToResponse();
    }

    public async Task<PromotionBatchResponse> CancelAsync(Guid batchId, Guid userId, CancellationToken ct)
    {
        var batch = await LoadBatchAsync(batchId, ct);
        EnsureOwner(batch, userId);
        var now = DateTimeOffset.UtcNow;
        foreach (var item in batch.Items.Where(i => i.Status == PromotionItemStatus.Queued))
            item.Cancel(now);
        batch.Refresh(now);
        await context.SaveChangesAsync(ct);
        return batch.ToResponse();
    }

    /// <summary>Itens "direct" saem aqui mesmo (só API); os de cherry-pick esperam o executor, que é acordado.</summary>
    private async Task DispatchAsync(PromotionBatch batch, Guid owner, CancellationToken ct)
    {
        // Idempotência: PR aberto do mesmo card/repositório/destino não se repete (nem passa pelo executor).
        var reused = false;
        foreach (var queued in batch.Items.Where(i => i.Status == PromotionItemStatus.Queued).ToList())
            reused |= await TryReuseExistingAsync(queued, ct);
        if (reused)
        {
            batch.Refresh(DateTimeOffset.UtcNow);
            await context.SaveChangesAsync(ct);
        }

        var direct = batch.Items.Where(i => i.Status == PromotionItemStatus.Queued && i.Mode == PromotionMode.Direct).Take(MaxInlineDirect).ToList();
        if (direct.Count > 0)
        {
            var settings = await LoadSettingsAsync(ct);
            foreach (var item in direct)
            {
                try
                {
                    item.Claim(InlineWorker, DateTimeOffset.UtcNow);
                    await context.SaveChangesAsync(ct);
                }
                catch (DbUpdateConcurrencyException)
                {
                    await context.Entry(item).ReloadAsync(ct); // o executor pegou antes
                    continue;
                }
                await OpenPullRequestAsync(batch, item, item.SourceBranch, settings, owner, ct);
            }
        }

        if (batch.Items.Any(i => i.Status == PromotionItemStatus.Queued))
        {
            try
            {
                await realTime.NotifyGroupAsync(ExecutionPlanRealTimeEvents.WorkerGroup(owner), ExecutionPlanRealTimeEvents.EventQueueReady, null, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning(e, "Promoção: não consegui acordar os executores de {Owner}", owner);
            }
        }
    }

    // ── Consulta ─────────────────────────────────────────────────────────────────────────────────

    public async Task<PromotionBatchResponse> GetAsync(Guid batchId, CancellationToken ct)
    {
        var batch = await LoadBatchAsync(batchId, ct);
        // Item preso com a trava vencida volta para a fila mesmo com o executor sumido.
        if (await ExpireLeasesAsync(batch.Items, ct))
        {
            batch.Refresh(DateTimeOffset.UtcNow);
            await context.SaveChangesAsync(ct);
        }
        return batch.ToResponse();
    }

    public async Task<List<PromotionBatchResponse>> ListMineAsync(Guid userId, int take, CancellationToken ct)
    {
        var batches = await context.PromotionBatches.AsNoTracking().Include(b => b.Items)
            .Where(b => b.OwnerUserId == userId)
            .OrderByDescending(b => b.CreatedAt)
            .Take(Math.Clamp(take, 1, 50))
            .ToListAsync(ct);
        return batches.Select(b => b.ToResponse()).ToList();
    }

    public async Task<bool> HasOnlineExecutorAsync(Guid userId, CancellationToken ct)
    {
        try
        {
            return (await queue.GetWorkersAsync(userId, ct)).Any(w => w.Online && w.Status == "active");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "Promoção: não consegui consultar os executores de {Owner}", userId);
            return false;
        }
    }

    // ── Executor ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>Há item da pessoa na fila (reserva do sinal de vida do executor quando o relay falha).</summary>
    public Task<bool> HasQueuedForOwnerAsync(Guid owner, CancellationToken ct) =>
        context.PromotionItems.AsNoTracking().AnyAsync(i => i.Batch!.OwnerUserId == owner && i.Status == PromotionItemStatus.Queued, ct);

    /// <summary>Entrega o próximo item do dono (um repositório por vez) ou null.</summary>
    public async Task<PromotionClaimResponse?> NextForExecutorAsync(Guid owner, Guid workerId, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var open = await context.PromotionItems
            .Where(i => i.Batch!.OwnerUserId == owner && (i.Status == PromotionItemStatus.Queued || i.Status == PromotionItemStatus.Running))
            .OrderBy(i => i.Batch!.CreatedAt).ThenBy(i => i.Position)
            .Include(i => i.Batch)
            .ToListAsync(ct);
        if (await ExpireLeasesAsync(open, ct))
            open = open.Where(i => i.IsActive).ToList();

        var busy = open.Where(i => i.Status == PromotionItemStatus.Running && i.WorkerId != InlineWorker)
            .Select(i => i.RepositoryId.ToLowerInvariant()).ToHashSet();
        PromotionItem? next = null;
        foreach (var candidate in open.Where(i => i.Status == PromotionItemStatus.Queued && !busy.Contains(i.RepositoryId.ToLowerInvariant())))
        {
            // Outro lote (ou o fluxo normal) abriu o PR enquanto este esperava na fila: não repete.
            if (await TryReuseExistingAsync(candidate, ct))
            {
                candidate.Batch!.Refresh(now);
                await context.SaveChangesAsync(ct);
                continue;
            }
            next = candidate;
            break;
        }
        if (next is null)
            return null;

        try
        {
            next.Claim(workerId, now);
            await context.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return null; // outro executor pegou: o próximo aviso tenta de novo
        }

        var settings = await LoadSettingsAsync(ct);
        return new PromotionClaimResponse
        {
            ItemId = next.Id,
            BatchId = next.BatchId,
            Version = next.Batch!.Version,
            Card = next.CardNumber,
            Repository = next.RepositoryId,
            SourceBranch = next.SourceBranch,
            SourceBase = next.SourceBase,
            Target = next.TargetBranch,
            Mode = next.Mode,
            NewBranch = BuildNewBranchName(settings.PromotionBranchPattern, next.SourceBranch, next.TargetBranch, settings.Suffixes)
        };
    }

    public async Task<PromotionHeartbeatResponse> HeartbeatAsync(Guid itemId, Guid owner, Guid workerId, CancellationToken ct)
    {
        var item = await LoadItemAsync(itemId, owner, ct);
        if (item.Status != PromotionItemStatus.Running || item.WorkerId != workerId)
            return new PromotionHeartbeatResponse { Stop = true };
        item.Heartbeat(workerId, DateTimeOffset.UtcNow);
        await context.SaveChangesAsync(ct);
        return new PromotionHeartbeatResponse();
    }

    public async Task<PromotionItemResponse> ReportAsync(Guid itemId, Guid owner, Guid workerId, PromotionReportRequest report, CancellationToken ct)
    {
        var item = await LoadItemAsync(itemId, owner, ct);
        if (item.Status != PromotionItemStatus.Running || item.WorkerId != workerId)
            throw new PrDomainException("Este item não está rodando neste executor.");

        var now = DateTimeOffset.UtcNow;
        var batch = item.Batch!;
        switch (report.Outcome)
        {
            case PromotionReportOutcome.Pushed:
                if (string.IsNullOrWhiteSpace(report.NewBranch))
                    throw new PrDomainException("Informe a branch empurrada.");
                item.RecordCommits(report.CommitCount, report.NewBranch);
                await context.SaveChangesAsync(ct);
                await OpenPullRequestAsync(batch, item, report.NewBranch.Trim(), await LoadSettingsAsync(ct), owner, ct);
                break;
            case PromotionReportOutcome.Conflict:
                item.RecordCommits(report.CommitCount, report.NewBranch);
                item.MarkConflict(report.ConflictFiles, report.Message, now);
                break;
            case PromotionReportOutcome.MissingTarget:
                item.Finish(PromotionItemStatus.MissingTarget, report.Message ?? $"A branch {item.TargetBranch} não existe no remoto.", now);
                break;
            case PromotionReportOutcome.NoChanges:
                item.RecordCommits(0, null);
                item.Finish(PromotionItemStatus.NoChanges, report.Message ?? "Os commits já estão no destino.", now);
                break;
            case PromotionReportOutcome.Error:
                item.Finish(PromotionItemStatus.Error, report.Message ?? "Erro no executor.", now);
                break;
            default:
                throw new PrDomainException($"Resultado desconhecido: '{report.Outcome}'.");
        }

        batch.Refresh(now);
        await context.SaveChangesAsync(ct);
        return item.ToResponse();
    }

    // ── PR ───────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Abre (ou reaproveita) o PR do item e fecha o item com o resultado. Nunca lança: o erro vira a situação do item.</summary>
    private async Task OpenPullRequestAsync(PromotionBatch batch, PromotionItem item, string head, Settings settings, Guid owner, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        try
        {
            if (await TryReuseExistingAsync(item, ct))
            {
                batch.Refresh(now);
                await context.SaveChangesAsync(ct);
                return;
            }

            var title = settings.PrTitlePattern
                .Replace("{card}", item.CardNumber, StringComparison.OrdinalIgnoreCase)
                .Replace("{TARGET}", item.TargetBranch.ToUpperInvariant(), StringComparison.Ordinal)
                .Replace("{target}", item.TargetBranch, StringComparison.Ordinal);

            var pr = await githubApplication.Open(item.CardNumber, new OpenPullRequestGithubRequest
            {
                RepositoryId = item.RepositoryId,
                BranchPrefix = string.Empty,
                BranchName = head,
                TargetBranch = item.TargetBranch,
                Title = title,
                Description = await BuildDescriptionAsync(item, batch.Version, ct),
                Draft = item.Draft,
                UserId = owner
            }, ct);

            item.MarkOpened(pr.Number ?? 0, pr.Url, pr.Id, pr.AlreadyExisted, now);
            await WriteTimelineAsync(item, batch.Version, owner, pr.AlreadyExisted, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            if (e is not PrDomainException)
                logger.LogError(e, "Promoção: falha ao abrir o PR do card {Card} para {Target}", item.CardNumber, item.TargetBranch);
            DiscardPendingPullRequestEntities();
            item.Finish(PromotionItemStatus.Error, e switch
            {
                PrDomainException => e.Message,
                DbUpdateException => "O PR foi aberto, mas não consegui registrá-lo no PRMake (banco). Reenvie o item.",
                _ => $"Erro ao abrir o PR: {e.Message}"
            }, now);
        }

        batch.Refresh(now);
        await context.SaveChangesAsync(ct);
    }

    /// <summary>
    /// O DefaultContext é o mesmo do <see cref="IPullRequestGithubApplication"/>: se o SaveChanges dele falhou, o registro do
    /// card e o PR que ele tentou gravar continuam rastreados e fariam o SaveChanges seguinte (o do item) falhar de novo.
    /// </summary>
    private void DiscardPendingPullRequestEntities()
    {
        foreach (var entry in context.ChangeTracker.Entries().Where(e => e.Entity is PullRequestRegister or PullRequestGithub).ToList())
        {
            if (entry.State == EntityState.Added)
                entry.State = EntityState.Detached;
            else if (entry.State is EntityState.Modified or EntityState.Deleted)
                entry.State = EntityState.Unchanged;
        }
    }

    /// <summary>PR aberto do mesmo card para o mesmo repositório e destino (de outro lote, do fluxo normal ou deste mesmo).</summary>
    private async Task<PullRequestGithub?> FindOpenPullRequestAsync(PromotionItem item, CancellationToken ct)
    {
        var repo = item.RepositoryId.ToLower();
        var target = item.TargetBranch.ToLower();
        return await context.PullRequestsGithub.AsNoTracking()
            .Where(x => x.CardNumber == item.CardNumber && x.Status == PullRequestGithubStatus.Open && x.GithubPrNumber != null
                        && x.RepositoryId.ToLower() == repo && x.TargetBranch.ToLower() == target)
            .OrderByDescending(x => x.Id)
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>Já existe PR aberto para este item? Fecha o item como "já existia" (sem executor, sem duplicar) e devolve true.</summary>
    private async Task<bool> TryReuseExistingAsync(PromotionItem item, CancellationToken ct)
    {
        var existing = await FindOpenPullRequestAsync(item, ct);
        if (existing is null)
            return false;
        item.MarkOpened(existing.GithubPrNumber!.Value, existing.Url, existing.Id, alreadyExisted: true, DateTimeOffset.UtcNow);
        return true;
    }

    private async Task<string> BuildDescriptionAsync(PromotionItem item, string version, CancellationToken ct)
    {
        // PR só abre com descrição de verdade: a nota da promoção sozinha não basta (card 79807).
        var description = await githubApplication.SavedDescriptionAsync(item.CardNumber, ct)
                          ?? throw new PrDomainException($"O card {item.CardNumber} não tem a descrição do PR no PRMake. " +
                                                         PullRequestDescription.MissingMessage);
        var how = item.Mode == PromotionMode.Direct
            ? $"PR da branch `{item.SourceBranch}`"
            : $"Cherry-pick de {item.CommitCount} commit(s) de `{item.SourceBranch}`";
        var note = $"Promoção {version}: {how} → `{item.TargetBranch}`.";
        return $"{StripPromotionNote(description)}\n\n---\n{note}";
    }

    /// <summary>Descrição vinda de um PR de promoção anterior: tira a nota dele (cada promoção leva só a sua).</summary>
    private static string StripPromotionNote(string description)
    {
        var at = description.LastIndexOf("\n---\nPromoção ", StringComparison.Ordinal);
        return (at > 0 ? description[..at] : description).Trim();
    }

    private async Task WriteTimelineAsync(PromotionItem item, string version, Guid owner, bool alreadyExisted, CancellationToken ct)
    {
        try
        {
            await timeline.CreateAsync(new CreateTimelineEntryRequest
            {
                CardNumber = item.CardNumber,
                Description = $"PR #{item.PullRequestNumber} {(alreadyExisted ? "já existente registrado" : "aberto")} pela promoção {version}: " +
                              $"{item.RepositoryId} ({item.NewBranch ?? item.SourceBranch} → {item.TargetBranch}) — {item.PullRequestUrl}"
            }, owner, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "Promoção: PR aberto, mas a timeline do card {Card} não foi atualizada", item.CardNumber);
        }
    }

    // ── Auxiliares ───────────────────────────────────────────────────────────────────────────────

    private async Task<bool> ExpireLeasesAsync(IEnumerable<PromotionItem> items, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var changed = false;
        foreach (var item in items.Where(i => i.Status == PromotionItemStatus.Running).ToList())
            changed |= item.ExpireLease(now);
        if (changed)
            await context.SaveChangesAsync(ct);
        return changed;
    }

    private async Task<PromotionBatch> LoadBatchAsync(Guid id, CancellationToken ct) =>
        await context.PromotionBatches.Include(b => b.Items).FirstOrDefaultAsync(b => b.Id == id, ct)
        ?? throw new PrDomainException("Lote não encontrado.");

    private async Task<PromotionItem> LoadItemAsync(Guid id, Guid owner, CancellationToken ct)
    {
        var item = await context.PromotionItems.Include(i => i.Batch).FirstOrDefaultAsync(i => i.Id == id, ct)
                   ?? throw new PrDomainException("Item não encontrado.");
        if (item.Batch!.OwnerUserId != owner)
            throw new PrDomainException("Este item é de outro usuário.");
        return item;
    }

    private static void EnsureOwner(PromotionBatch batch, Guid userId)
    {
        if (batch.OwnerUserId != userId)
            throw new PrDomainException("Só quem criou o lote pode alterá-lo.");
    }

    private async Task<Dictionary<string, AzureSummary>> CardSummariesAsync(IEnumerable<string> cards, CancellationToken ct)
    {
        var ids = cards.Where(c => long.TryParse(c, out _)).Select(long.Parse).Select(l => (int)l).Distinct().ToList();
        var map = new Dictionary<string, AzureSummary>();
        if (ids.Count == 0)
            return map;
        try
        {
            foreach (var s in await azure.GetCardsSummaryAsync(ids, ct))
                map[s.Id.ToString()] = new AzureSummary(s.Title, s.WorkItemType, s.AssignedTo, s.State);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Sem o DevOps a prévia segue só com o que o PRMake sabe do card.
            logger.LogWarning(e, "Promoção: não consegui ler os cards no Azure DevOps");
        }
        return map;
    }

    private record AzureSummary(string? Title, string? WorkItemType, string? AssignedTo, string? State);

    /// <summary>"AB#77317", " 77317 " → "77317".</summary>
    public static string NormalizeCard(string? raw)
    {
        var v = raw?.Trim() ?? string.Empty;
        if (v.StartsWith("AB#", StringComparison.OrdinalIgnoreCase))
            v = v[3..];
        return v.Trim();
    }

    private static List<PromotionPreviewCard> NormalizeCards(IEnumerable<PromotionPreviewCard> cards) =>
        cards.Select(c => new PromotionPreviewCard { Card = NormalizeCard(c.Card), Repository = c.Repository })
            .Where(c => c.Card.Length > 0)
            .GroupBy(c => c.Card + "|" + (c.Repository ?? string.Empty).ToLowerInvariant())
            .Select(g => g.First())
            .ToList();

    /// <summary>
    /// Nome da branch do cherry-pick a partir do padrão ({branch}, {target}, 0085: {suffix} = sufixo do destino no
    /// BranchSuffixByTarget — release-version → -rv —, ou -&lt;destino&gt; sem sufixo configurado); "/" do destino vira "-"
    /// para não criar pasta de ref.
    /// </summary>
    public static string BuildNewBranchName(string pattern, string sourceBranch, string target, IReadOnlyDictionary<string, string>? suffixes = null)
    {
        var safeTarget = Regex.Replace(target.Trim(), @"[^A-Za-z0-9._-]+", "-").Trim('-');
        var name = (string.IsNullOrWhiteSpace(pattern) ? "{branch}-{target}" : pattern)
            .Replace("{branch}", sourceBranch, StringComparison.OrdinalIgnoreCase)
            .Replace("{suffix}", BranchRules.SuffixFor(target, suffixes ?? BranchRules.ParseSuffixes(null)), StringComparison.OrdinalIgnoreCase)
            .Replace("{target}", safeTarget, StringComparison.OrdinalIgnoreCase);
        return name.Length <= PromotionItem.MaxBranchLength ? name : name[..PromotionItem.MaxBranchLength];
    }
}
