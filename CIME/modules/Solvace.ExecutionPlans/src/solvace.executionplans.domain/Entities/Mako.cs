using System.Globalization;
using System.Text.Json;
using solvace.executionplans.domain.Responses;

namespace solvace.executionplans.domain.Entities;

/// <summary>
/// 0123: chave da conversa do <b>Mako</b> (assistente pessoal) — <c>MAKO-&lt;id da pessoa sem hífens&gt;</c>. Como <c>E123</c> e
/// <c>PRMAKE</c>, vai como <c>CardNumber</c> na conversa e na fila; não é card do DevOps (<see cref="OwnerKey.IsCard"/>). Uma por
/// pessoa, só dela.
/// </summary>
public static class MakoKey
{
    public const string Prefix = "MAKO-";

    public static string Of(Guid userId) => Prefix + userId.ToString("N");

    /// <summary>Lê a chave (<c>MAKO-…</c>, sem caixa, com <c>#</c>) e devolve a pessoa dona da conversa.</summary>
    public static bool TryParse(string? key, out Guid userId)
    {
        userId = Guid.Empty;
        var k = ChatKey.CaseOf((key ?? string.Empty).Trim().TrimStart('#'));
        return k.Length == Prefix.Length + 32
               && k.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
               && Guid.TryParseExact(k[Prefix.Length..], "N", out userId)
               && userId != Guid.Empty;
    }

    public static bool Is(string? key) => TryParse(key, out _);

    /// <summary>Chave normalizada (prefixo em maiúsculas, id em minúsculas); null se não for do Mako.</summary>
    public static string? Normalize(string? key) => TryParse(key, out var id) ? Of(id) : null;

    /// <summary>A conversa é desta pessoa?</summary>
    public static bool IsOwner(string? key, Guid? userId) => userId is { } u && u != Guid.Empty && TryParse(key, out var owner) && owner == u;
}

/// <summary>0123: valores fixos do Mako (compartilhados com o front — mantenha em sincronia).</summary>
public static class MakoValues
{
    public const string Name = "Mako";

    public static class FeedKind
    {
        public const string Notice = "notice";
        public const string Reminder = "reminder";
        public const string Suggestion = "suggestion";
        public const string TaskRun = "task-run";
        public const string Card = "card";
        public const string Insight = "insight";
        public static readonly IReadOnlyList<string> All = [Notice, Reminder, Suggestion, TaskRun, Card, Insight];
    }

    public static class SuggestionStatus
    {
        public const string Open = "open";
        public const string Accepted = "accepted";
        public const string Dismissed = "dismissed";
    }

    public static class TaskKind
    {
        /// <summary>Uma vez, no horário.</summary>
        public const string Once = "once";
        /// <summary>Repete pela agenda; roda no executor (IA).</summary>
        public const string Recurring = "recurring";
        /// <summary>Repete pela agenda; roda no servidor sem IA (radar) — só avisa quando acha algo novo.</summary>
        public const string Monitor = "monitor";
        public static readonly IReadOnlyList<string> All = [Once, Recurring, Monitor];
    }

    public static class Every
    {
        public const string Daily = "daily";
        public const string Weekdays = "weekdays";
        public const string Weekly = "weekly";
        public const string Hours = "hours";
        public static readonly IReadOnlyList<string> All = [Daily, Weekdays, Weekly, Hours];
    }

    public static class RunStatus
    {
        public const string Running = "running";
        public const string Done = "done";
        /// <summary>Monitor rodou e não achou nada novo (não vira aviso).</summary>
        public const string Quiet = "quiet";
        public const string Failed = "failed";
        public const string Skipped = "skipped";
    }

    public static class MemoryKind
    {
        public const string Preference = "preference";
        public const string Routine = "routine";
        public const string Responsibility = "responsibility";
        public const string Fact = "fact";
        public static readonly IReadOnlyList<string> All = [Preference, Routine, Responsibility, Fact];
    }

    public static class MemorySource
    {
        public const string Person = "person";
        public const string Mako = "mako";
        public const string Daily = "daily";
        /// <summary>0129: veio da outra IA da pessoa (Importar memória).</summary>
        public const string Import = "import";
    }

    public static class PermissionState
    {
        public const string Granted = "granted";
        public const string Denied = "denied";
        public const string Prompt = "prompt";
        public const string Unavailable = "unavailable";
        public static readonly IReadOnlyList<string> All = [Granted, Denied, Prompt, Unavailable];
    }

    public static class PermissionScope
    {
        public const string Browser = "browser";
        public const string Machine = "machine";
        public static readonly IReadOnlyList<string> All = [Browser, Machine];
    }

    public static string Normalize(string? value, IReadOnlyList<string> all, string what, string? fallback = null)
    {
        var v = (value ?? string.Empty).Trim().ToLowerInvariant();
        if (v.Length == 0 && fallback is not null) return fallback;
        if (!all.Contains(v))
            throw new DomainException($"{what} inválido: '{value}' (use {string.Join(", ", all)}).");
        return v;
    }

    internal static string Clip(string? text, int max, string what, bool required = true)
    {
        var t = (text ?? string.Empty).Trim();
        if (required && t.Length == 0) throw new DomainException($"Informe {what}.");
        return t.Length <= max ? t : t[..max];
    }
}

/// <summary>0123: o que o Mako precisa guardar da pessoa além da conversa (apresentação e leitura do feed).</summary>
public class MakoProfile
{
    public Guid UserId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; private set; }
    /// <summary>Quando o Mako se apresentou (mensagem nº 1, sem IA).</summary>
    public DateTimeOffset? IntroducedAt { get; private set; }
    /// <summary>Até quando a pessoa já viu o feed (o botão anima com item mais novo).</summary>
    public DateTimeOffset? FeedSeenAt { get; private set; }
    /// <summary>Último aviso de "cards que você trata" gerado (um por dia).</summary>
    public DateTimeOffset? CardsDigestAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    /// <summary>
    /// 0133: papéis da pessoa no último acesso (separados por vírgula) — a varredura do servidor roda os monitores com a identidade
    /// dela sem a tela aberta.
    /// </summary>
    public string? Roles { get; private set; }
    /// <summary>0133: login do GitHub da pessoa (aprendido pelo token dela) — liga os PRs abertos direto no GitHub a quem abriu.</summary>
    public string? GitHubLogin { get; private set; }
    /// <summary>0133: última varredura do servidor (vigia do relay) desta pessoa.</summary>
    public DateTimeOffset? SweptAt { get; private set; }

    public IReadOnlyList<string> RoleList() =>
        (Roles ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    /// <summary>Guarda os papéis do acesso atual; devolve true quando mudou.</summary>
    public bool SetRoles(IEnumerable<string> roles, DateTimeOffset now)
    {
        var joined = string.Join(',', roles.Select(r => r.Trim().ToLowerInvariant()).Where(r => r.Length > 0).Distinct().OrderBy(r => r));
        var value = joined.Length == 0 ? null : joined.Length <= 200 ? joined : joined[..200];
        if (value == Roles) return false;
        Roles = value;
        UpdatedAt = now;
        return true;
    }

    public bool SetGitHubLogin(string? login, DateTimeOffset now)
    {
        var value = string.IsNullOrWhiteSpace(login) ? null : login.Trim().Length <= 100 ? login.Trim() : login.Trim()[..100];
        if (value is null || string.Equals(value, GitHubLogin, StringComparison.Ordinal)) return false;
        GitHubLogin = value;
        UpdatedAt = now;
        return true;
    }

    public void Swept(DateTimeOffset now) => SweptAt = now;

    protected MakoProfile() { }

    public MakoProfile(Guid userId, string name, DateTimeOffset now)
    {
        if (userId == Guid.Empty) throw new DomainException("Pessoa inválida.");
        UserId = userId;
        Name = MakoValues.Clip(name, 200, "o nome", required: false);
        CreatedAt = UpdatedAt = now;
    }

    public void Rename(string name, DateTimeOffset now)
    {
        var n = MakoValues.Clip(name, 200, "o nome", required: false);
        if (n.Length == 0 || n == Name) return;
        Name = n;
        UpdatedAt = now;
    }

    public void MarkIntroduced(DateTimeOffset now) { IntroducedAt ??= now; UpdatedAt = now; }
    public void SeeFeed(DateTimeOffset now) { FeedSeenAt = now; UpdatedAt = now; }
    public void MarkCardsDigest(DateTimeOffset now) { CardsDigestAt = now; UpdatedAt = now; }
}

/// <summary>0123: uma coisa que o Mako sabe da pessoa — uma frase, editável por ela.</summary>
public class MakoMemory
{
    public const int MaxTextLength = 500;
    public const int MaxPerUser = 300;

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public string Text { get; private set; } = string.Empty;
    public string Kind { get; private set; } = MakoValues.MemoryKind.Fact;
    public bool Pinned { get; private set; }
    public string Source { get; private set; } = MakoValues.MemorySource.Person;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    protected MakoMemory() { }

    public MakoMemory(Guid userId, string text, string? kind, bool pinned, string source, DateTimeOffset now)
    {
        Id = Guid.NewGuid();
        UserId = userId;
        Source = source;
        CreatedAt = now;
        Update(text, kind, pinned, now);
    }

    public void Update(string? text, string? kind, bool? pinned, DateTimeOffset now)
    {
        if (text is not null) Text = MakoValues.Clip(text, MaxTextLength, "o que o Mako deve lembrar");
        if (kind is not null || Kind.Length == 0) Kind = MakoValues.Normalize(kind, MakoValues.MemoryKind.All, "Tipo de memória", MakoValues.MemoryKind.Fact);
        if (pinned is { } p) Pinned = p;
        UpdatedAt = now;
    }
}

/// <summary>0123: prioridade de um item do feed (o que vai para "Em destaque" e quanto tempo até voltar para a frente).</summary>
public static class MakoPriority
{
    public const int Low = 0;
    public const int Normal = 1;
    public const int High = 2;
    public const int Urgent = 3;

    public static int Clamp(int? p) => Math.Clamp(p ?? Normal, Low, Urgent);

    /// <summary>De quanto em quanto tempo um item ainda relevante volta para a frente (null = não volta).</summary>
    public static TimeSpan? BumpEvery(int priority) => priority switch
    {
        Urgent => TimeSpan.FromHours(2),
        High => TimeSpan.FromHours(6),
        Normal => TimeSpan.FromHours(24),
        _ => null
    };

}

/// <summary>
/// 0123: item do feed do Mako (aviso, lembrete, sugestão, resultado de tarefa, card, percepção). O feed é <b>vivo</b>: a ordem é
/// por <see cref="BumpedAt"/> (entrada ou volta para a frente), o que é urgente/alto e não resolvido fica em "Em destaque", o que
/// continua relevante volta (<see cref="Bump"/>, de tempos em tempos pela prioridade) e o que deixou de valer é
/// <see cref="Resolve">resolvido</see> e desce. O <see cref="WidgetJson"/> é o "cartão" (contagem regressiva, card, PR, execução).
/// </summary>
public class MakoFeedItem
{
    public const int MaxTitleLength = 200;
    public const int MaxBodyLength = 4000;
    public const int MaxWidgetLength = 8000;
    public const int MaxDigestLength = 1500;
    /// <summary>Leitura pedida há mais que isto e não feita: desiste (não fica "lendo…" para sempre).</summary>
    public static readonly TimeSpan DigestGiveUpAfter = TimeSpan.FromDays(2);

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public string Kind { get; private set; } = MakoValues.FeedKind.Notice;
    public string? Icon { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public string? Body { get; private set; }
    public string? Card { get; private set; }
    public string? Link { get; private set; }
    public string? WidgetJson { get; private set; }
    public bool Liked { get; private set; }
    public DateTimeOffset? ReadAt { get; private set; }
    /// <summary>Só nas sugestões: open | accepted | dismissed.</summary>
    public string? Status { get; private set; }
    /// <summary>Texto que vai para a conversa quando a pessoa aceita a sugestão (ou para o Discutir).</summary>
    public string? Action { get; private set; }
    public Guid? TaskId { get; private set; }
    public long? RunId { get; private set; }
    /// <summary>Assinatura do achado (o mesmo achado não vira outro item: o existente volta para a frente).</summary>
    public string? Signature { get; private set; }
    public int Priority { get; private set; } = MakoPriority.Normal;
    /// <summary>Quando entrou ou voltou para a frente (ordem do feed).</summary>
    public DateTimeOffset BumpedAt { get; private set; }
    /// <summary>Quantas vezes voltou para a frente.</summary>
    public int Bumps { get; private set; }
    /// <summary>Deixou de valer (PR mesclado, card com dono, card que andou) — desce no feed.</summary>
    public DateTimeOffset? ResolvedAt { get; private set; }
    /// <summary>A pessoa tirou do feed (ou já agiu: aprovou o PR) — o monitor não traz de volta.</summary>
    public DateTimeOffset? DismissedAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    /// <summary>
    /// Resumo do Mako (pt-BR): o que estão pedindo ou questionando no card/PR e o que a pessoa faz — escrito pelo executor dela
    /// depois de ler todo o contexto (tarefa "Ler e resumir os avisos").
    /// </summary>
    public string? Digest { get; private set; }
    public DateTimeOffset? DigestAt { get; private set; }
    /// <summary>Leitura pedida (aviso novo ou com novidade) e ainda não feita.</summary>
    public DateTimeOffset? DigestAskedAt { get; private set; }

    public bool DigestPending(DateTimeOffset now) => DigestAskedAt is { } at && now - at < DigestGiveUpAfter && DismissedAt is null;

    /// <summary>Pede a leitura (aviso novo, menção nova, resposta nova).</summary>
    public void AskDigest(DateTimeOffset now) => DigestAskedAt = now;

    /// <summary>Nunca foi lido nem pedido (aviso de antes da leitura existir).</summary>
    public bool NeverDigested => Digest is null && DigestAt is null && DigestAskedAt is null;

    /// <summary>Resumo escrito pelo Mako; vazio = não deu para resumir (a leitura é encerrada sem texto).</summary>
    public void SetDigest(string? text, DateTimeOffset now)
    {
        DigestAskedAt = null;
        DigestAt = now;
        if (string.IsNullOrWhiteSpace(text)) return;
        var t = text.Trim();
        Digest = t.Length <= MaxDigestLength ? t : t[..MaxDigestLength].TrimEnd() + "…";
    }

    protected MakoFeedItem() { }

    public MakoFeedItem(Guid userId, string kind, string title, string? body, DateTimeOffset now, string? icon = null, string? card = null,
        string? link = null, JsonElement? widget = null, string? action = null, Guid? taskId = null, long? runId = null, string? signature = null,
        int priority = MakoPriority.Normal)
    {
        Id = Guid.NewGuid();
        UserId = userId;
        Kind = MakoValues.Normalize(kind, MakoValues.FeedKind.All, "Tipo do aviso");
        Status = Kind == MakoValues.FeedKind.Suggestion ? MakoValues.SuggestionStatus.Open : null;
        TaskId = taskId;
        RunId = runId;
        Signature = string.IsNullOrWhiteSpace(signature) ? null : MakoValues.Clip(signature, 200, "a assinatura");
        CreatedAt = BumpedAt = now;
        Refresh(title, body, icon, card, link, widget, action, priority);
    }

    /// <summary>Atualiza o conteúdo (o achado mudou: outro estado, outro prazo) sem mexer na ordem.</summary>
    public void Refresh(string title, string? body, string? icon, string? card, string? link, JsonElement? widget, string? action, int priority)
    {
        Title = MakoValues.Clip(title, MaxTitleLength, "o título");
        Body = string.IsNullOrWhiteSpace(body) ? null : MakoValues.Clip(body, MaxBodyLength, "o texto");
        Icon = string.IsNullOrWhiteSpace(icon) ? null : MakoValues.Clip(icon, 40, "o ícone");
        Card = string.IsNullOrWhiteSpace(card) ? null : MakoValues.Clip(card.TrimStart('#'), 100, "o card");
        Link = string.IsNullOrWhiteSpace(link) ? null : MakoValues.Clip(link, 500, "o link");
        if (widget is { ValueKind: JsonValueKind.Object } w)
        {
            var raw = w.GetRawText();
            if (raw.Length > MaxWidgetLength) throw new DomainException("O cartão do aviso é grande demais.");
            WidgetJson = raw;
        }
        Action = string.IsNullOrWhiteSpace(action) ? null : MakoValues.Clip(action, 2000, "a ação");
        Priority = MakoPriority.Clamp(priority);
    }

    public void Like(bool liked) => Liked = liked;
    public void MarkRead(DateTimeOffset now) => ReadAt ??= now;

    /// <summary>Ainda relevante: está na hora de voltar para a frente? (pela prioridade; resolvido volta na hora)</summary>
    public bool DueForBump(DateTimeOffset now) =>
        DismissedAt is null && (ResolvedAt is not null || (MakoPriority.BumpEvery(Priority) is { } every && now - BumpedAt >= every));

    /// <summary>Volta para a frente (não lido de novo — o botão anima); resolvido volta a valer.</summary>
    public void Bump(DateTimeOffset now)
    {
        BumpedAt = now;
        Bumps++;
        ReadAt = null;
        ResolvedAt = null;
    }

    public void Resolve(DateTimeOffset now) => ResolvedAt ??= now;

    /// <summary>Volta a valer sem vir para a frente (acontecimento que reapareceu na consulta).</summary>
    public void Reopen() => ResolvedAt = null;

    /// <summary>A pessoa tirou do feed ou já resolveu por ela — resolvido e nunca volta.</summary>
    public void Dismiss(DateTimeOffset now)
    {
        DismissedAt ??= now;
        ResolvedAt ??= now;
        ReadAt ??= now;
    }

    /// <summary>
    /// Em destaque: o que é <b>novo e importa</b> — não lido, sem resolver, de prioridade normal para cima (sugestão só se for alta).
    /// Lido sai do destaque e segue no feed; o que volta para a frente (<see cref="Bump"/>) fica não lido e volta ao destaque.
    /// </summary>
    public bool IsHighlight(DateTimeOffset now) =>
        ResolvedAt is null && ReadAt is null
        && Priority >= (Kind == MakoValues.FeedKind.Suggestion ? MakoPriority.High : MakoPriority.Normal)
        && (Kind != MakoValues.FeedKind.Suggestion || Status == MakoValues.SuggestionStatus.Open);

    public void Decide(bool accept, DateTimeOffset now)
    {
        if (Kind != MakoValues.FeedKind.Suggestion) throw new DomainException("Só sugestão se aceita ou dispensa.");
        if (Status != MakoValues.SuggestionStatus.Open) throw new DomainException("Esta sugestão já foi decidida.");
        Status = accept ? MakoValues.SuggestionStatus.Accepted : MakoValues.SuggestionStatus.Dismissed;
        ReadAt ??= now;
        ResolvedAt ??= now;
    }
}

/// <summary>
/// 0123: tarefa do Mako — uma vez (horário), recorrente (executor, com IA) ou monitor (servidor, sem IA). A agenda é em
/// Brasília (<see cref="CardSituation.Brasilia"/>) e o próximo horário fica em <see cref="NextRunAt"/> (UTC): o tique da 0103
/// (sinais de vida dos executores) dispara as devidas — sem timer próprio.
/// </summary>
public class MakoTask
{
    public const int MaxTitleLength = 200;
    public const int MaxInstructionLength = 12000;
    public const int MaxPerUser = 60;
    /// <summary>Menor intervalo de "a cada N horas".</summary>
    public const int MinHours = 1;

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public string UserName { get; private set; } = string.Empty;
    public string Title { get; private set; } = string.Empty;
    public string Instruction { get; private set; } = string.Empty;
    public string Kind { get; private set; } = MakoValues.TaskKind.Once;
    /// <summary>Uma vez: o horário (UTC).</summary>
    public DateTimeOffset? At { get; private set; }
    /// <summary>Recorrente/monitor: daily | weekdays | weekly | hours.</summary>
    public string? Every { get; private set; }
    /// <summary>"HH:mm" em Brasília (daily/weekdays/weekly).</summary>
    public string? Time { get; private set; }
    /// <summary>Semanal: dias 0 (domingo) a 6, separados por vírgula.</summary>
    public string? Weekdays { get; private set; }
    /// <summary>"A cada N horas".</summary>
    public int? Hours { get; private set; }
    /// <summary>Nível do roteador (light | standard | heavy | deep) — modelo/effort da execução.</summary>
    public string Level { get; private set; } = MakoRouter.Standard;
    public bool Enabled { get; private set; } = true;
    public bool SkipNext { get; private set; }
    public DateTimeOffset? NextRunAt { get; private set; }
    public DateTimeOffset? LastRunAt { get; private set; }
    public string? LastStatus { get; private set; }
    public int RunCount { get; private set; }
    /// <summary>Tarefa pronta de onde veio (<see cref="MakoCatalog"/>).</summary>
    public string? TemplateKey { get; private set; }
    /// <summary>Monitor: assinaturas já avisadas (JSON array) — o mesmo achado não volta.</summary>
    public string? SeenJson { get; private set; }
    /// <summary>Execução em andamento (pedido do executor).</summary>
    public Guid? ActiveRequestId { get; private set; }
    /// <summary>0124: opções da tarefa (JSON <see cref="MakoTaskOptions"/>) — ex.: de quem receber os PRs para revisar.</summary>
    public string? OptionsJson { get; private set; }

    public MakoTaskOptions Options()
    {
        if (string.IsNullOrEmpty(OptionsJson)) return new MakoTaskOptions();
        try { return JsonSerializer.Deserialize<MakoTaskOptions>(OptionsJson, OptionsSerializer) ?? new MakoTaskOptions(); }
        catch (JsonException) { return new MakoTaskOptions(); }
    }

    public void SetOptions(MakoTaskOptions options, DateTimeOffset now)
    {
        var clean = options.Normalized();
        OptionsJson = clean.IsEmpty ? null : JsonSerializer.Serialize(clean, OptionsSerializer);
        UpdatedAt = now;
    }

    private static readonly JsonSerializerOptions OptionsSerializer = new(JsonSerializerDefaults.Web);
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    protected MakoTask() { }

    public MakoTask(Guid userId, string userName, string? templateKey, DateTimeOffset now)
    {
        if (userId == Guid.Empty) throw new DomainException("Pessoa inválida.");
        Id = Guid.NewGuid();
        UserId = userId;
        UserName = MakoValues.Clip(userName, 200, "o nome", required: false);
        TemplateKey = string.IsNullOrWhiteSpace(templateKey) ? null : templateKey.Trim();
        CreatedAt = UpdatedAt = now;
    }

    public bool IsRecurring => Kind != MakoValues.TaskKind.Once;

    /// <summary>"Ler e resumir os avisos": não tem relógio — roda quando há aviso para ler (<see cref="Wake"/>).</summary>
    public bool IsDigest => TemplateKey == MakoCatalog.DigestTemplate;

    /// <summary>Tem aviso para ler: roda no próximo tique dos executores (ligada e sem execução em andamento).</summary>
    public void Wake(DateTimeOffset now)
    {
        if (!Enabled || ActiveRequestId is not null) return;
        if (NextRunAt is null || NextRunAt > now) NextRunAt = now;
    }

    /// <summary>Grava título, instrução, tipo e agenda; recalcula o próximo horário.</summary>
    public void Define(string title, string instruction, string kind, MakoSchedule schedule, string? level, bool enabled, DateTimeOffset now)
    {
        Title = MakoValues.Clip(title, MaxTitleLength, "o título da tarefa");
        Instruction = MakoValues.Clip(instruction, MaxInstructionLength, "o que o Mako deve fazer");
        Kind = MakoValues.Normalize(kind, MakoValues.TaskKind.All, "Tipo de tarefa");
        Level = MakoRouter.NormalizeLevel(level);
        if (Kind == MakoValues.TaskKind.Once)
        {
            At = schedule.At is { } at ? ScheduleTime.Validate(at, now) : throw new DomainException("Informe quando a tarefa roda.");
            Every = Time = Weekdays = null;
            Hours = null;
        }
        else
        {
            At = null;
            Every = MakoValues.Normalize(schedule.Every, MakoValues.Every.All, "Repetição");
            if (Every == MakoValues.Every.Hours)
            {
                Hours = schedule.Hours is >= MinHours and <= 168 ? schedule.Hours : throw new DomainException("Informe de quantas em quantas horas (1 a 168).");
                Time = null;
                Weekdays = null;
            }
            else
            {
                Hours = null;
                Time = NormalizeTime(schedule.Time);
                Weekdays = Every == MakoValues.Every.Weekly ? NormalizeWeekdays(schedule.Weekdays) : null;
            }
        }
        Enabled = enabled;
        SkipNext = false;
        UpdatedAt = now;
        NextRunAt = Enabled && !IsDigest ? ComputeNext(now) : null;
    }

    public void SetEnabled(bool enabled, DateTimeOffset now)
    {
        Enabled = enabled;
        UpdatedAt = now;
        NextRunAt = enabled && !IsDigest ? ComputeNext(now) : null;
    }

    /// <summary>Pula a próxima execução (recorrente).</summary>
    public void Skip(DateTimeOffset now)
    {
        if (!IsRecurring) throw new DomainException("Só tarefa recorrente pula a próxima — desligue ou apague a tarefa.");
        if (NextRunAt is not { } next) throw new DomainException("A tarefa não tem próxima execução.");
        NextRunAt = ComputeNext(next.AddMinutes(1));
        UpdatedAt = now;
    }

    /// <summary>Está na hora? (ligada, sem execução em andamento, horário chegou)</summary>
    public bool IsDue(DateTimeOffset now) => Enabled && ActiveRequestId is null && NextRunAt is { } n && n <= now;

    /// <summary>Começou uma execução: anda a agenda (a próxima já fica marcada) — uma vez só desliga.</summary>
    public void Started(Guid? requestId, DateTimeOffset now)
    {
        RunCount++;
        LastRunAt = now;
        LastStatus = MakoValues.RunStatus.Running;
        ActiveRequestId = requestId;
        if (IsDigest)
            NextRunAt = null;
        else if (IsRecurring)
            NextRunAt = ComputeNext(now.AddMinutes(1));
        else
        {
            NextRunAt = null;
            Enabled = false;
        }
        UpdatedAt = now;
    }

    /// <summary>O pedido do executor desta execução (a próxima não dispara enquanto ele roda).</summary>
    public void Attach(Guid requestId) => ActiveRequestId = requestId;

    /// <summary>Lembrete (monitor sem consulta): só posta a instrução no feed.</summary>
    public void MarkReminder() => TemplateKey = MakoCatalog.ReminderTemplate;

    public void Finished(string status, DateTimeOffset now)
    {
        LastStatus = status;
        ActiveRequestId = null;
        UpdatedAt = now;
    }

    /// <summary>Monitor: o achado é novo? (guarda as últimas 500 assinaturas)</summary>
    public bool MarkSeen(string signature)
    {
        var seen = Seen();
        if (seen.Contains(signature)) return false;
        seen.Add(signature);
        if (seen.Count > 500) seen.RemoveRange(0, seen.Count - 500);
        SeenJson = JsonSerializer.Serialize(seen);
        return true;
    }

    public List<string> Seen()
    {
        if (string.IsNullOrEmpty(SeenJson)) return [];
        try { return JsonSerializer.Deserialize<List<string>>(SeenJson) ?? []; }
        catch (JsonException) { return []; }
    }

    public MakoSchedule Schedule => new() { At = At, Every = Every, Time = Time, Weekdays = Weekdays, Hours = Hours };

    /// <summary>Próximo horário a partir de <paramref name="from"/> (inclusive), em UTC; null se não houver.</summary>
    public DateTimeOffset? ComputeNext(DateTimeOffset from)
    {
        if (Kind == MakoValues.TaskKind.Once) return At;
        if (Every == MakoValues.Every.Hours)
        {
            var step = TimeSpan.FromHours(Hours ?? 1);
            var basis = LastRunAt ?? CreatedAt;
            var next = basis + step;
            if (next < from) next = from;
            return Trunc(next);
        }
        var (h, m) = ParseTime(Time ?? "08:00");
        var days = Every switch
        {
            MakoValues.Every.Weekdays => new HashSet<int> { 1, 2, 3, 4, 5 },
            MakoValues.Every.Weekly => (Weekdays ?? "1").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToHashSet(),
            _ => new HashSet<int> { 0, 1, 2, 3, 4, 5, 6 }
        };
        var local = TimeZoneInfo.ConvertTime(from, CardSituation.Brasilia);
        for (var i = 0; i <= 8; i++)
        {
            var day = local.Date.AddDays(i);
            if (!days.Contains((int)day.DayOfWeek)) continue;
            var candidate = new DateTimeOffset(day.Year, day.Month, day.Day, h, m, 0, CardSituation.Brasilia.GetUtcOffset(day));
            if (candidate >= Trunc(from)) return candidate.ToUniversalTime();
        }
        return null;
    }

    private static DateTimeOffset Trunc(DateTimeOffset t)
    {
        var u = t.ToUniversalTime();
        return new DateTimeOffset(u.Year, u.Month, u.Day, u.Hour, u.Minute, 0, TimeSpan.Zero);
    }

    public static string NormalizeTime(string? time)
    {
        var t = (time ?? string.Empty).Trim();
        if (t.Length == 0) return "08:00";
        var (h, m) = ParseTime(t);
        return $"{h:00}:{m:00}";
    }

    private static (int H, int M) ParseTime(string t)
    {
        var parts = t.Replace('h', ':').Split(':', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 1 or > 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var h)
            || h is < 0 or > 23)
            throw new DomainException($"Horário inválido: '{t}' (use HH:mm).");
        var m = 0;
        if (parts.Length == 2 && (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out m) || m is < 0 or > 59))
            throw new DomainException($"Horário inválido: '{t}' (use HH:mm).");
        return (h, m);
    }

    public static string NormalizeWeekdays(string? days)
    {
        var list = (days ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => int.TryParse(d, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 0 and <= 6
                ? n : throw new DomainException($"Dia da semana inválido: '{d}' (0 = domingo … 6 = sábado)."))
            .Distinct().Order().ToList();
        if (list.Count == 0) throw new DomainException("Escolha ao menos um dia da semana.");
        return string.Join(',', list);
    }
}

/// <summary>
/// 0124: opções de uma tarefa do Mako. <c>PrAuthors</c> vazio = PRs de todo mundo. Monitores de card (sem dono, aguardando,
/// parados, menções, SLA) aceitam filtros do DevOps: área (<c>AreaPath</c>, com as de baixo), lane e coluna do board e tags —
/// é assim que se estreita um monitor ("só a lane squad sustain") sem desligá-lo.
/// </summary>
public class MakoTaskOptions
{
    public List<Guid>? PrAuthors { get; set; }
    /// <summary>
    /// PRs para revisar: autores pelo login do GitHub — quem abre PR direto no GitHub e o PRMake ainda não sabe quem é (sem
    /// GUID). Vale junto com <see cref="PrAuthors"/>: passa o PR de qualquer um dos dois.
    /// </summary>
    public List<string>? PrAuthorLogins { get; set; }
    public string? AreaPath { get; set; }
    public string? BoardLane { get; set; }
    public string? BoardColumn { get; set; }
    public List<string>? Tags { get; set; }
    /// <summary>0133: PRs para revisar — só destes repositórios ("dono/nome" ou "nome"; vazio = os repositórios do time).</summary>
    public List<string>? Repos { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => !HasPrAuthors && AreaPath is null && BoardLane is null && BoardColumn is null
                           && (Tags is null || Tags.Count == 0) && (Repos is null || Repos.Count == 0);

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasPrAuthors => PrAuthors is { Count: > 0 } || PrAuthorLogins is { Count: > 0 };

    /// <summary>O PR de <paramref name="who"/> (pessoa do PRMake, se sabemos) / <paramref name="login"/> (GitHub) passa no filtro de autores.</summary>
    public bool AcceptsPrAuthor(Guid? who, string? login) =>
        !HasPrAuthors
        || (who is { } id && PrAuthors is { } ids && ids.Contains(id))
        || (!string.IsNullOrWhiteSpace(login) && PrAuthorLogins is { } logins && logins.Contains(login.Trim(), StringComparer.OrdinalIgnoreCase));

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasCardFilters => AreaPath is not null || BoardLane is not null || BoardColumn is not null || Tags is { Count: > 0 };

    public MakoTaskOptions Normalized()
    {
        static string? Text(string? v, int max) => string.IsNullOrWhiteSpace(v) ? null : v.Trim().Length <= max ? v.Trim() : v.Trim()[..max];
        var tags = (Tags ?? []).Select(t => Text(t, 100)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToList();
        var authors = (PrAuthors ?? []).Where(a => a != Guid.Empty).Distinct().Take(200).ToList();
        var logins = (PrAuthorLogins ?? []).Select(l => Text(l?.TrimStart('@'), 100)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Take(200).ToList();
        var repos = (Repos ?? []).Select(r => Text(r, 200)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Take(30).ToList();
        return new MakoTaskOptions
        {
            PrAuthors = authors.Count == 0 ? null : authors,
            PrAuthorLogins = logins.Count == 0 ? null : logins,
            Repos = repos.Count == 0 ? null : repos,
            AreaPath = Text(AreaPath, 400),
            BoardLane = Text(BoardLane, 200),
            BoardColumn = Text(BoardColumn, 200),
            Tags = tags.Count == 0 ? null : tags
        };
    }

    /// <summary>Os filtros em uma linha ("área X · lane squad sustain · tags a, b"), para a tela e o contexto do Mako.</summary>
    public string? Describe()
    {
        var parts = new List<string>();
        if (AreaPath is not null) parts.Add($"área {AreaPath}");
        if (BoardLane is not null) parts.Add($"lane {BoardLane}");
        if (BoardColumn is not null) parts.Add($"coluna {BoardColumn}");
        if (Tags is { Count: > 0 }) parts.Add($"tags {string.Join(", ", Tags)}");
        if (HasPrAuthors) parts.Add($"{(PrAuthors?.Count ?? 0) + (PrAuthorLogins?.Count ?? 0)} autor(es) de PR");
        if (Repos is { Count: > 0 }) parts.Add($"repositórios {string.Join(", ", Repos)}");
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }
}

/// <summary>0123: agenda de uma tarefa do Mako (entrada da API e leitura).</summary>
public class MakoSchedule
{
    public DateTimeOffset? At { get; set; }
    public string? Every { get; set; }
    public string? Time { get; set; }
    public string? Weekdays { get; set; }
    public int? Hours { get; set; }
}

/// <summary>0123: uma execução de tarefa do Mako (só inserida e fechada).</summary>
public class MakoTaskRun
{
    public const int MaxSummaryLength = 4000;

    public long Id { get; private set; }
    public Guid TaskId { get; private set; }
    public Guid UserId { get; private set; }
    public string TaskTitle { get; private set; } = string.Empty;
    public string Trigger { get; private set; } = "schedule";
    public DateTimeOffset StartedAt { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public string Status { get; private set; } = MakoValues.RunStatus.Running;
    public string? Summary { get; private set; }
    public int Findings { get; private set; }
    public Guid? RequestId { get; private set; }
    public string? Model { get; private set; }
    public decimal? CostUsd { get; private set; }

    protected MakoTaskRun() { }

    public MakoTaskRun(MakoTask task, string trigger, Guid? requestId, DateTimeOffset now)
    {
        TaskId = task.Id;
        UserId = task.UserId;
        TaskTitle = task.Title;
        Trigger = trigger is "manual" or "schedule" ? trigger : "schedule";
        RequestId = requestId;
        StartedAt = now;
    }

    public void AttachRequest(Guid requestId) => RequestId = requestId;

    public void Finish(string status, string? summary, int findings, DateTimeOffset now, string? model = null, decimal? costUsd = null)
    {
        Status = status;
        Summary = string.IsNullOrWhiteSpace(summary) ? null : summary.Trim().Length <= MaxSummaryLength ? summary.Trim() : summary.Trim()[..MaxSummaryLength];
        Findings = Math.Max(0, findings);
        FinishedAt = now;
        Model = model ?? Model;
        CostUsd = costUsd ?? CostUsd;
    }

    public bool IsOpen => FinishedAt is null;
}

/// <summary>0123: conector ligado pela pessoa (Outlook, Calendário, Contatos, Navegador) — usado pelo executor na máquina dela.</summary>
public class MakoConnector
{
    public Guid UserId { get; private set; }
    public string Key { get; private set; } = string.Empty;
    public bool Enabled { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? LastUsedAt { get; private set; }

    protected MakoConnector() { }

    public MakoConnector(Guid userId, string key, DateTimeOffset now)
    {
        if (MakoCatalog.Connector(key) is null) throw new DomainException($"Conector desconhecido: '{key}'.");
        UserId = userId;
        Key = key;
        UpdatedAt = now;
    }

    public void SetEnabled(bool enabled, DateTimeOffset now) { Enabled = enabled; UpdatedAt = now; }
    public void Used(DateTimeOffset now) => LastUsedAt = now;

    /// <summary>0126: estado do conector (Calendário: a última foto da agenda e os avisos dados — <see cref="MakoAgendaState"/>).</summary>
    public string? StateJson { get; private set; }

    public MakoAgendaState Agenda() => MakoAgenda.Read(StateJson);

    public void SetAgenda(MakoAgendaState state, DateTimeOffset now)
    {
        StateJson = MakoAgenda.Write(state);
        LastUsedAt = now;
    }
}

/// <summary>
/// 0123: permissões de um dispositivo da pessoa — o navegador/celular (Permissions API) ou a máquina do executor (Calendário,
/// Contatos, automação do Outlook, pastas). Uma linha por dispositivo; as permissões num JSON <c>{ chave: { state, changedAt } }</c>.
/// </summary>
public class MakoDevicePermission
{
    public const int MaxDeviceLength = 100;

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public string Device { get; private set; } = string.Empty;
    public string Scope { get; private set; } = MakoValues.PermissionScope.Browser;
    public string Label { get; private set; } = string.Empty;
    public string PermissionsJson { get; private set; } = "{}";
    public DateTimeOffset SeenAt { get; private set; }

    protected MakoDevicePermission() { }

    public MakoDevicePermission(Guid userId, string device, string scope, DateTimeOffset now)
    {
        Id = Guid.NewGuid();
        UserId = userId;
        Device = MakoValues.Clip(device, MaxDeviceLength, "o dispositivo");
        Scope = MakoValues.Normalize(scope, MakoValues.PermissionScope.All, "Tipo de dispositivo");
        SeenAt = now;
    }

    public Dictionary<string, MakoPermissionState> Permissions()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, MakoPermissionState>>(PermissionsJson, Json) ?? []; }
        catch (JsonException) { return []; }
    }

    /// <summary>Grava o estado de cada permissão informada (desconhecida do catálogo do escopo → erro); muda a data só do que mudou.</summary>
    public void Report(string? label, IEnumerable<(string Key, string State)> states, DateTimeOffset now)
    {
        if (!string.IsNullOrWhiteSpace(label)) Label = MakoValues.Clip(label, 200, "o nome do dispositivo");
        var current = Permissions();
        foreach (var (key, state) in states)
        {
            var k = (key ?? string.Empty).Trim().ToLowerInvariant();
            if (MakoCatalog.Permission(k) is not { } def || def.Scope != Scope)
                throw new DomainException($"Permissão desconhecida para {Scope}: '{key}'.");
            var s = MakoValues.Normalize(state, MakoValues.PermissionState.All, "Estado da permissão");
            if (current.TryGetValue(k, out var old) && old.State == s) continue;
            current[k] = new MakoPermissionState { State = s, ChangedAt = now };
        }
        PermissionsJson = JsonSerializer.Serialize(current, Json);
        SeenAt = now;
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}

public class MakoPermissionState
{
    public string State { get; set; } = MakoValues.PermissionState.Prompt;
    public DateTimeOffset ChangedAt { get; set; }
}
