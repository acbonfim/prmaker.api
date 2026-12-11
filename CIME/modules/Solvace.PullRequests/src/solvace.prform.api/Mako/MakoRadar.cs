using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using solvace.azure.application.Contract;
using solvace.azure.domain.Models;
using solvace.executionplans.application;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.Responses;
using solvace.github.application.Contract;
using solvace.prform.domain.Enums;
using solvace.prform.Execution;
using solvace.prform.Infra.Contexts;

namespace solvace.prform.Mako;

/// <summary>0123: o radar não conseguiu consultar (sem integração do DevOps, DevOps fora) — vira falha da execução, não 500.</summary>
public sealed class MakoRadarException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// 0123: radar dos monitores do Mako — roda no servidor, SEM IA, dentro do request da própria pessoa (tela aberta → integração
/// do DevOps e do GitHub dela). Cada achado tem assinatura (o mesmo achado não vira outro item: o feed traz de volta) e
/// prioridade (o que vai para "Em destaque").
/// </summary>
public sealed class MakoRadar(IDevOpsDeskService devops, IGitHubService github, DefaultContext db,
    solvace.executionplans.infra.Contexts.ExecutionPlanContext plans, IHttpContextAccessor http,
    solvace.timeline.application.Contracts.IUserRepository users, ILogger<MakoRadar> logger, PrInbox? inbox = null) : IMakoRadar
{
    /// <summary>PRs para revisar: só os abertos nos últimos dias (o resto já é conversa do time).</summary>
    public static readonly TimeSpan PrWindow = TimeSpan.FromDays(14);
    public const int MaxPrs = 20;
    /// <summary>SLA: cards lidos um a um (o SLA é calculado no card) — no máximo estes.</summary>
    public const int MaxSlaCards = 15;
    /// <summary>Menções: discussion lida card a card (quem chamou e quando) — no máximo estes cards, os últimos comentários de cada.</summary>
    public const int MaxMentionCards = 15;
    public const int MentionComments = 30;

    public async Task<IReadOnlyList<MakoFinding>> ScanAsync(MakoTask task, CancellationToken ct)
    {
        try
        {
            return task.TemplateKey switch
            {
                MakoCatalog.PrReviewTemplate => inbox is null ? await PullRequestsAsync(task.UserId, task.Options().PrAuthors, ct)
                    : await TeamPullRequestsAsync(task.UserId, task.Options(), ct),
                MakoCatalog.SlaTemplate => await SlaAsync(task.Options(), ct),
                MakoCatalog.WaitsTemplate => await WaitsAsync(task.UserId, ct),
                MakoCatalog.MentionsTemplate => await MentionsAsync(task.Options(), ct),
                { } key when MakoCatalog.MonitorWiql(key, task.Options()) is { } wiql => await QueryAsync(key, wiql, ct),
                _ => []
            };
        }
        catch (Exception e) when (e is not OperationCanceledException and not MakoRadarException)
        {
            logger.LogWarning(e, "0123: radar do Mako falhou ({Template})", task.TemplateKey);
            throw new MakoRadarException($"Não consegui consultar agora: {e.Message}", e);
        }
    }

    private async Task<IReadOnlyList<MakoFinding>> QueryAsync(string key, string wiql, CancellationToken ct)
    {
        var result = await devops.QueryAsync(new DevOpsQueryRequest { Wiql = wiql, Fields = MakoCatalog.MonitorFields.ToList(), Top = 50 }, ct);
        var management = DeskRoles.Profile(DeskRoles.Of(http.HttpContext?.User ?? new())) == DeskRoles.ProfileManagement;
        return result.Items.Select(i =>
        {
            var id = i.Id.ToString(CultureInfo.InvariantCulture);
            var title = Str(i.Fields, "System.Title") ?? $"Card {id}";
            var state = Str(i.Fields, "System.State");
            var changed = Date(i.Fields, "System.ChangedDate");
            var stateSince = Date(i.Fields, "Microsoft.VSTS.Common.StateChangeDate");
            var by = Person(i.Fields, "System.ChangedBy");
            return key switch
            {
                MakoCatalog.UnassignedTemplate => new MakoFinding($"unassigned:{id}", id, title,
                    $"{Str(i.Fields, "System.WorkItemType")} · {state} · aberto {Ago(Date(i.Fields, "System.CreatedDate"))}",
                    management ? MakoPriority.High : MakoPriority.Normal, CardWidget(i, state), Action: $"Me ajude com o card #{id} que chegou sem dono: quem deveria assumir?"),
                MakoCatalog.WaitingTemplate when Replied(i.Fields, changed, stateSince) => new MakoFinding($"waiting-reply:{id}:{changed?.ToUnixTimeSeconds()}", id, title,
                    $"{by ?? "Alguém"} mexeu {Ago(changed)} · {state}", MakoPriority.High, CardWidget(i, state),
                    Action: $"O card #{id} estava esperando informação e {by ?? "alguém"} respondeu — resuma o que chegou e o que eu faço agora.",
                    At: changed, Event: true),
                MakoCatalog.WaitingTemplate => new MakoFinding($"waiting:{id}:{stateSince?.ToUnixTimeSeconds()}", id, title,
                    $"Segue aguardando retorno do cliente desde {Local(stateSince)} ({Days(stateSince)} dias)",
                    Days(stateSince) >= 3 ? MakoPriority.High : MakoPriority.Normal, CardWidget(i, state),
                    Action: $"O card #{id} segue aguardando retorno do cliente desde {Local(stateSince)}. Vale cobrar? Me sugira a mensagem."),
                MakoCatalog.StaleTemplate => new MakoFinding($"stale:{id}:{stateSince?.ToUnixTimeSeconds()}", id, title,
                    $"Em {state} desde {stateSince?.ToString("dd/MM", CultureInfo.InvariantCulture) ?? "?"} ({Days(stateSince)} dias)",
                    Days(stateSince) >= 2 * MakoCatalog.StaleDays ? MakoPriority.High : MakoPriority.Normal, CardWidget(i, state),
                    Action: $"O card #{id} está parado em {state} há {Days(stateSince)} dias. O que falta para andar?"),
                _ => new MakoFinding($"{key}:{id}", id, title, state, MakoPriority.Normal, CardWidget(i, state))
            };
        }).ToList();
    }

    /// <summary>
    /// Menções a você: a data é a do comentário que te chamou (não a última mexida no card — o board, a esteira ou outra pessoa mexer
    /// não é menção nova). Revisão = o comentário: outra menção no mesmo card traz o item de volta; menção antiga não vira aviso.
    /// </summary>
    private async Task<IReadOnlyList<MakoFinding>> MentionsAsync(MakoTaskOptions options, CancellationToken ct)
    {
        var result = await devops.QueryAsync(new DevOpsQueryRequest
        {
            Wiql = MakoCatalog.MonitorWiql(MakoCatalog.MentionsTemplate, options), Fields = MakoCatalog.MonitorFields.ToList(), Top = MaxMentionCards
        }, ct);
        if (result.Items.Count == 0) return [];
        var me = await devops.GetMeAsync(ct);
        var since = DateTimeOffset.UtcNow.AddDays(-MakoCatalog.MentionDays);
        var findings = new List<MakoFinding>();
        foreach (var i in result.Items.Take(MaxMentionCards))
        {
            DevOpsCommentsResponse comments;
            try { comments = await devops.GetCommentsAsync(i.Id, MentionComments, ct); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogInformation(e, "Mako: discussion do card {Card} indisponível para as menções", i.Id);
                continue;
            }
            if (LastMention(comments.Comments, me) is not { CreatedDate: { } at } c || at < since) continue;
            var id = i.Id.ToString(CultureInfo.InvariantCulture);
            var title = Str(i.Fields, "System.Title") ?? $"Card {id}";
            var who = c.Author?.DisplayName ?? "Alguém";
            var excerpt = MentionExcerpt(c.Html, me);
            findings.Add(new MakoFinding($"mention:{id}", id, title,
                $"{who} te mencionou {Ago(at)}{(excerpt.Length > 0 ? ": “" + excerpt + "”" : string.Empty)}",
                MakoPriority.High, CardWidget(i, Str(i.Fields, "System.State")),
                Action: $"{who} me mencionou no card #{id} em {Local(at)}. O que pediram e o que eu respondo?",
                Revision: c.Id.ToString(CultureInfo.InvariantCulture), At: at, Event: true));
        }
        return findings;
    }

    /// <summary>
    /// O comentário mais novo que te menciona (pela identidade do dono do token, ou "@Nome" no texto) e não é seu. Sem saber quem é
    /// você: o mais novo com menção a alguém.
    /// </summary>
    public static DevOpsComment? LastMention(IEnumerable<DevOpsComment> comments, DevOpsPersonInfo? me) =>
        comments.OrderByDescending(c => c.CreatedDate ?? DateTimeOffset.MinValue)
            .FirstOrDefault(c => !Mine(c.Author, me) && MentionsMe(c.Html, me));

    public static bool MentionsMe(string? html, DevOpsPersonInfo? me)
    {
        if (string.IsNullOrEmpty(html)) return false;
        if (me is null) return html.Contains("data-vss-mention=\"version:2.0,", StringComparison.OrdinalIgnoreCase);
        if (me.Id.Length > 0 && html.Contains(me.Id, StringComparison.OrdinalIgnoreCase)) return true;
        return me.DisplayName.Length > 0
               && System.Net.WebUtility.HtmlDecode(html).Contains("@" + me.DisplayName, StringComparison.OrdinalIgnoreCase);
    }

    private static bool Mine(DevOpsPersonInfo? author, DevOpsPersonInfo? me) =>
        author is not null && me is not null
        && ((author.Id.Length > 0 && string.Equals(author.Id, me.Id, StringComparison.OrdinalIgnoreCase))
            || (author.UniqueName.Length > 0 && string.Equals(author.UniqueName, me.UniqueName, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Trecho do comentário em volta da menção (texto, uma linha).</summary>
    public static string MentionExcerpt(string? html, DevOpsPersonInfo? me, int max = 160)
    {
        var text = solvace.azure.application.Services.DevOpsDeskMapping.HtmlToText(html, 4000).Replace('\n', ' ');
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();
        if (text.Length <= max) return text;
        var at = me is { DisplayName.Length: > 0 } ? text.IndexOf("@" + me.DisplayName, StringComparison.OrdinalIgnoreCase) : -1;
        // A menção costuma vir no fim ("… @Fulano @Ciclano"): o trecho mostra o pedido que vem antes dela.
        var start = at < 0 ? 0 : Math.Max(0, Math.Min(at - max / 2, text.Length - max));
        var cut = text.Substring(start, max).Trim();
        return (start > 0 ? "…" : string.Empty) + cut + (start + max < text.Length ? "…" : string.Empty);
    }

    private async Task<IReadOnlyList<MakoFinding>> SlaAsync(MakoTaskOptions options, CancellationToken ct)
    {
        var result = await devops.QueryAsync(new DevOpsQueryRequest
        {
            Wiql = MakoCatalog.MonitorWiql(MakoCatalog.SlaTemplate, options), Fields = MakoCatalog.MonitorFields.ToList(), Top = MaxSlaCards
        }, ct);
        var findings = new List<MakoFinding>();
        foreach (var item in result.Items.Take(MaxSlaCards))
        {
            DevOpsCardDetail card;
            try { card = await devops.GetCardAsync(item.Id, ct); }
            catch (Exception e) when (e is not OperationCanceledException) { continue; }
            var id = card.Id.ToString(CultureInfo.InvariantCulture);
            // Bug de retorno: o SLA conta da abertura (já estourado na volta) — o que importa é que ele voltou para você.
            if (MakoCatalog.IsReturn(card.Tags))
            {
                if (ReturnFinding(card) is { } back) findings.Add(back);
                continue;
            }
            if (card.Sla is not { Stopped: false } sla || sla.Level is not ("grave" or "attention")) continue;
            findings.Add(new MakoFinding($"sla:{id}", id, card.Title, $"SLA {(sla.Level == "grave" ? "grave" : "em atenção")}: {sla.Text} · {card.State}",
                sla.Level == "grave" ? MakoPriority.Urgent : MakoPriority.High,
                new { type = "card", card = id, state = card.State, sla = new { sla.Level, sla.Text, sla.Deadline } },
                Action: $"O SLA do card #{id} está {(sla.Level == "grave" ? "grave" : "em atenção")} ({sla.Text}). O que eu faço primeiro?"));
        }
        return findings;
    }

    /// <summary>
    /// Card de retorno que voltou há até <see cref="MakoCatalog.ReturnDays"/> dias: um aviso por volta (a data da volta entra na
    /// assinatura), com o estado/coluna para onde voltou e quem devolveu.
    /// </summary>
    public static MakoFinding? ReturnFinding(DevOpsCardDetail card)
    {
        var since = Date(card.Fields, "Microsoft.VSTS.Common.StateChangeDate");
        if (since is not { } at || DateTimeOffset.UtcNow - at > TimeSpan.FromDays(MakoCatalog.ReturnDays)) return null;
        var id = card.Id.ToString(CultureInfo.InvariantCulture);
        var column = Str(card.Fields, "System.BoardColumn");
        var by = Person(card.Fields, "System.ChangedBy");
        var where = column is { Length: > 0 } && !string.Equals(column, card.State, StringComparison.OrdinalIgnoreCase) ? $"{card.State} · {column}" : card.State;
        return new MakoFinding($"return:{id}:{at.ToUnixTimeSeconds()}", id, card.Title,
            $"Voltou para {where} {Ago(at)}{(by is null ? string.Empty : " por " + by)}",
            MakoPriority.High, new { type = "card", card = id, workItemType = card.Type, state = card.State },
            Action: $"O card #{id} voltou (retorno) para {where}. Leia a discussion e me diga o que pediram de novo e o que eu faço primeiro.",
            At: at, Event: true);
    }

    /// <summary>
    /// 0133: PRs abertos do time pelo GitHub (inclusive os abertos direto no GitHub, fora do PRMake), dos autores e repositórios
    /// do filtro, abertos nos últimos dias e fora de rascunho. Aberto há mais de 24 h sobe para urgente. Sem resposta do GitHub
    /// de nenhum repositório, a execução falha e o feed fica como está.
    /// </summary>
    private async Task<IReadOnlyList<MakoFinding>> TeamPullRequestsAsync(Guid me, MakoTaskOptions options, CancellationToken ct)
    {
        PrInboxResponse box;
        try { box = await inbox!.ListAsync(me, options, reviews: false, ct); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new MakoRadarException("Não consegui ver os PRs no GitHub (confira a sua integração do GitHub).", e);
        }
        if (box.Repos.Count > 0 && box.Errors.Count == box.Repos.Count)
            throw new MakoRadarException("O GitHub não respondeu os PRs dos repositórios do time agora — tento de novo no próximo ciclo.");
        var now = DateTimeOffset.UtcNow;
        return box.ToReview.Where(p => now - p.CreatedAt <= PrWindow).Take(MaxPrs).Select(p => PrFinding(p, now)).ToList();
    }

    public static MakoFinding PrFinding(PrInboxItem p, DateTimeOffset now)
    {
        var repo = PrInbox.Short(p.Repository);
        var card = p.Card ?? string.Empty;
        return new MakoFinding(p.Signature, card, $"{repo} #{p.Number} — {p.Title}",
            $"{p.Source} → {p.Target} · aberto {Ago(p.CreatedAt)} por {p.AuthorName}{(p.PrId is null ? " (direto no GitHub)" : string.Empty)}",
            now - p.CreatedAt >= MakoCatalog.PrReviewUrgentAfter ? MakoPriority.Urgent : MakoPriority.High,
            new
            {
                type = "pr", prId = p.PrId, repository = p.Repository, number = p.Number, url = p.Url, title = p.Title,
                source = p.Source, target = p.Target, card = p.Card, author = p.AuthorName, login = p.Author, createdAt = p.CreatedAt,
                autoMerge = p.AutoMerge
            },
            p.Url,
            $"Revise o PR {p.Url} ({(card.Length > 0 ? "card #" + card + ", " : string.Empty)}{p.Source} → {p.Target}): leia o diff, confira com a Base " +
            "Solvace/engenharia reversa as regras que ele toca e me diga os riscos, o que está bom e o que pedir de ajuste. Não aprove nem mescle — eu decido.",
            At: p.CreatedAt);
    }

    /// <summary>
    /// PRs abertos pelo PRMake por outra pessoa, nos últimos dias, que seguem abertos e fora de rascunho no GitHub (status ao
    /// vivo, com cache). Aberto há mais de 24 h sobe para urgente.
    /// </summary>
    private async Task<IReadOnlyList<MakoFinding>> PullRequestsAsync(Guid me, IReadOnlyList<Guid>? authors, CancellationToken ct)
    {
        var since = DateTimeOffset.UtcNow - PrWindow;
        var q = db.PullRequestsGithub.AsNoTracking()
            .Where(p => p.Status == PullRequestGithubStatus.Open && !p.IsDraft && p.GithubPrNumber != null && p.UserId != me && p.CreatedAt >= since);
        // 0124: só de quem a pessoa escolheu (vazio = todo mundo).
        if (authors is { Count: > 0 }) q = q.Where(p => authors.Contains(p.UserId));
        var prs = await q.OrderByDescending(p => p.CreatedAt).Take(MaxPrs)
            .Select(p => new { p.Id, p.CardNumber, p.RepositoryId, p.GithubPrNumber, p.Url, p.Title, p.BranchName, p.TargetBranch, p.CreatedAt, p.UserId })
            .ToListAsync(ct);
        if (prs.Count == 0) return [];
        // 0124: o status do banco fica velho (PR mesclado/fechado no GitHub continuava "aberto" e ia para o feed) — só entra
        // PR confirmado aberto pelo GitHub agora; sem resposta do GitHub, a execução falha e o feed fica como está.
        var live = new Dictionary<(string, int), (string Status, bool Draft)>();
        IReadOnlyList<solvace.github.domain.Responses.PullRequestStatusResponse> statuses;
        try
        {
            statuses = await github.GetPullRequestsStatusAsync(prs.Select(p => (p.RepositoryId, p.GithubPrNumber!.Value)), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new MakoRadarException("Não consegui ver no GitHub se os PRs ainda estão abertos (confira a sua integração do GitHub).", e);
        }
        foreach (var st in statuses)
            if (string.IsNullOrEmpty(st.Error)) live[(st.Repository.ToLowerInvariant(), st.Number)] = (st.Status, st.IsDraft);
        if (live.Count == 0)
            throw new MakoRadarException("O GitHub não respondeu o status dos PRs agora — tento de novo no próximo ciclo.");
        prs = prs.Where(p => live.TryGetValue((p.RepositoryId.ToLowerInvariant(), p.GithubPrNumber!.Value), out var s)
                             && s.Status == PullRequestGithubStatus.Open && !s.Draft).ToList();
        // Quem abriu: o nome da pessoa (o registro guarda o id).
        var names = new Dictionary<Guid, string?>();
        foreach (var id in prs.Select(p => p.UserId).Distinct())
        {
            try { names[id] = await users.GetFullNameAsync(id, ct); }
            catch (Exception e) when (e is not OperationCanceledException) { names[id] = null; }
        }
        var now = DateTimeOffset.UtcNow;
        return prs
            .Select(p =>
            {
                var author = names.GetValueOrDefault(p.UserId);
                var age = now - p.CreatedAt;
                var repo = p.RepositoryId.Contains('/') ? p.RepositoryId[(p.RepositoryId.LastIndexOf('/') + 1)..] : p.RepositoryId;
                return new MakoFinding($"pr:{p.Id}", p.CardNumber, $"{repo} #{p.GithubPrNumber} — {p.Title}",
                    $"{p.BranchName} → {p.TargetBranch} · aberto {Ago(p.CreatedAt)}{(string.IsNullOrWhiteSpace(author) ? string.Empty : " por " + author)}",
                    age >= MakoCatalog.PrReviewUrgentAfter ? MakoPriority.Urgent : MakoPriority.High,
                    new
                    {
                        type = "pr", prId = p.Id, repository = p.RepositoryId, number = p.GithubPrNumber, url = p.Url, title = p.Title,
                        source = p.BranchName, target = p.TargetBranch, card = p.CardNumber, author, createdAt = p.CreatedAt
                    },
                    p.Url,
                    $"Revise o PR {p.Url} (card #{p.CardNumber}, {p.BranchName} → {p.TargetBranch}): leia o diff, confira com a Base Solvace/engenharia " +
                    "reversa as regras que ele toca e me diga os riscos, o que está bom e o que pedir de ajuste. Não aprove nem mescle — eu decido.");
            }).ToList();
    }

    /// <summary>
    /// Sub-tarefas dos itens da pessoa (criados por ela ou de planos dela) aguardando algo — "você está travado aguardando o chamado
    /// do card X desde …". Uma consulta só, no schema execution.
    /// </summary>
    private async Task<IReadOnlyList<MakoFinding>> WaitsAsync(Guid me, CancellationToken ct)
    {
        var myPlans = plans.Plans.AsNoTracking().Where(p => p.CreatedByUserId == me).Select(p => (Guid?)p.Id);
        var rows = await (from t in plans.WorkItemTasks.AsNoTracking()
                          join w in plans.WorkItems.AsNoTracking() on t.WorkItemId equals w.Id
                          where t.Status == solvace.executionplans.domain.Entities.WorkTaskStatus.Waiting
                                && (w.CreatedBy == me || myPlans.Contains(w.PlanId))
                                // 0124: item encerrado não trava ninguém (sub-tarefa esquecida em "aguardando").
                                && w.Status != WorkItemStatus.Completed && w.Status != WorkItemStatus.Cancelled
                                && w.Status != WorkItemStatus.Reverted && w.Status != WorkItemStatus.Reverting
                          orderby t.UpdatedAt
                          select new { t.Id, t.Number, t.Title, t.Kind, t.StartedAt, t.UpdatedAt, w.CardNumber, ItemNumber = w.Number, ItemTitle = w.Title })
            .Take(30).ToListAsync(ct);
        // 0124: card já fechado no DevOps (Closed, Done, Removed…) não está travado — a espera ficou esquecida no item.
        var closed = await ClosedCardsAsync(rows.Select(r => r.CardNumber).Where(OwnerKey.IsCard).Distinct().ToList(), ct);
        return rows.Where(r => (OwnerKey.IsCard(r.CardNumber) && !closed.Contains(r.CardNumber)) || EpicKey.IsEpic(r.CardNumber)).Select(r =>
        {
            var since = r.StartedAt ?? r.UpdatedAt;
            var what = WaitLabel(r.Kind, r.Title);
            return new MakoFinding($"wait:{r.Id}", r.CardNumber, $"aguardando {what}",
                $"Você está aguardando {what} no {(EpicKey.IsEpic(r.CardNumber) ? "épico " + r.CardNumber : "card #" + r.CardNumber)} desde {Local(since)} " +
                $"(item #{r.ItemNumber} {r.ItemTitle}, sub-tarefa #{r.Number}).",
                Days(since) >= 2 ? MakoPriority.High : MakoPriority.Normal,
                new { type = "wait", card = r.CardNumber, item = r.ItemNumber, task = r.Number, since },
                Action: $"Estou aguardando {what} no card {r.CardNumber} (sub-tarefa #{r.Number}) desde {Local(since)}. Tem algo que eu possa fazer para destravar?");
        }).ToList();
    }

    /// <summary>Cards fechados no DevOps entre os informados (falha na consulta = nenhum: o aviso segue, sem esconder nada).</summary>
    private async Task<HashSet<string>> ClosedCardsAsync(IReadOnlyList<string> cards, CancellationToken ct)
    {
        var ids = cards.Where(c => int.TryParse(c, out _)).Take(200).ToList();
        if (ids.Count == 0) return [];
        try
        {
            var result = await devops.QueryAsync(new DevOpsQueryRequest
            {
                Wiql = $"SELECT [System.Id] FROM WorkItems WHERE [System.Id] IN ({string.Join(", ", ids)})",
                Fields = ["System.Id", "System.State"],
                Top = ids.Count
            }, ct);
            return result.Items
                .Where(i => Str(i.Fields, "System.State") is { } st && MakoCatalog.ClosedStates.Contains(st, StringComparer.OrdinalIgnoreCase))
                .Select(i => i.Id.ToString(CultureInfo.InvariantCulture)).ToHashSet();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogInformation(e, "0124: estado dos cards indisponível — as esperas seguem sem o filtro de fechados");
            return [];
        }
    }

    public static string WaitLabel(string kind, string title)
    {
        var k = kind.ToLowerInvariant();
        return k.Contains("ticket") || k.Contains("chamado") ? "o chamado"
            : k.StartsWith("pr") || k.Contains("merge") ? "o merge do PR"
            : k.Contains("qa") ? "a validação em QA"
            : k.Contains("deploy") || k.Contains("aws") ? "o deploy"
            : k.Contains("teams") || k.Contains("aprovacao") ? "a aprovação"
            : $"\"{(title.Length <= 60 ? title : title[..60] + "…")}\"";
    }

    /// <summary>Alguém mexeu no card depois que ele entrou em Waiting (e não foi a própria pessoa — o responsável).</summary>
    private static bool Replied(IReadOnlyDictionary<string, JsonElement> f, DateTimeOffset? changed, DateTimeOffset? stateSince)
    {
        if (changed is not { } c || stateSince is not { } s || c - s < TimeSpan.FromMinutes(5)) return false;
        var by = Unique(f, "System.ChangedBy");
        var owner = Unique(f, "System.AssignedTo");
        return by is not null && !string.Equals(by, owner, StringComparison.OrdinalIgnoreCase);
    }

    private static string? Unique(IReadOnlyDictionary<string, JsonElement> f, string key) =>
        f.TryGetValue(key, out var v)
            ? v.ValueKind == JsonValueKind.Object && v.TryGetProperty("uniqueName", out var u) ? u.GetString()
            : v.ValueKind == JsonValueKind.String ? v.GetString() : null
            : null;

    private static string Local(DateTimeOffset? at) =>
        at is { } a ? TimeZoneInfo.ConvertTime(a, CardSituation.Brasilia).ToString("dd/MM HH:mm", CultureInfo.InvariantCulture) : "?";

    private static object CardWidget(DevOpsQueryItem i, string? state) => new
    {
        type = "card",
        card = i.Id.ToString(CultureInfo.InvariantCulture),
        workItemType = Str(i.Fields, "System.WorkItemType"),
        state
    };

    private static string? Str(IReadOnlyDictionary<string, JsonElement> f, string key) =>
        f.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static DateTimeOffset? Date(IReadOnlyDictionary<string, JsonElement> f, string key) =>
        Str(f, key) is { } s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null;

    private static string? Person(IReadOnlyDictionary<string, JsonElement> f, string key) =>
        f.TryGetValue(key, out var v)
            ? v.ValueKind == JsonValueKind.Object && v.TryGetProperty("displayName", out var n) ? n.GetString()
            : v.ValueKind == JsonValueKind.String ? v.GetString()?.Split('<')[0].Trim() : null
            : null;

    private static int Days(DateTimeOffset? since) => since is { } s ? Math.Max(0, (int)(DateTimeOffset.UtcNow - s).TotalDays) : 0;

    private static string Ago(DateTimeOffset? at)
    {
        if (at is not { } a) return "há pouco";
        var d = DateTimeOffset.UtcNow - a;
        return d.TotalMinutes < 60 ? $"há {Math.Max(1, (int)d.TotalMinutes)} min"
            : d.TotalHours < 24 ? $"há {(int)d.TotalHours} h"
            : $"há {(int)d.TotalDays} d";
    }
}
