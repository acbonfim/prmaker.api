using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using solvace.governance.application;
using solvace.governance.application.Contracts;
using solvace.governance.domain;
using solvace.governance.domain.Entities;
using solvace.governance.domain.Skills;
using solvace.prform.PluginSettings;
using solvace.prform.Skills;

namespace solvace.prform.Governance;

/// <summary>Gravação de um ponto de configuração de uma ação inteligente.</summary>
public sealed record SmartPointSave
{
    /// <summary>Texto novo (prompt, seção, orientação). Vazio + <see cref="Reset"/> = volta ao padrão.</summary>
    public string? Value { get; init; }
    /// <summary>Seção: replace (padrão) ou append.</summary>
    public string? Mode { get; init; }
    /// <summary>Orientação: skills em que vale (padrão: as do catálogo).</summary>
    public List<string>? Skills { get; init; }
    /// <summary>Volta ao padrão: remove a chave das configurações ou desliga o ajuste da skill.</summary>
    public bool Reset { get; init; }
    /// <summary>Configuração: valor que a tela leu (null = a chave não existia); diferente do atual → conflito.</summary>
    public string? Expected { get; init; }
    public bool HasExpected { get; init; }
    /// <summary>Ajuste de skill: revisão que a tela leu.</summary>
    public int? ExpectedRevision { get; init; }
    public string? Reason { get; init; }
}

/// <summary>Outra pessoa mudou a configuração depois que a tela leu.</summary>
public sealed class SmartConflictException(string message, string? current) : Exception(message)
{
    public string? Current { get; } = current;
}

/// <summary>
/// 0112: Ações inteligentes e ferramentas do especialista na Governança — lê cada ponto (valor vigente, padrão, se está
/// personalizado) e grava pelo caminho de cada um: configurações pelo <see cref="PluginSettingsService"/> (histórico e
/// concorrência de sempre), seções/orientações pelos ajustes das skills, ferramentas trocando só o elemento do array.
/// A tela e o Especialista do PRMake usam o mesmo serviço.
/// </summary>
public partial class SmartActionsService(
    PluginSettingsService settings,
    SkillsService skills,
    SkillsGovernanceService skillOverrides,
    IGovernanceSkillOverridesApplication overrides,
    IGovernanceEventSink sink,
    TimeProvider clock)
{
    public const int MaxSectionPreview = 30_000;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // ── leitura ─────────────────────────────────────────────────────────────────────────────

    /// <summary>Catálogo com o estado de cada ponto (sem os textos grandes): personalizado, padrão, ausente.</summary>
    public async Task<object> ListAsync(CancellationToken ct)
    {
        var ctx = await ContextAsync(ct);
        return new
        {
            groups = SmartActionsCatalog.Groups.Select(g => new { key = g.Key, title = g.Value }),
            actions = SmartActionsCatalog.Actions.Select(a => new
            {
                a.Key, a.Group, a.Name, a.Description, a.RunsOn,
                customized = a.Points.Count(p => p.Kind != SmartPointKind.Ref && Resolve(p, ctx, full: false).Customized),
                points = a.Points.Select(p => Resolve(p, ctx, full: false).View)
            })
        };
    }

    /// <summary>Uma ação com o texto vigente e o padrão de cada ponto.</summary>
    public async Task<object?> GetAsync(string key, CancellationToken ct)
    {
        if (SmartActionsCatalog.Find(key) is not { } a) return null;
        var ctx = await ContextAsync(ct);
        return new
        {
            a.Key, a.Group, a.Name, a.Description, a.RunsOn,
            points = a.Points.Select(p => Resolve(p, ctx, full: true).View)
        };
    }

    public async Task<object?> PointAsync(string id, CancellationToken ct)
    {
        if (SmartActionsCatalog.Point(id) is not { } p) return null;
        return Resolve(p, await ContextAsync(ct), full: true).View;
    }

    // ── gravação ────────────────────────────────────────────────────────────────────────────

    public async Task<object> SavePointAsync(string id, SmartPointSave save, GovernanceActor actor, string origin, CancellationToken ct)
    {
        var p = SmartActionsCatalog.Point(id) ?? throw new DomainException($"Ponto '{id}' não está no catálogo das ações inteligentes.");
        switch (p.Kind)
        {
            case SmartPointKind.Setting:
                await SaveSettingAsync(p.Plugin!, p.Key!, save, actor, ct);
                break;
            case SmartPointKind.Section:
            case SmartPointKind.Orientation:
                await SaveSkillPointAsync(p, save, actor, origin, ct);
                break;
            case SmartPointKind.Tool:
            case SmartPointKind.Kind:
                throw new DomainException("Ferramentas e tipos de sub-tarefa gravam em Governance/tools (o objeto inteiro).");
            default:
                throw new DomainException("Este ponto é só para leitura: edite a seção na aba Skills.");
        }
        return Resolve(p, await ContextAsync(ct), full: true).View;
    }

    /// <summary>
    /// Grava uma chave do catálogo 0086 (não secreta). <c>Expected</c> ausente = o valor atual (o especialista lê e grava
    /// na mesma vez); com <c>Reset</c> a chave sai e vale o padrão.
    /// </summary>
    public async Task SaveSettingAsync(string plugin, string key, SmartPointSave save, GovernanceActor actor, CancellationToken ct, bool audit = true)
    {
        var field = Field(await settings.GetAsync(ct), plugin, key)
                    ?? throw new DomainException($"A chave {plugin} › {key} não está no catálogo das configurações.");
        if (field.Type == SettingTypes.Secret) throw new DomainException("Chave secreta não se grava por aqui (Configurações).");
        if (field.PluginId is not { } pluginId) throw new DomainException($"O plugin {plugin} não existe neste ambiente.");
        var current = field.Exists ? field.Value : null;
        var expected = save.HasExpected ? save.Expected : current;
        var value = save.Reset ? null : save.Value ?? string.Empty;
        var result = await settings.PatchAsync(new SettingsPatchRequest
        {
            Changes = [new SettingChangeRequest { PluginId = pluginId, Key = key, Value = value, Remove = save.Reset, Expected = expected }]
        }, ct);
        if (result.Conflicts is { Count: > 0 } c)
            throw new SmartConflictException($"{plugin} › {key} mudou depois que você abriu — recarregue e refaça.", c[0].Current);
        if (result.Errors is { Count: > 0 } e)
            throw new DomainException(string.Join(" ", e.Select(x => x.Message)));
        if (audit)
            Changed(actor, "smart-setting", $"{plugin} › {key} {(save.Reset ? "voltou ao padrão" : "alterado")}", save.Reason, current, value);
    }

    private async Task SaveSkillPointAsync(SmartPoint p, SmartPointSave save, GovernanceActor actor, string origin, CancellationToken ct)
    {
        var existing = await ExistingAsync(p, ct);
        if (save.Reset)
        {
            if (existing is { IsActive: true })
                await skillOverrides.DisableAsync(existing.Id, save.Reason ?? "Voltou ao texto da skill.", origin, actor, ct);
            return;
        }
        var input = p.Kind == SmartPointKind.Orientation
            ? new SkillOverrideInput
            {
                Id = existing?.Id, Skills = save.Skills ?? [.. p.Skills!], File = p.File, Heading = p.Heading, Mode = SkillOverrideMode.Add,
                Text = save.Value, Reason = save.Reason, ExpectedRevision = save.ExpectedRevision, Origin = origin
            }
            : new SkillOverrideInput
            {
                Id = existing?.Id, Skills = [p.Skill!], File = p.File, Heading = p.Heading,
                Mode = string.IsNullOrWhiteSpace(save.Mode) ? SkillOverrideMode.Replace : save.Mode,
                Text = save.Value, Reason = save.Reason, ExpectedRevision = save.ExpectedRevision, Origin = origin
            };
        await skillOverrides.SaveAsync(input, actor, ct);
    }

    // ── ferramentas ─────────────────────────────────────────────────────────────────────────

    /// <summary>Ferramentas (inclusive as desligadas), tipos de sub-tarefa e tipos de item, como estão nas configurações.</summary>
    public async Task<object> ToolsAsync(CancellationToken ct)
    {
        var all = await settings.GetAsync(ct);
        var templates = Parse(Field(all, SkillsConfigurationKeys.PluginName, SkillsConfigurationKeys.WorkItemTemplates)?.Value);
        var kinds = Parse(Field(all, SkillsConfigurationKeys.PluginName, SkillsConfigurationKeys.WorkItemTaskKinds)?.Value);
        var types = Parse(Field(all, SkillsConfigurationKeys.PluginName, SkillsConfigurationKeys.WorkItemTypes)?.Value);
        var actions = SmartActionsCatalog.Actions.SelectMany(a => a.Points.Where(p => p.Kind == SmartPointKind.Tool).Select(p => (p.Tool!, a.Name)))
            .ToLookup(x => x.Item1, x => x.Name);
        return new
        {
            templates = templates.OfType<JsonObject>().Select(t => new
            {
                key = WorkItemTemplateRenderer.Str(t, "key"), title = WorkItemTemplateRenderer.Str(t, "title"),
                description = WorkItemTemplateRenderer.Str(t, "description"), group = WorkItemTemplateRenderer.Str(t, "group"),
                type = WorkItemTemplateRenderer.Str(t, "type"), disabled = WorkItemToolsService.IsDisabled(t),
                when = t["when"]?.DeepClone(), asks = (t["ask"] as JsonArray)?.Count ?? 0, tasks = (t["tasks"] as JsonArray)?.Count ?? 0,
                actions = actions[WorkItemTemplateRenderer.Str(t, "key") ?? string.Empty],
                json = t.ToJsonString(Json)
            }),
            kinds = kinds.OfType<JsonObject>().Select(k => new
            {
                kind = WorkItemTemplateRenderer.Str(k, "kind"), label = WorkItemTemplateRenderer.Str(k, "label"),
                executor = WorkItemTemplateRenderer.Str(k, "executor"), description = WorkItemTemplateRenderer.Str(k, "description"),
                json = k.ToJsonString(Json)
            }),
            itemTypes = types.Count > 0 ? types : WorkItemToolsService.ItemTypes(new Dictionary<string, string>())
        };
    }

    /// <summary>
    /// Grava UMA ferramenta (troca o elemento do array pela chave, ou acrescenta se for nova). Confere a forma: chave, título,
    /// sub-tarefas com tipo existente. O resto do array fica como está.
    /// </summary>
    public async Task<object> SaveToolAsync(string key, JsonObject template, string? reason, GovernanceActor actor, CancellationToken ct)
    {
        key = (key ?? string.Empty).Trim();
        if (!KeyPattern().IsMatch(key)) throw new DomainException($"Chave inválida: {key} (minúsculas, números e hífen).");
        template["key"] = key;
        var kinds = Parse(Field(await settings.GetAsync(ct), SkillsConfigurationKeys.PluginName, SkillsConfigurationKeys.WorkItemTaskKinds)?.Value)
            .OfType<JsonObject>().Select(k => WorkItemTemplateRenderer.Str(k, "kind")).Where(k => k is not null).ToHashSet(StringComparer.Ordinal);
        ValidateTemplate(template, kinds!);
        await ReplaceInArrayAsync(SkillsConfigurationKeys.WorkItemTemplates, "key", key, template, reason, actor, ct);
        return template;
    }

    public async Task<object> SetToolDisabledAsync(string key, bool disabled, string? reason, GovernanceActor actor, CancellationToken ct)
    {
        var all = await settings.GetAsync(ct);
        var templates = Parse(Field(all, SkillsConfigurationKeys.PluginName, SkillsConfigurationKeys.WorkItemTemplates)?.Value);
        var t = templates.OfType<JsonObject>().FirstOrDefault(x => WorkItemTemplateRenderer.Str(x, "key") == key)
                ?? throw new DomainException($"Ferramenta '{key}' não existe.");
        var copy = (JsonObject)t.DeepClone();
        if (disabled) copy["disabled"] = true;
        else copy.Remove("disabled");
        await ReplaceInArrayAsync(SkillsConfigurationKeys.WorkItemTemplates, "key", key, copy, reason ?? (disabled ? "Desligada." : "Religada."), actor, ct);
        return copy;
    }

    /// <summary>Grava UM tipo de sub-tarefa (rótulo, executor, a instrução em <c>description</c>, parâmetros).</summary>
    public async Task<object> SaveKindAsync(string kind, JsonObject value, string? reason, GovernanceActor actor, CancellationToken ct)
    {
        kind = (kind ?? string.Empty).Trim();
        if (!KeyPattern().IsMatch(kind)) throw new DomainException($"Tipo inválido: {kind}.");
        value["kind"] = kind;
        if (string.IsNullOrWhiteSpace(WorkItemTemplateRenderer.Str(value, "label"))) throw new DomainException("Informe o rótulo (label) do tipo.");
        if (WorkItemTemplateRenderer.Str(value, "executor") is { } ex && ex is not ("claude" or "user"))
            throw new DomainException("executor: claude ou user.");
        if (value["params"] is { } ps && ps is not JsonArray) throw new DomainException("params é uma lista.");
        await ReplaceInArrayAsync(SkillsConfigurationKeys.WorkItemTaskKinds, "kind", kind, value, reason, actor, ct);
        return value;
    }

    public static void ValidateTemplate(JsonObject t, IReadOnlySet<string> kinds)
    {
        if (string.IsNullOrWhiteSpace(WorkItemTemplateRenderer.Str(t, "title"))) throw new DomainException("Informe o título (title) da ferramenta.");
        if (t["tasks"] is not JsonArray tasks || tasks.Count == 0) throw new DomainException("A ferramenta precisa de ao menos uma sub-tarefa (tasks).");
        var i = 0;
        foreach (var task in tasks)
        {
            i++;
            if (task is not JsonObject o) throw new DomainException($"Sub-tarefa {i}: precisa ser um objeto.");
            if (string.IsNullOrWhiteSpace(WorkItemTemplateRenderer.Str(o, "title"))) throw new DomainException($"Sub-tarefa {i}: informe o título.");
            var kind = WorkItemTemplateRenderer.Str(o, "kind");
            if (string.IsNullOrWhiteSpace(kind)) throw new DomainException($"Sub-tarefa {i}: informe o tipo (kind).");
            if (kinds.Count > 0 && !kinds.Contains(kind)) throw new DomainException($"Sub-tarefa {i}: o tipo '{kind}' não existe (tipos de sub-tarefa).");
        }
        if (t["ask"] is { } ask && ask is not JsonArray) throw new DomainException("ask é uma lista de perguntas.");
        if (t["when"] is { } when && when is not JsonObject) throw new DomainException("when é um objeto ({type, flow, repoKinds, states}).");
    }

    private async Task ReplaceInArrayAsync(string key, string idField, string id, JsonObject value, string? reason, GovernanceActor actor,
        CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var field = Field(await settings.GetAsync(ct), SkillsConfigurationKeys.PluginName, key)
                        ?? throw new DomainException($"A chave {key} não está no catálogo.");
            var current = field.Exists ? field.Value : null;
            var array = Parse(current);
            var index = array.Select((n, ix) => (n, ix)).FirstOrDefault(x => x.n is JsonObject o && WorkItemTemplateRenderer.Str(o, idField) == id).ix;
            var found = array.Count > 0 && array[index] is JsonObject f && WorkItemTemplateRenderer.Str(f, idField) == id;
            var before = found ? array[index]!.ToJsonString(Json) : null;
            if (found) array[index] = value.DeepClone();
            else array.Add(value.DeepClone());
            try
            {
                await SaveSettingAsync(SkillsConfigurationKeys.PluginName, key,
                    new SmartPointSave { Value = array.ToJsonString(Json), Expected = current, HasExpected = true, Reason = reason }, actor, ct, audit: false);
                Changed(actor, key == SkillsConfigurationKeys.WorkItemTemplates ? "smart-tool" : "smart-kind",
                    $"{(found ? "Alterou" : "Criou")} {(key == SkillsConfigurationKeys.WorkItemTemplates ? "a ferramenta" : "o tipo de sub-tarefa")} {id}",
                    reason, before, value.ToJsonString(Json));
                return;
            }
            catch (SmartConflictException) when (attempt < 3)
            {
                // Outra gravação no mesmo array entre a leitura e a escrita: relê e troca só o elemento de novo.
            }
        }
    }

    // ── histórico ───────────────────────────────────────────────────────────────────────────

    /// <summary>Mudanças recentes: ajustes das skills (revisões) e as chaves das ações/ferramentas nas configurações.</summary>
    public async Task<List<object>> HistoryAsync(int take, CancellationToken ct)
    {
        take = Math.Clamp(take, 1, 300);
        var keys = SmartActionsCatalog.Actions.SelectMany(a => a.Points).Where(p => p.Kind == SmartPointKind.Setting).Select(p => p.Key!)
            .Concat([SkillsConfigurationKeys.WorkItemTemplates, SkillsConfigurationKeys.WorkItemTaskKinds]).ToHashSet(StringComparer.Ordinal);
        var settingRows = (await settings.HistoryAsync(null, null, 500, ct)).Where(h => keys.Contains(h.Key))
            .Select(h => (At: h.ChangedAt, Item: (object)new
            {
                kind = "setting", at = h.ChangedAt, by = h.ChangedByName ?? h.ChangedBy, title = $"{h.PluginName} › {h.Key}",
                plugin = h.PluginName, key = h.Key, before = Cut(h.OldValue), after = Cut(h.NewValue)
            }));
        var skillRows = (await overrides.ListAsync(ct)).SelectMany(o => o.History.Select(r => (At: r.At, Item: (object)new
        {
            kind = "skill", at = r.At, by = r.By, title = $"A{o.Id} · {GovernanceSkillOverridesApplication.Place(o)}", overrideId = o.Id,
            revision = r.Revision, mode = r.Mode, status = r.Status, reason = r.Reason, origin = r.Origin, after = Cut(r.Text)
        })));
        return settingRows.Concat(skillRows).OrderByDescending(x => x.At).Take(take).Select(x => x.Item).ToList();
    }

    // ── internos ────────────────────────────────────────────────────────────────────────────

    private sealed record Ctx(SettingsResponse Settings, IReadOnlyList<GovernanceSkillOverride> Overrides, JsonArray Templates, JsonArray Kinds);

    private sealed record Resolved(bool Customized, object View);

    private async Task<Ctx> ContextAsync(CancellationToken ct)
    {
        var s = await settings.GetAsync(ct);
        return new Ctx(s, await overrides.ListAsync(ct),
            Parse(Field(s, SkillsConfigurationKeys.PluginName, SkillsConfigurationKeys.WorkItemTemplates)?.Value),
            Parse(Field(s, SkillsConfigurationKeys.PluginName, SkillsConfigurationKeys.WorkItemTaskKinds)?.Value));
    }

    private async Task<GovernanceSkillOverride?> ExistingAsync(SmartPoint p, CancellationToken ct) =>
        Existing(p, await overrides.ListAsync(ct));

    private GovernanceSkillOverride? Existing(SmartPoint p, IReadOnlyList<GovernanceSkillOverride> all)
    {
        if (p.Kind == SmartPointKind.Orientation)
            return all.FirstOrDefault(o => o.Mode == SkillOverrideMode.Add && o.File == p.File && o.Heading == p.Heading);
        var heading = skills.CanonicalHeading(p.Skill!, p.File, p.Heading) ?? p.Heading;
        return all.FirstOrDefault(o => o.Mode != SkillOverrideMode.Add && o.File == p.File && o.Heading == heading && o.AppliesTo(p.Skill!));
    }

    private Resolved Resolve(SmartPoint p, Ctx ctx, bool full)
    {
        var common = new Dictionary<string, object?>
        {
            ["id"] = p.Id, ["kind"] = p.Kind, ["label"] = p.Label, ["help"] = p.Help
        };
        switch (p.Kind)
        {
            case SmartPointKind.Setting:
            {
                var f = Field(ctx.Settings, p.Plugin!, p.Key!);
                var customized = f is { Exists: true, HasValue: true, IsDefault: false };
                common["plugin"] = p.Plugin;
                common["key"] = p.Key;
                common["missing"] = f is null || f.PluginId is null;
                common["customized"] = customized;
                common["type"] = f?.Type;
                if (full)
                {
                    common["value"] = f?.Value;
                    common["exists"] = f?.Exists ?? false;
                    common["default"] = f?.Default;
                    common["variables"] = f?.Variables;
                    common["settingLabel"] = f?.Label;
                    common["settingHelp"] = f?.Help;
                    common["readBy"] = f?.ReadBy;
                }
                return new Resolved(customized, common);
            }
            case SmartPointKind.Section:
            case SmartPointKind.Ref:
            {
                common["skill"] = p.Skill;
                common["file"] = p.File;
                common["heading"] = p.Heading;
                var o = p.Kind == SmartPointKind.Section ? Existing(p, ctx.Overrides) : null;
                var customized = o is { IsActive: true };
                common["customized"] = customized;
                common["override"] = o is null ? null : new { o.Id, o.Mode, o.Status, o.Revision, o.UpdatedAt, o.UpdatedBy, o.Reason };
                if (full)
                {
                    var (baseBody, effectiveBody, missing) = SectionTexts(p, ctx.Overrides);
                    common["missing"] = missing;
                    common["base"] = Cut(baseBody, MaxSectionPreview);
                    common["value"] = Cut(effectiveBody, MaxSectionPreview);
                    common["overrideText"] = o?.Text;
                }
                return new Resolved(customized, common);
            }
            case SmartPointKind.Orientation:
            {
                var o = Existing(p, ctx.Overrides);
                var customized = o is { IsActive: true };
                common["heading"] = p.Heading;
                common["skills"] = o?.Skills ?? p.Skills;
                common["defaultSkills"] = p.Skills;
                common["customized"] = customized;
                common["override"] = o is null ? null : new { o.Id, o.Mode, o.Status, o.Revision, o.UpdatedAt, o.UpdatedBy, o.Reason };
                if (full) common["value"] = o?.Text;
                return new Resolved(customized, common);
            }
            case SmartPointKind.Tool:
            {
                var t = ctx.Templates.OfType<JsonObject>().FirstOrDefault(x => WorkItemTemplateRenderer.Str(x, "key") == p.Tool);
                common["tool"] = p.Tool;
                common["missing"] = t is null;
                common["disabled"] = t is not null && WorkItemToolsService.IsDisabled(t);
                common["title"] = t is null ? null : WorkItemTemplateRenderer.Str(t, "title");
                if (full && t is not null) common["json"] = t.ToJsonString(Json);
                return new Resolved(false, common);
            }
            case SmartPointKind.Kind:
            {
                var k = ctx.Kinds.OfType<JsonObject>().FirstOrDefault(x => WorkItemTemplateRenderer.Str(x, "kind") == p.TaskKind);
                common["taskKind"] = p.TaskKind;
                common["missing"] = k is null;
                common["title"] = k is null ? null : WorkItemTemplateRenderer.Str(k, "label");
                if (full && k is not null) common["json"] = k.ToJsonString(Json);
                return new Resolved(false, common);
            }
            default:
                return new Resolved(false, common);
        }
    }

    private (string? Base, string? Effective, bool Missing) SectionTexts(SmartPoint p, IReadOnlyList<GovernanceSkillOverride> all)
    {
        // Arquivo do deploy (em memória) + ajustes ativos desta skill/arquivo.
        if (skills.BaseText(p.Skill!, p.File) is not { } baseText) return (null, null, true);
        var mine = all.Where(o => o.IsActive && o.AppliesTo(p.Skill!) && o.File == p.File).Select(o => o.Patch).ToList();
        var effective = SkillMarkdown.Apply(baseText, mine).Text;
        var b = SkillMarkdown.Find(baseText, p.Heading);
        var e = SkillMarkdown.Find(effective, p.Heading);
        return (b is null ? null : SkillMarkdown.Body(baseText, b), e is null ? null : SkillMarkdown.Body(effective, e), b is null);
    }

    public static SettingFieldResponse? Field(SettingsResponse all, string plugin, string key) =>
        all.Sections.SelectMany(s => s.Groups).SelectMany(g => g.Fields)
            .FirstOrDefault(f => string.Equals(f.Key, key, StringComparison.Ordinal) && string.Equals(f.PluginName?.Trim(), plugin, StringComparison.OrdinalIgnoreCase));

    private static JsonArray Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonNode.Parse(json) as JsonArray ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string? Cut(string? v, int max = 4000) => v is null ? null : v.Length <= max ? v : v[..max] + "…";

    private void Changed(GovernanceActor actor, string action, string summary, string? reason, string? before, string? after) =>
        sink.Enqueue(new GovernanceEventData
        {
            StartedAt = clock.GetUtcNow(),
            DurationMs = 0,
            UserId = actor.UserId,
            UserName = actor.Name,
            Role = actor.Roles.FirstOrDefault(),
            Source = GovernanceSource.IsValid(actor.Source) ? actor.Source : GovernanceSource.Screen,
            Action = action,
            Category = "governance",
            Outcome = GovernanceOutcome.Ok,
            Detail = $"{summary}\nmotivo: {reason ?? "-"}\nantes: {Cut(before) ?? "-"}\ndepois: {Cut(after) ?? "-"}"
        });

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,59}$")]
    private static partial Regex KeyPattern();
}
