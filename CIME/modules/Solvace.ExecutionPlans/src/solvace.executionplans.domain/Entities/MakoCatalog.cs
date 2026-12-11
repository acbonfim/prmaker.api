using System.Text.RegularExpressions;

namespace solvace.executionplans.domain.Entities;

/// <summary>
/// 0123: roteador de modelo/effort do Mako — regras sobre o pedido, sem IA (item 8: cada pedido abre uma sessão nova no
/// modelo certo). Os modelos/efforts de cada nível vêm da "Skills Configurations" (<c>MakoModel*</c>/<c>MakoEffort*</c>);
/// aqui só o nível e os padrões.
/// </summary>
public static partial class MakoRouter
{
    /// <summary>Conversa simples, lembrete, pergunta curta.</summary>
    public const string Light = "light";
    /// <summary>Ação no PRMake, consulta à Base/ER, anexos, pergunta média.</summary>
    public const string Standard = "standard";
    /// <summary>Relatório, análise, investigação, planejamento, texto longo.</summary>
    public const string Heavy = "heavy";
    /// <summary>"A fundo" pedido pela pessoa.</summary>
    public const string Deep = "deep";

    public static readonly IReadOnlyList<string> Levels = [Light, Standard, Heavy, Deep];

    public static string NormalizeLevel(string? level) => MakoValues.Normalize(level, Levels, "Nível", Standard);

    /// <summary>Peso do nível (light &lt; standard &lt; heavy &lt; deep).</summary>
    public static int Rank(string? level) => level switch { Light => 0, Heavy => 2, Deep => 3, _ => 1 };

    /// <summary>Modelo e effort padrão de cada nível (sem configuração).</summary>
    public static (string Model, string Effort) Defaults(string level) => level switch
    {
        Light => ("haiku", "low"),
        Heavy => ("sonnet", "medium"),
        Deep => ("opus", "high"),
        _ => ("sonnet", "low")
    };

    /// <summary>
    /// Nível do pedido: "a fundo" → deep; texto longo ou palavra de análise → heavy; anexo, áudio, verbo de ação ou
    /// pergunta média → standard; o resto (curto, sem ação) → light.
    /// </summary>
    public static string Route(string? text, bool deep, bool hasFiles = false, bool voice = false)
    {
        if (deep) return Deep;
        var t = (text ?? string.Empty).Trim();
        // 0129: a resposta da outra IA colada (Importar memória) é longa mas simples de ler — não sobe para o nível pesado.
        if (MakoMemoryImport.LooksLikeSnapshot(t)) return Standard;
        if (t.Length > 1200 || HeavyWords().IsMatch(t)) return Heavy;
        if (hasFiles || voice || ActionWords().IsMatch(t) || t.Length > 140) return Standard;
        return Light;
    }

    [GeneratedRegex(@"\b(relat[oó]rio|analis[ea]r?|an[aá]lise|investig\w*|planej\w*|plano de|compar[ea]\w*|estrat[eé]gia|a fundo|detalhad\w*|todos os cards|semana inteira|m[eê]s)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HeavyWords();

    [GeneratedRegex(@"\b(cri[ae]r?|abr[ae]|abrir|agend\w*|lembr\w*|mov[ae]r?|mude|mudar|coment\w*|lan[cç]\w*|atualiz\w*|apag\w*|cancel\w*|execut\w*|envi\w*|mand[ae]r?|monitor\w*|pr\b|pull request|item|card|épico|epico|base solvace|engenharia reversa|regra|sla|quais|liste|listar|busque|procure|verifique|confira)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ActionWords();
}

/// <summary>0123: tarefa pronta do catálogo (aba Sugestões) — mostra o que o Mako faz; um clique vira tarefa.</summary>
public sealed record MakoTemplate(
    string Key,
    string Icon,
    string Title,
    string Description,
    string Kind,
    string Every,
    string? Time,
    int? Hours,
    string Level,
    IReadOnlyList<string> Roles,
    string Instruction);

/// <summary>0123: conector do Mako (usado pelo executor na máquina da pessoa).</summary>
public sealed record MakoConnectorDef(string Key, string Name, string Icon, string Description, IReadOnlyList<string> Needs);

/// <summary>0123: permissão de dispositivo que o Mako pede e registra.</summary>
public sealed record MakoPermissionDef(string Key, string Name, string Icon, string Scope, string Description);

/// <summary>
/// 0123: catálogos fixos do Mako (no código, como as Ações inteligentes). Papéis em <see cref="MakoTemplate.Roles"/> são os
/// recomendados ("dev" = user/support, "gestao" = gestor/management/admin) — qualquer pessoa ativa qualquer tarefa.
/// </summary>
public static class MakoCatalog
{
    public const string Dev = "dev";
    public const string Management = "gestao";

    /// <summary>Monitor que só lembra (sem IA, sem consulta): posta a instrução no feed.</summary>
    public const string ReminderTemplate = "lembrete";
    public const string UnassignedTemplate = "cards-sem-dono";
    public const string WaitingTemplate = "waiting-respondido";
    public const string StaleTemplate = "meus-parados";
    public const string MentionsTemplate = "mencoes";
    public const string SlaTemplate = "sla-risco";
    public const string MorningTemplate = "resumo-manha";
    public const string LearnTemplate = "aprender-dia";
    public const string HoursTemplate = "lancar-horas";
    public const string EpicsTemplate = "epicos-semana";
    /// <summary>Sub-tarefas dos meus itens paradas esperando algo (chamado, merge, QA, cliente) — "você está travado aguardando…".</summary>
    public const string WaitsTemplate = "esperas";
    /// <summary>Agenda do dia pelo calendário: o Mako agenda um aviso antes de cada reunião (a daily com o resumo de ontem e hoje).</summary>
    public const string AgendaTemplate = "agenda-do-dia";
    /// <summary>Ideias do próprio Mako (não fica preso ao catálogo): pela memória, uso e perfil, até 3 sugestões "Posso…" por dia.</summary>
    public const string IdeasTemplate = "ideias";
    /// <summary>PRs do time esperando revisão (0133: pelo GitHub, inclusive os de fora do PRMake) — no feed com diff, revisão com IA, aprovar, mesclar e auto-merge.</summary>
    public const string PrReviewTemplate = "prs-para-revisar";
    /// <summary>
    /// Lê cada aviso de card/PR (descrição, discussion, campos) no executor da pessoa e escreve no aviso um resumo em português do
    /// que estão pedindo ou questionando e o que ela faz. Sem relógio: acorda quando chega aviso para ler.
    /// </summary>
    public const string DigestTemplate = "ler-avisos";
    /// <summary>Avisos lidos por execução (o resto fica para a próxima).</summary>
    public const int DigestBatch = 8;

    /// <summary>Monitores "em tempo real": rodam a cada tique da tela (no máximo a cada <see cref="RealtimeInterval"/>), uma consulta só.</summary>
    public static readonly TimeSpan RealtimeInterval = TimeSpan.FromMinutes(2);

    /// <summary>0133: com o vigia do relay (PR mudou), o monitor de PRs roda de novo depois de no mínimo isto.</summary>
    public static readonly TimeSpan WatchMinInterval = TimeSpan.FromSeconds(30);

    /// <summary>0133: cards mudaram no DevOps — os monitores de acontecimento de card rodam de novo depois de no mínimo isto.</summary>
    public static readonly TimeSpan CardWatchInterval = TimeSpan.FromMinutes(5);

    /// <summary>0133: monitores que respondem a card mexido (menção, resposta no Waiting, card novo sem dono).</summary>
    public static bool IsCardEventMonitor(string? templateKey) => templateKey is MentionsTemplate or WaitingTemplate or UnassignedTemplate;

    /// <summary>PR aberto há mais que isto sem revisão sobe para urgente.</summary>
    public static readonly TimeSpan PrReviewUrgentAfter = TimeSpan.FromHours(24);

    /// <summary>Estados que encerram o card (não entram nos monitores).</summary>
    public static readonly IReadOnlyList<string> ClosedStates = ["Closed", "Done", "Removed", "Resolved", "Cancelled", "Canceled"];

    /// <summary>Dias no mesmo estado para o card contar como parado.</summary>
    public const int StaleDays = 7;

    /// <summary>Menção mais antiga que isto não vira aviso (o fim de semana inteiro cabe: a tela pode ficar fechada).</summary>
    public const int MentionDays = 4;

    /// <summary>Card de retorno (voltou do cliente/QA para o time): avisa a volta, não o SLA da abertura — se voltou há até estes dias.</summary>
    public const int ReturnDays = 7;

    /// <summary>Tags que marcam o card como retorno.</summary>
    public static readonly IReadOnlyList<string> ReturnTags = ["RETURN", "RETORNO"];

    public static bool IsReturn(IEnumerable<string>? tags) =>
        (tags ?? []).Any(t => ReturnTags.Contains(t.Trim(), StringComparer.OrdinalIgnoreCase));

    public static readonly IReadOnlyList<MakoTemplate> Templates =
    [
        new(DigestTemplate, "auto_awesome", "Ler e resumir os avisos",
            "Quando chega um aviso de card ou PR (menção, card novo, resposta, retorno, SLA), o Mako lê tudo — descrição, conversa e campos — " +
            "e escreve no aviso, em português, o que estão pedindo ou questionando e o que você faz. Roda na sua máquina, com o modelo mais leve.",
            MakoValues.TaskKind.Recurring, MakoValues.Every.Hours, null, 1, MakoRouter.Light, [Dev, Management],
            "Leia os avisos do bloco \"Avisos para ler\" do contexto e grave o resumo de cada um com prmake_mako_feed action=digest " +
            "(siga references/ler-avisos.md da skill). Não responda na conversa."),
        new(UnassignedTemplate, "person_search", "Novos cards sem dono",
            "Avisa quando chegam bugs e histórias sem responsável nos últimos 3 dias — antes que alguém perca o prazo.",
            MakoValues.TaskKind.Monitor, MakoValues.Every.Hours, null, 2, MakoRouter.Light, [Management, Dev],
            "Monitorar cards novos (bugs e histórias) sem responsável."),
        new(WaitingTemplate, "mark_chat_unread", "Respostas em \"Waiting for more information\"",
            "Avisa quando alguém mexe num card seu que estava esperando informação — a resposta chegou, é a sua vez — e lembra dos que seguem esperando o cliente, desde quando.",
            MakoValues.TaskKind.Monitor, MakoValues.Every.Hours, null, 1, MakoRouter.Light, [Dev, Management],
            "Monitorar respostas nos meus cards em Waiting for more information."),
        new(WaitsTemplate, "pending_actions", "Onde você está travado",
            "Avisa o que está parado esperando algo — chamado aberto, merge, validação em QA, retorno de alguém — e desde quando. Volta para a frente enquanto não andar.",
            MakoValues.TaskKind.Monitor, MakoValues.Every.Hours, null, 2, MakoRouter.Light, [Dev, Management],
            "Monitorar as sub-tarefas dos meus itens que estão aguardando algo."),
        new(AgendaTemplate, "event_upcoming", "Preparar minhas reuniões",
            "Toda manhã o Mako lê o seu calendário e agenda um aviso 1 h antes de cada reunião — na daily, com o resumo do que você fez ontem e do que está fazendo hoje. Precisa do conector Calendário.",
            MakoValues.TaskKind.Recurring, MakoValues.Every.Weekdays, "07:45", null, MakoRouter.Light, [Dev, Management],
            "Prepare as minhas reuniões de hoje. Se o conector Calendário nao estiver ligado (prmake_mako_connectors), publique UM item no feed " +
            "(kind suggestion, signature 'agenda:sem-calendario') sugerindo ligar o Calendário e pare. Com ele ligado, confira a permissao " +
            "(`bash ~/.claude/skills/mako/scripts/agenda.sh check` → prmake_mako_permissions report calendar) e leia os compromissos de hoje com " +
            "`bash ~/.claude/skills/mako/scripts/agenda.sh 1` (expande os recorrentes; ignore os 'Cancelado:'). Para cada reuniao: publique no feed (prmake_mako_feed post, kind reminder, signature 'reuniao:<data>:<titulo>', " +
            "widget {\"type\":\"countdown\",\"at\":\"<inicio ISO>\",\"title\":\"<titulo>\",\"subtitle\":\"<local/link>\"}) e crie UMA tarefa " +
            "de uma vez (prmake_mako_tasks create, kind once, level light, at = 1 h antes) com a instrucao de avisar que falta 1 h. Para a daily/standup, " +
            "a instrucao da tarefa e: 'Falta 1h para a daily (<hora>). Monte o resumo do que fiz ontem (itens de trabalho, cards, PRs, Timeline) e do que " +
            "estou fazendo hoje, e publique no feed com prioridade alta e o widget countdown'. Nao crie tarefa para reuniao que ja passou."),
        new(IdeasTemplate, "lightbulb", "Ideias para você",
            "Todo dia útil o Mako olha o que você faz, o que você curtiu e dispensou e o seu perfil, e propõe até 3 coisas que ele pode fazer por você.",
            MakoValues.TaskKind.Recurring, MakoValues.Every.Weekdays, "09:30", null, MakoRouter.Light, [Dev, Management],
            "Tenha ideias para a pessoa: pelo perfil, pelas memorias, pelo uso recente (prmake_mako_* e o contexto) e pelo que ela aceitou/curtiu " +
            "ou dispensou (bloco 'Reacoes' do contexto), proponha ATE 3 coisas concretas que VOCE pode fazer por ela no PRMake — cada uma como " +
            "prmake_mako_feed post kind suggestion, title 'Posso …' (uma linha), body com o porque em 1-2 frases, icon (Material icon), actionText " +
            "(o pedido que voce executa se ela clicar em 'Vamos la!') e signature 'ideia:<assunto>'. Nada repetido do que ela dispensou; nada que " +
            "ja exista como tarefa ativa. Sem ideia boa, nao publique nada."),
        new(StaleTemplate, "hourglass_bottom", "Meus cards parados",
            $"Todo dia de manhã, os seus cards abertos que estão no mesmo estado há {StaleDays} dias ou mais.",
            MakoValues.TaskKind.Monitor, MakoValues.Every.Weekdays, "09:00", null, MakoRouter.Light, [Dev, Management],
            $"Monitorar meus cards abertos parados no mesmo estado há {StaleDays} dias ou mais."),
        new(MentionsTemplate, "alternate_email", "Menções a você nos cards",
            "Avisa quando alguém te menciona (@) na discussion de um card — uma vez por menção, com quem chamou e o trecho.",
            MakoValues.TaskKind.Monitor, MakoValues.Every.Hours, null, 1, MakoRouter.Light, [Dev, Management],
            "Monitorar menções a mim nos comentários dos cards."),
        new(SlaTemplate, "timer", "SLA em risco",
            "Confere o SLA dos seus bugs abertos e avisa os que entraram em atenção ou estão graves. Bug de retorno (tag RETURN) aparece como card de retorno, quando volta.",
            MakoValues.TaskKind.Monitor, MakoValues.Every.Hours, null, 4, MakoRouter.Light, [Dev, Management],
            "Monitorar o SLA dos meus bugs abertos (atenção e grave)."),
        new(PrReviewTemplate, "rate_review", "PRs para revisar",
            "Em tempo real (cerca de 1 min), os PRs do time que esperam revisão — inclusive os abertos direto no GitHub — com o diff, revisão com IA, " +
            "aprovar, mesclar e auto-merge sem sair do PRMake. Escolha de quem e de quais repositórios; vale também para o ícone de PRs da barra do topo.",
            MakoValues.TaskKind.Monitor, MakoValues.Every.Hours, null, 1, MakoRouter.Light, [Dev],
            "Monitorar os PRs do time que esperam revisão (inclusive os abertos direto no GitHub)."),
        new(MorningTemplate, "wb_sunny", "Resumo da manhã",
            "Nos dias úteis, um resumo do seu dia: cards atribuídos, o que mudou desde ontem, compromissos (se o calendário estiver ligado) e as 3 prioridades.",
            MakoValues.TaskKind.Recurring, MakoValues.Every.Weekdays, "08:30", null, MakoRouter.Standard, [Dev, Management],
            "Monte o meu resumo da manhã e publique no feed (prmake_mako_feed_post, kind insight): os cards atribuídos a mim que mudaram " +
            "desde ontem (prmake_devops_query com assignedTo @me), o que está parado ou com SLA em risco, meus compromissos de hoje " +
            "(só se o conector Calendário estiver ligado) e as 3 prioridades do dia, em poucas linhas."),
        new(LearnTemplate, "psychology", "Aprender com o meu dia",
            "No fim do dia, o Mako olha o que você fez no PRMake (telas, ações, cards) e guarda o que aprendeu na Memória.",
            MakoValues.TaskKind.Recurring, MakoValues.Every.Weekdays, "18:30", null, MakoRouter.Light, [Dev, Management],
            "Aprenda com o meu dia: leia o uso de hoje no contexto (bloco 'Uso de hoje') e as memórias que já existem; grave no máximo 5 " +
            "memórias novas de uma frase (prmake_mako_memory save) sobre rotina, responsabilidades e preferências — sem repetir as que já existem. " +
            "Não publique nada no feed se não aprendeu nada novo."),
        new(HoursTemplate, "schedule", "Lembrete de lançar horas",
            "Nos dias úteis, às 17:30, lembra de lançar as horas dos cards em que você trabalhou (sem IA).",
            MakoValues.TaskKind.Monitor, MakoValues.Every.Weekdays, "17:30", null, MakoRouter.Light, [Dev],
            "Lançar as horas dos cards em que trabalhei hoje."),
        new(EpicsTemplate, "dashboard", "Semana dos meus épicos",
            "Toda segunda, o que avançou e o que travou nos épicos da Mesa de gestão que você acompanha.",
            MakoValues.TaskKind.Recurring, MakoValues.Every.Weekly, "08:00", null, MakoRouter.Standard, [Management],
            "Resuma a semana dos meus épicos da Mesa de gestão (prmake_epics mine, prmake_epic_monitor): o que avançou, o que travou e quem " +
            "precisa agir. Publique no feed (prmake_mako_feed_post, kind insight)."),
    ];

    public static MakoTemplate? Template(string? key) =>
        Templates.FirstOrDefault(t => string.Equals(t.Key, key?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Tarefas que já nascem ligadas no primeiro acesso, pelo perfil (o Mako começa útil e adaptado): monitores sem IA e as ideias
    /// do dia (Haiku). Quem revisa PR (support/admin) ganha os PRs para revisar.
    /// </summary>
    public static IReadOnlyList<string> DefaultTemplates(IEnumerable<string> roles)
    {
        var list = roles.ToList();
        var keys = ProfileOf(list) == Management
            ? new List<string> { UnassignedTemplate, WaitsTemplate, IdeasTemplate, DigestTemplate }
            : new List<string> { WaitingTemplate, WaitsTemplate, MentionsTemplate, IdeasTemplate, DigestTemplate };
        if (list.Any(r => r is "admin" or "support")) keys.Insert(0, PrReviewTemplate);
        return keys;
    }

    /// <summary>Monitor que roda no servidor (sem IA)? Os recorrentes do catálogo vão ao executor.</summary>
    public static bool IsServerMonitor(string? templateKey) =>
        templateKey is ReminderTemplate or UnassignedTemplate or WaitingTemplate or StaleTemplate or MentionsTemplate or SlaTemplate or HoursTemplate
            or PrReviewTemplate or WaitsTemplate;

    /// <summary>Avisos deste monitor que o Mako lê e resume (card ou PR com conversa); lembretes e esperas internas não.</summary>
    public static bool Digestible(string? templateKey) =>
        templateKey is UnassignedTemplate or WaitingTemplate or StaleTemplate or MentionsTemplate or SlaTemplate or PrReviewTemplate;

    /// <summary>Roda a cada tique da tela (não pela agenda).</summary>
    public static bool IsRealtimeMonitor(string? templateKey) => templateKey is PrReviewTemplate;

    /// <summary>
    /// Sumir da consulta = deixou de valer (o item é resolvido e desce): card que ganhou dono, card que andou, SLA que saiu do
    /// risco, PR revisado/mesclado. Menções e respostas ficam (somem da consulta só pela janela de dias).
    /// </summary>
    public static bool ResolvesWhenGone(string? templateKey) =>
        templateKey is UnassignedTemplate or StaleTemplate or SlaTemplate or PrReviewTemplate or WaitingTemplate or WaitsTemplate;

    public static readonly IReadOnlyList<MakoConnectorDef> Connectors =
    [
        new("outlook", "E-mail (Outlook/Exchange)", "mail", "Lê e resume os seus e-mails quando você pede (ex.: \"o que o release manager mandou hoje?\"). No Mac pelo app Mail com a conta da empresa (Ajustes → Contas de Internet → Microsoft Exchange); no Windows pelo Outlook. O Outlook na Web não dá para ler.", ["outlook"]),
        new("calendar", "Calendário", "event", "Lê a agenda do computador e avisa na hora quando algo muda (reunião nova, cancelada ou remarcada) e 1 h antes de cada reunião — entra também no resumo da manhã.", ["calendar"]),
        new("contacts", "Contatos", "contacts", "Acha o e-mail ou o telefone de alguém nos contatos do computador.", ["contacts"]),
        new("browser", "Navegador", "travel_explore", "Busca e lê páginas na web pelo Chrome da máquina, sem janela, quando a resposta precisa de algo de fora.", ["browser"]),
    ];

    public static MakoConnectorDef? Connector(string? key) =>
        Connectors.FirstOrDefault(c => string.Equals(c.Key, key?.Trim(), StringComparison.OrdinalIgnoreCase));

    public static readonly IReadOnlyList<MakoPermissionDef> Permissions =
    [
        new("microphone", "Microfone", "mic", MakoValues.PermissionScope.Browser, "Mandar áudio para o Mako (e para o especialista)."),
        new("camera", "Câmera", "photo_camera", MakoValues.PermissionScope.Browser, "Tirar foto de um erro ou de um papel e mandar na conversa."),
        new("notifications", "Notificações", "notifications", MakoValues.PermissionScope.Browser, "Avisar quando o Mako tiver novidade, mesmo com o PRMake em outra aba."),
        new("clipboard-read", "Área de transferência", "content_paste", MakoValues.PermissionScope.Browser, "Colar textos e imagens direto na conversa."),
        new("files", "Arquivos", "attach_file", MakoValues.PermissionScope.Browser, "Escolher e arrastar arquivos para a conversa."),
        new("geolocation", "Localização", "location_on", MakoValues.PermissionScope.Browser, "Ajustar lembretes ao lugar onde você está (opcional)."),
        new("calendar", "Calendário (máquina)", "event", MakoValues.PermissionScope.Machine, "O executor ler o calendário do computador (conector Calendário)."),
        new("contacts", "Contatos (máquina)", "contacts", MakoValues.PermissionScope.Machine, "O executor ler os contatos do computador (conector Contatos)."),
        new("outlook", "E-mail (máquina)", "mail", MakoValues.PermissionScope.Machine, "O executor ler os e-mails desta máquina — app Mail no Mac, Outlook no Windows (conector E-mail)."),
        new("files-machine", "Pastas de arquivos (máquina)", "folder", MakoValues.PermissionScope.Machine, "O executor ler arquivos que você indicar (Documentos, Downloads)."),
        new("browser", "Chrome (máquina)", "travel_explore", MakoValues.PermissionScope.Machine, "O executor abrir o Chrome sem janela para buscar na web (conector Navegador)."),
    ];

    public static MakoPermissionDef? Permission(string? key) =>
        Permissions.FirstOrDefault(p => string.Equals(p.Key, key?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Papel recomendado da pessoa ("dev" ou "gestao") pelos papéis do token.</summary>
    public static string ProfileOf(IEnumerable<string> roles)
    {
        var set = roles.Select(r => r.ToLowerInvariant()).ToHashSet();
        var dev = set.Contains("user") || set.Contains("support");
        var management = set.Contains("gestor") || set.Contains("management") || set.Contains("admin");
        return management && !dev ? Management : Dev;
    }

    // ── WIQL dos monitores (servidor, com a integração do DevOps da pessoa) ──────────────────────────

    private static string Closed => string.Join(", ", ClosedStates.Select(s => $"'{s}'"));

    /// <summary>
    /// WIQL do monitor com os filtros da tarefa (área, lane, coluna, tags) antes do ORDER BY — o mesmo monitor, estreitado.
    /// </summary>
    public static string? MonitorWiql(string templateKey, MakoTaskOptions? options)
    {
        var wiql = MonitorWiql(templateKey);
        if (wiql is null || options is null || !options.HasCardFilters) return wiql;
        static string Q(string v) => "'" + v.Replace("'", "''") + "'";
        var filters = new List<string>();
        if (options.AreaPath is { } area) filters.Add($"[System.AreaPath] UNDER {Q(area)}");
        if (options.BoardLane is { } lane) filters.Add($"[System.BoardLane] = {Q(lane)}");
        if (options.BoardColumn is { } column) filters.Add($"[System.BoardColumn] = {Q(column)}");
        foreach (var tag in options.Tags ?? []) filters.Add($"[System.Tags] CONTAINS {Q(tag)}");
        var at = wiql.IndexOf(" ORDER BY ", StringComparison.Ordinal);
        var extra = " AND " + string.Join(" AND ", filters);
        return at < 0 ? wiql + extra : wiql[..at] + extra + wiql[at..];
    }

    public static string? MonitorWiql(string templateKey) => templateKey switch
    {
        UnassignedTemplate =>
            "SELECT [System.Id] FROM WorkItems WHERE [System.TeamProject] = @project AND [System.AssignedTo] = '' " +
            "AND [System.WorkItemType] IN ('Bug', 'User Story') " +
            $"AND [System.State] NOT IN ({Closed}) AND [System.CreatedDate] >= @today - 3 ORDER BY [System.CreatedDate] DESC",
        WaitingTemplate =>
            "SELECT [System.Id] FROM WorkItems WHERE [System.TeamProject] = @project AND [System.AssignedTo] = @me " +
            "AND [System.State] CONTAINS 'Waiting' ORDER BY [System.ChangedDate] DESC",
        StaleTemplate =>
            "SELECT [System.Id] FROM WorkItems WHERE [System.TeamProject] = @project AND [System.AssignedTo] = @me " +
            $"AND [System.State] NOT IN ({Closed}) AND [Microsoft.VSTS.Common.StateChangeDate] <= @today - {StaleDays} " +
            "ORDER BY [Microsoft.VSTS.Common.StateChangeDate] ASC",
        MentionsTemplate =>
            $"SELECT [System.Id] FROM WorkItems WHERE [System.Id] IN (@RecentMentions) AND [System.ChangedDate] >= @today - {MentionDays} " +
            "ORDER BY [System.ChangedDate] DESC",
        SlaTemplate =>
            "SELECT [System.Id] FROM WorkItems WHERE [System.TeamProject] = @project AND [System.AssignedTo] = @me " +
            $"AND [System.WorkItemType] = 'Bug' AND [System.State] NOT IN ({Closed}) ORDER BY [System.CreatedDate] ASC",
        _ => null
    };

    public static readonly IReadOnlyList<string> MonitorFields =
    [
        "System.Id", "System.WorkItemType", "System.Title", "System.State", "System.AssignedTo", "System.ChangedDate",
        "System.ChangedBy", "System.CreatedDate", "Microsoft.VSTS.Common.StateChangeDate", "System.Tags"
    ];
}
