using System.ComponentModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using solvace.governance.application;
using solvace.governance.application.Contracts;
using solvace.governance.domain;
using solvace.governance.domain.Entities;
using solvace.governance.domain.Skills;
using solvace.prform.Controllers;
using solvace.prform.Governance;
using solvace.prform.Skills;

namespace solvace.prform.Execution;

/// <summary>
/// 0112: o Especialista do PRMake pelo MCP — lê as skills (versão vigente, texto por seção, ajustes), as ações inteligentes e
/// as ferramentas, e grava ajustes sem deploy (skill, prompt, ferramenta, tipo de sub-tarefa). Ler: qualquer pessoa. Gravar:
/// só quem tem o papel admin (com o token do especialista, quem pediu). Mesmo caminho da tela (revisões + trilha).
/// </summary>
[McpServerToolType]
public class GovernanceConfigMcpTools(
    SkillsService published,
    SkillsGovernanceService skillChanges,
    SmartActionsService actions,
    IGovernanceFlowsApplication flows,
    IHttpContextAccessor http)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // ── leitura ─────────────────────────────────────────────────────────────────────────────

    [McpServerTool(Name = "prmake_gov_skills", ReadOnly = true)]
    [Description("0112: skills publicadas pelo PRMake na versao vigente (deploy + ajustes da governanca): nome, descricao, versao, versao do " +
                 "deploy, quantos ajustes e os arquivos .md de cada uma.")]
    public async Task<string> Skills(CancellationToken ct = default)
    {
        var sb = new StringBuilder();
        foreach (var s in await published.StatesAsync(ct))
        {
            sb.AppendLine($"- **{s.Info.Name}** v{s.Info.Version}" + (s.Overrides > 0
                ? $" (deploy {s.BaseVersion} + {s.Overrides} ajuste(s), ultimo {s.ChangedAt:dd/MM HH:mm} por {s.ChangedBy}" +
                  (s.Missing.Count > 0 ? $", {s.Missing.Count} com secao que nao existe mais" : string.Empty) + ")"
                : " (como no deploy)"));
            sb.AppendLine($"  {Cut(s.Info.Description, 260)}");
            sb.AppendLine($"  arquivos: {string.Join(", ", published.MarkdownFiles(s.Info.Name))}");
        }
        return sb.ToString();
    }

    [McpServerTool(Name = "prmake_gov_skill", ReadOnly = true)]
    [Description("0112: uma skill — sem heading: o indice das secoes do arquivo (titulos, linha, tamanho) e os ajustes ativos; com heading: o " +
                 "texto VIGENTE da secao (e o do deploy, se mudou). file = SKILL.md (padrao) ou references/<arquivo>.md. full=true devolve o " +
                 "arquivo vigente inteiro (pode ser grande).")]
    public async Task<string> Skill(string skill, string? file = null, string? heading = null, bool full = false, CancellationToken ct = default)
    {
        var view = await published.FileAsync(skill.Trim(), file, ct)
                   ?? throw new McpException($"Skill '{skill}' ou arquivo '{file ?? "SKILL.md"}' nao encontrado (prmake_gov_skills lista as skills e arquivos).");
        var sb = new StringBuilder();
        if (full) return view.Effective;
        if (!string.IsNullOrWhiteSpace(heading))
        {
            var section = SkillMarkdown.Find(view.Effective, heading)
                          ?? throw new McpException($"Secao \"{heading}\" nao existe em {view.Skill} › {view.File}. Titulos: " +
                                                    string.Join(" | ", view.Sections.Select(x => x.Heading).Take(80)));
            sb.AppendLine($"# {view.Skill} › {view.File} › {section.Heading} (linha {section.Line})");
            sb.AppendLine(SkillMarkdown.Body(view.Effective, section));
            var baseSection = SkillMarkdown.Find(view.Base, section.Heading);
            var baseBody = baseSection is null ? null : SkillMarkdown.Body(view.Base, baseSection);
            if (baseBody is not null && baseBody != SkillMarkdown.Body(view.Effective, section))
                sb.AppendLine().AppendLine("## Como esta no deploy (antes dos ajustes)").AppendLine(baseBody);
            return sb.ToString();
        }
        sb.AppendLine($"# {view.Skill} › {view.File} — secoes do texto vigente");
        foreach (var s in view.Sections)
            sb.AppendLine($"{new string(' ', (s.Level - 1) * 2)}- {s.Heading} (linha {s.Line}, {s.End - s.BodyStart} caracteres)");
        AppendOverrides(sb, view.Overrides, view.Missing);
        return sb.ToString();
    }

    [McpServerTool(Name = "prmake_gov_skill_preview", ReadOnly = true)]
    [Description("0112: PREVIA de um ajuste de skill sem gravar — o texto da secao antes e depois. mode: replace (substitui o corpo da secao), " +
                 "append (acrescenta no fim da secao) ou add (orientacao nova '## heading' no fim do arquivo, pode valer para varias skills). " +
                 "Mostre a previa a pessoa antes de gravar.")]
    public async Task<string> Preview(string[] skills, string heading, string mode, string text, string? file = null, CancellationToken ct = default)
    {
        try
        {
            var result = await GovernanceSkillsController.PreviewAsync(published, new SkillOverrideInput
            {
                Skills = skills.ToList(), File = file, Heading = heading, Mode = mode, Text = text
            }, ct);
            return JsonSerializer.Serialize(result, Json);
        }
        catch (DomainException e)
        {
            throw new McpException(e.Message, e);
        }
    }

    [McpServerTool(Name = "prmake_gov_actions", ReadOnly = true)]
    [Description("0112: acoes inteligentes do PRMake (o que gera texto com IA ou pelas skills: PR, RCA, resumos, situacao, discussion, " +
                 "handover, especialistas, Pergunte...) e os pontos que configuram cada uma. Sem key: o catalogo com o estado (personalizado ou " +
                 "padrao); com key: os textos vigentes e os padroes de cada ponto.")]
    public async Task<string> Actions(string? key = null, CancellationToken ct = default)
    {
        object? result = string.IsNullOrWhiteSpace(key) ? await actions.ListAsync(ct) : await actions.GetAsync(key.Trim(), ct);
        if (result is null) throw new McpException($"Acao '{key}' nao existe (sem key, a lista).");
        return JsonSerializer.Serialize(result, Json);
    }

    [McpServerTool(Name = "prmake_gov_tools", ReadOnly = true)]
    [Description("0112: ferramentas do especialista (modelos de item de trabalho, inclusive as desligadas) e tipos de sub-tarefa. Sem key: a " +
                 "lista; com key: o JSON completo da ferramenta (ou do tipo de sub-tarefa, com kind=true).")]
    public async Task<string> Tools(string? key = null, bool kind = false, CancellationToken ct = default)
    {
        var all = JsonSerializer.SerializeToNode(await actions.ToolsAsync(ct))!.AsObject();
        if (string.IsNullOrWhiteSpace(key))
        {
            var sb = new StringBuilder("## Ferramentas\n");
            foreach (var t in all["templates"]!.AsArray().OfType<JsonObject>())
                sb.AppendLine($"- `{t["key"]}` {t["title"]}{((bool?)t["disabled"] == true ? " (DESLIGADA)" : "")} — {Cut(t["description"]?.ToString(), 160)}");
            sb.AppendLine("\n## Tipos de sub-tarefa");
            foreach (var k in all["kinds"]!.AsArray().OfType<JsonObject>())
                sb.AppendLine($"- `{k["kind"]}` {k["label"]} ({k["executor"]}) — {Cut(k["description"]?.ToString(), 160)}");
            return sb.ToString();
        }
        var list = all[kind ? "kinds" : "templates"]!.AsArray().OfType<JsonObject>();
        var item = list.FirstOrDefault(x => x[kind ? "kind" : "key"]?.ToString() == key.Trim())
                   ?? throw new McpException($"{(kind ? "Tipo de sub-tarefa" : "Ferramenta")} '{key}' nao existe.");
        return item["json"]?.ToString() ?? "{}";
    }

    [McpServerTool(Name = "prmake_gov_history", ReadOnly = true)]
    [Description("0112: mudancas recentes na configuracao das skills, acoes e ferramentas (quem, quando, motivo, antes/depois) — para explicar ou desfazer.")]
    public async Task<string> History(int take = 30, CancellationToken ct = default) =>
        JsonSerializer.Serialize(await actions.HistoryAsync(take, ct), Json);

    [McpServerTool(Name = "prmake_flows", ReadOnly = true)]
    [Description("0113: FLUXOS CONHECIDOS do PRMake (vigentes: padrao + personalizacao da governanca, sem deploy) — Bug por tipo de solucao " +
                 "(codigo com/sem QA, script via chamado, configuracao, orientacao, acesso, mudanca, nao reproduz, duplicado), US (melhoria/novo " +
                 "desenvolvimento) e RCA. Sem key: a lista (type = bug|us|rca filtra) com quando vale e os sinais. Com key: o fluxo inteiro — " +
                 "etapas em ordem (chave da etapa no plano, tipo, quem faz, o que destrava, estado no DevOps), DESVIOS CONHECIDOS (o que fazer " +
                 "quando sai do normal) e o fechamento. Leia ANTES de montar ou mexer no plano e siga; desvio = o desvio do fluxo, nunca improviso.")]
    public async Task<string> Flows([Description("bug | us | rca (opcional)")] string? type = null,
        [Description("Chave do fluxo (ex.: bug-script-chamado) para ler inteiro")] string? key = null, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(key))
        {
            var one = await flows.GetAsync(key, ct) ?? throw new McpException($"Fluxo '{key}' nao existe — liste com prmake_flows.");
            return FlowMarkdown(one);
        }
        var t = type?.Trim().ToLowerInvariant();
        var sb = new StringBuilder("# Fluxos conhecidos (vigentes)\n");
        foreach (var g in (await flows.ListAsync(ct)).Where(s => s.Status == SkillOverrideStatus.Active && (string.IsNullOrEmpty(t) || s.Flow.Type == t))
                     .GroupBy(s => s.Flow.Type))
        {
            sb.AppendLine().AppendLine($"## {solvace.governance.domain.Flows.FlowType.Label(g.Key)}");
            foreach (var s in g)
                sb.AppendLine($"- `{s.Flow.Key}` — {s.Flow.Title}{(s.Customized || s.Source == "custom" ? " (personalizado)" : string.Empty)}: {s.Flow.When}" +
                              (s.Flow.Signals.Count > 0 ? $" Sinais: {string.Join(", ", s.Flow.Signals)}." : string.Empty) +
                              $" Etapas: {string.Join(" → ", s.Flow.Stages.Select(x => x.Key))}.");
        }
        sb.AppendLine().AppendLine("Leia o fluxo do caso com prmake_flows(key) antes de montar ou mexer no plano.");
        return sb.ToString();
    }

    /// <summary>0113: o fluxo em markdown para o Claude (o mesmo que a sub-aba Fluxos desenha).</summary>
    public static string FlowMarkdown(FlowState s)
    {
        var f = s.Flow;
        var sb = new StringBuilder();
        sb.AppendLine($"# Fluxo `{f.Key}` — {f.Title} ({solvace.governance.domain.Flows.FlowType.Label(f.Type)})" +
                      (s.Customized ? $" — personalizado (revisao {s.Custom!.Revision}, {s.Custom.UpdatedBy})" : s.Source == "custom" ? " — criado pela governanca" : string.Empty));
        sb.AppendLine().AppendLine($"**Quando vale:** {f.When}");
        if (f.Signals.Count > 0) sb.AppendLine($"**Sinais:** {string.Join(", ", f.Signals)}");
        sb.AppendLine().AppendLine("## Etapas (em ordem)");
        var n = 0;
        foreach (var st in f.Stages)
            sb.AppendLine($"{++n}. `{st.Key}` — {st.Title} · {st.Kind} · {(st.Executor switch { "user" => "a pessoa", "auto" => "o PRMake sozinho", _ => "Claude" })}" +
                          (st.Optional ? " · opcional" : string.Empty) +
                          (st.Unblock is null ? string.Empty : $" · sai quando: {st.Unblock}") +
                          (st.DevopsState is null ? string.Empty : $" · DevOps: {st.DevopsState}") +
                          (st.Notes is null ? string.Empty : $" · {st.Notes}"));
        if (f.Detours.Count > 0)
        {
            sb.AppendLine().AppendLine("## Desvios conhecidos (quando sai do normal)");
            foreach (var d in f.Detours) sb.AppendLine($"- **{d.When}** → {d.Then}");
        }
        if (f.Closing is not null) sb.AppendLine().AppendLine($"**Fechamento:** {f.Closing}");
        return sb.ToString();
    }

    // ── gravação (admin) ────────────────────────────────────────────────────────────────────

    [McpServerTool(Name = "prmake_gov_flow_save")]
    [Description("0113: GRAVA um fluxo conhecido sem deploy (vale para todos: skills e especialistas passam a seguir na hora). Chave de fluxo " +
                 "padrao = personaliza; chave nova = fluxo novo. flow = {type: bug|us|rca, title, when, signals[], stages: [{key (pode ter *), " +
                 "title, kind: task|code|pr|ticket|question|validation, executor: claude|user|auto, unblock, devopsState, optional, notes}], " +
                 "detours: [{when, then}], closing}. Mande o fluxo INTEIRO (leia antes com prmake_flows(key)). So depois de mostrar o que muda e " +
                 "a pessoa confirmar. reason obrigatorio. Exige papel admin.")]
    public async Task<string> SaveFlow(string key, [Description("O fluxo inteiro (objeto ou JSON em texto)")] JsonElement flow, string reason,
        CancellationToken ct = default)
    {
        RequireAdmin();
        try
        {
            var json = flow.ValueKind == JsonValueKind.String ? flow.GetString()! : flow.GetRawText();
            var def = solvace.governance.domain.Flows.FlowDefinition.FromJson(json);
            var s = await flows.SaveAsync(key, def, reason, null, SkillOverrideOrigin.Specialist, Actor(), ct);
            return $"Fluxo {s.Flow.Key} gravado (revisao {s.Custom?.Revision}). Vale na hora para as skills e os especialistas.\n\n{FlowMarkdown(s)}";
        }
        catch (Exception e) when (e is DomainException or FlowConflictException or JsonException)
        {
            throw new McpException(e.Message, e);
        }
    }

    [McpServerTool(Name = "prmake_gov_flow_reset")]
    [Description("0113: volta um fluxo ao padrao (desliga a personalizacao) ou, com revision, a uma revisao do historico. Fluxo criado pela " +
                 "governanca (sem padrao) fica desligado. reason obrigatorio. Exige papel admin.")]
    public async Task<string> ResetFlow(string key, string reason, [Description("Revisao do historico para voltar (opcional)")] int? revision = null,
        CancellationToken ct = default)
    {
        RequireAdmin();
        try
        {
            var s = revision is { } r
                ? await flows.RestoreAsync(key, r, reason, SkillOverrideOrigin.Specialist, Actor(), ct)
                : await flows.ResetAsync(key, reason, SkillOverrideOrigin.Specialist, Actor(), ct);
            if (s is null) throw new McpException($"Fluxo '{key}' nao existe ou nao foi personalizado.");
            return $"Fluxo {s.Flow.Key}: {(revision is null ? "de volta ao padrao" : $"revisao {revision} restaurada")}.\n\n{FlowMarkdown(s)}";
        }
        catch (DomainException e)
        {
            throw new McpException(e.Message, e);
        }
    }

    [McpServerTool(Name = "prmake_gov_skill_save")]
    [Description("0112: GRAVA um ajuste de skill sem deploy (vale para todos: a versao da skill muda e todo mundo instala a nova). So depois de " +
                 "mostrar a previa (prmake_gov_skill_preview) e a pessoa confirmar. mode: append (acrescenta — prefira), replace (substitui a secao " +
                 "inteira) ou add (orientacao nova; skills = lista). Mesmo lugar (skill/arquivo/titulo) = nova revisao do ajuste existente. reason obrigatorio " +
                 "(o pedido da pessoa). Exige papel admin.")]
    public async Task<string> SaveSkill(string[] skills, string heading, string mode, string text, string reason, string? file = null,
        [Description("Ajuste existente (numero de A<n>) para mudar")] long? id = null, CancellationToken ct = default)
    {
        RequireAdmin();
        try
        {
            var o = await skillChanges.SaveAsync(new SkillOverrideInput
            {
                Id = id, Skills = skills.ToList(), File = file, Heading = heading, Mode = mode, Text = text, Reason = reason,
                Origin = SkillOverrideOrigin.Specialist
            }, Actor(), ct);
            var versions = new List<string>();
            foreach (var s in o.Skills)
                if (await published.StateAsync(s, ct) is { } st) versions.Add($"{s} v{st.Info.Version}");
            return $"Ajuste {o.Code} gravado (revisao {o.Revision}, {o.Mode}) em {GovernanceSkillOverridesApplication.Place(o)}. Versao vigente: " +
                   $"{string.Join(", ", versions)} — quem abrir o Claude Code ou rodar pelo executor ja recebe; sessoes abertas veem nas regras.";
        }
        catch (Exception e) when (e is DomainException or SkillOverrideConflictException)
        {
            throw new McpException(e.Message, e);
        }
    }

    [McpServerTool(Name = "prmake_gov_skill_revert")]
    [Description("0112: desfaz um ajuste de skill — revision = volta ao texto daquela revisao (como revisao nova); sem revision = DESLIGA o " +
                 "ajuste (a skill volta ao texto do deploy). reason obrigatorio. Exige papel admin.")]
    public async Task<string> Revert([Description("Numero do ajuste (A<n>)")] long id, string reason, int? revision = null, CancellationToken ct = default)
    {
        RequireAdmin();
        try
        {
            var o = revision is { } rev
                ? await skillChanges.RestoreAsync(id, rev, reason, SkillOverrideOrigin.Specialist, Actor(), ct)
                : await skillChanges.DisableAsync(id, reason, SkillOverrideOrigin.Specialist, Actor(), ct);
            if (o is null) throw new McpException($"Ajuste A{id} nao encontrado.");
            return revision is null
                ? $"Ajuste {o.Code} desligado — {string.Join(", ", o.Skills)} volta ao texto do deploy nesse ponto."
                : $"Ajuste {o.Code} voltou a revisao {revision} (agora revisao {o.Revision}, {o.Status}).";
        }
        catch (DomainException e)
        {
            throw new McpException(e.Message, e);
        }
    }

    [McpServerTool(Name = "prmake_gov_setting_save")]
    [Description("0112: GRAVA um ponto de acao inteligente que e configuracao (prompt/texto das AI Configurations, Skills Configurations, " +
                 "Teams...): point = id do ponto em prmake_gov_actions (ex.: 'setting:AI Configurations:BugSummaryPrompt'), value = texto novo " +
                 "inteiro, reset=true volta ao padrao. Tambem grava pontos de secao/orientacao de skill (value + mode). Mostre o antes/depois e " +
                 "confirme antes. reason obrigatorio. Exige papel admin.")]
    public async Task<string> SaveSetting(string point, string reason, string? value = null, bool reset = false,
        [Description("Secao: replace (padrao) ou append")] string? mode = null, string[]? skills = null, CancellationToken ct = default)
    {
        RequireAdmin();
        try
        {
            var r = await actions.SavePointAsync(point.Trim(), new SmartPointSave
            {
                Value = value, Reset = reset, Mode = mode, Skills = skills?.ToList(), Reason = reason
            }, Actor(), SkillOverrideOrigin.Specialist, ct);
            return $"Gravado ({(reset ? "voltou ao padrao" : "personalizado")}): {point}. Ja vale para as proximas acoes.\n" +
                   Cut(JsonSerializer.Serialize(r, Json), 1500);
        }
        catch (Exception e) when (e is DomainException or SmartConflictException or SkillOverrideConflictException)
        {
            throw new McpException(e.Message, e);
        }
    }

    [McpServerTool(Name = "prmake_gov_tool_save")]
    [Description("0112: GRAVA uma ferramenta do especialista (modelo de item de trabalho) — json = o objeto INTEIRO {key, title, description, " +
                 "type?, group?, when?, ask?, tasks:[{title, kind, executor?, params}]} (leia o atual com prmake_gov_tools(key) e mude so o " +
                 "pedido). Chave nova = ferramenta nova. disabled=true desliga (some do catalogo). reason obrigatorio. Exige papel admin.")]
    public async Task<string> SaveTool(string key, string reason, string? json = null, bool? disabled = null, CancellationToken ct = default)
    {
        RequireAdmin();
        try
        {
            if (json is null && disabled is { } off)
            {
                await actions.SetToolDisabledAsync(key.Trim(), off, reason, Actor(), ct);
                return $"Ferramenta {key} {(off ? "desligada" : "religada")}.";
            }
            if (JsonNode.Parse(json ?? "null") is not JsonObject t) throw new McpException("json precisa ser o objeto da ferramenta.");
            if (disabled == true) t["disabled"] = true;
            else if (disabled == false) t.Remove("disabled");
            await actions.SaveToolAsync(key, t, reason, Actor(), ct);
            return $"Ferramenta {key} gravada — ja aparece assim no catalogo do especialista e da tela.";
        }
        catch (JsonException e)
        {
            throw new McpException($"JSON invalido: {e.Message}", e);
        }
        catch (Exception e) when (e is DomainException or SmartConflictException)
        {
            throw new McpException(e.Message, e);
        }
    }

    [McpServerTool(Name = "prmake_gov_kind_save")]
    [Description("0112: GRAVA um tipo de sub-tarefa — json = o objeto INTEIRO {kind, label, icon?, executor (claude|user), description (a " +
                 "instrucao), params?, undo?} (leia com prmake_gov_tools(key, kind=true)). reason obrigatorio. Exige papel admin.")]
    public async Task<string> SaveKind(string kind, string json, string reason, CancellationToken ct = default)
    {
        RequireAdmin();
        try
        {
            if (JsonNode.Parse(json) is not JsonObject k) throw new McpException("json precisa ser o objeto do tipo de sub-tarefa.");
            await actions.SaveKindAsync(kind, k, reason, Actor(), ct);
            return $"Tipo de sub-tarefa {kind} gravado.";
        }
        catch (JsonException e)
        {
            throw new McpException($"JSON invalido: {e.Message}", e);
        }
        catch (Exception e) when (e is DomainException or SmartConflictException)
        {
            throw new McpException(e.Message, e);
        }
    }

    // ── internos ────────────────────────────────────────────────────────────────────────────

    /// <summary>Ferramentas que gravam (cartão de ação na conversa, rodam como quem pediu).</summary>
    public static readonly IReadOnlyList<string> WriteTools =
        ["prmake_gov_skill_save", "prmake_gov_skill_revert", "prmake_gov_setting_save", "prmake_gov_tool_save", "prmake_gov_kind_save",
         "prmake_gov_flow_save", "prmake_gov_flow_reset"];

    private void RequireAdmin()
    {
        var user = http.HttpContext?.User ?? throw new McpException("Sem contexto da requisição.");
        if (!DeskRoles.Of(user).Contains(DeskRoles.Admin))
            throw new McpException("Só administradores mudam skills, ações e ferramentas do PRMake — peça a um admin (ou na tela de Governança).");
    }

    private GovernanceActor Actor() =>
        GovernanceCaller.From(http.HttpContext ?? throw new McpException("Sem contexto da requisição."), GovernanceSource.Mcp).Actor;

    private static void AppendOverrides(StringBuilder sb, IReadOnlyList<GovernanceSkillOverride> list, IReadOnlyList<long> missing)
    {
        if (list.Count == 0)
        {
            sb.AppendLine().AppendLine("Sem ajustes da governanca neste arquivo (texto do deploy).");
            return;
        }
        sb.AppendLine().AppendLine("## Ajustes ativos neste arquivo");
        foreach (var o in list)
            sb.AppendLine($"- {o.Code} rev {o.Revision} {o.Mode} \"{o.Heading}\" ({string.Join(", ", o.Skills)}) por {o.UpdatedBy} em {o.UpdatedAt:dd/MM HH:mm}" +
                          (missing.Contains(o.Id) ? " — A SECAO NAO EXISTE MAIS (virou orientacao no fim)" : string.Empty) +
                          (o.Reason is null ? string.Empty : $" — motivo: {Cut(o.Reason, 200)}"));
    }

    private static string Cut(string? v, int max) => v is null ? string.Empty : v.Length <= max ? v : v[..max] + "…";
}
