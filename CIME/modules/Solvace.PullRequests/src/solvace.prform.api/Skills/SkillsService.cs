using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using solvace.governance.application;
using solvace.governance.domain;
using solvace.governance.domain.Entities;
using solvace.governance.domain.Skills;

namespace solvace.prform.Skills;

/// <summary>0112: ajustes ativos das skills (fonte da composição — trocada nos testes).</summary>
public interface ISkillOverlay
{
    Task<IReadOnlyList<GovernanceSkillOverride>> ActiveAsync(CancellationToken ct);
    void Invalidate();
}

/// <summary>0112: fotografia dos ajustes ativos das skills (30 s por instância; quem grava aqui esquece na hora).</summary>
public class SkillOverlayProvider(IServiceScopeFactory scopes, TimeProvider clock, ILogger<SkillOverlayProvider> logger) : ISkillOverlay
{
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(30);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private (DateTimeOffset At, IReadOnlyList<GovernanceSkillOverride> Items)? _snapshot;

    public async Task<IReadOnlyList<GovernanceSkillOverride>> ActiveAsync(CancellationToken ct)
    {
        if (_snapshot is { } s && clock.GetUtcNow() - s.At < Ttl) return s.Items;
        await _gate.WaitAsync(ct);
        try
        {
            if (_snapshot is { } again && clock.GetUtcNow() - again.At < Ttl) return again.Items;
            IReadOnlyList<GovernanceSkillOverride> items;
            try
            {
                using var scope = scopes.CreateScope();
                var app = scope.ServiceProvider.GetRequiredService<IGovernanceSkillOverridesApplication>();
                items = (await app.ListAsync(ct)).Where(o => o.IsActive).ToList();
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Sem banco a skill sai como no deploy (melhor que nenhuma skill) — e tenta de novo na próxima.
                logger.LogWarning(e, "Ajustes das skills indisponíveis; servindo as skills do deploy");
                return _snapshot?.Items ?? [];
            }
            _snapshot = (clock.GetUtcNow(), items);
            return items;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Invalidate() => _snapshot = null;
}

/// <summary>Skill com a versão vigente (deploy + ajustes da governança).</summary>
public sealed record SkillState(SkillInfo Info, string BaseVersion, int Overrides, DateTimeOffset? ChangedAt, string? ChangedBy,
    IReadOnlyList<long> Missing);

/// <summary>Arquivo .md da skill: o do deploy, o vigente e as seções (títulos) do vigente.</summary>
public sealed record SkillFileView(string Skill, string File, string Base, string Effective, IReadOnlyList<SkillSection> Sections,
    IReadOnlyList<GovernanceSkillOverride> Overrides, IReadOnlyList<long> Missing);

/// <summary>
/// 0112: as skills como todo mundo recebe — as do deploy (<see cref="SkillsCatalog"/>) com os ajustes ativos da governança
/// aplicados nos <c>.md</c>. Sem ajuste, versão e pacote são os do deploy (ninguém reinstala à toa); com ajuste, a versão
/// muda junto e o SessionStart/executor instalam a nova — todos na mesma versão, sem deploy.
/// </summary>
public class SkillsService(SkillsCatalog catalog, ISkillOverlay overlay)
{
    /// <summary>Teto das orientações nas regras (sessões já abertas); acima disso vão só os títulos.</summary>
    public const int MaxRulesOrientations = 12_000;

    private readonly ConcurrentDictionary<string, (string Version, byte[] Zip)> _packages = new(StringComparer.OrdinalIgnoreCase);

    public async Task<IReadOnlyList<SkillState>> StatesAsync(CancellationToken ct)
    {
        var active = await overlay.ActiveAsync(ct);
        return catalog.List().Select(info => State(info, For(active, info.Name))).ToList();
    }

    public async Task<IReadOnlyList<SkillInfo>> ListAsync(CancellationToken ct) => (await StatesAsync(ct)).Select(s => s.Info).ToList();

    public async Task<SkillState?> StateAsync(string name, CancellationToken ct)
    {
        var info = catalog.Info(name);
        return info is null ? null : State(info, For(await overlay.ActiveAsync(ct), info.Name));
    }

    /// <summary>Pacote vigente (.zip) e a versão dele; null = skill não existe.</summary>
    public async Task<(byte[] Zip, string Version)?> PackageAsync(string name, CancellationToken ct)
    {
        var info = catalog.Info(name);
        if (info is null) return null;
        var mine = For(await overlay.ActiveAsync(ct), info.Name);
        if (mine.Count == 0) return (catalog.Package(info.Name)!, info.Version);
        var version = VersionOf(info.Version, mine);
        if (_packages.TryGetValue(info.Name, out var cached) && cached.Version == version) return (cached.Zip, version);
        var files = catalog.Files(info.Name)!;
        var zip = SkillsCatalog.Zip(files.Select(f => new KeyValuePair<string, byte[]>(f.Key, Patched(f.Key, f.Value, mine))));
        _packages[info.Name] = (version, zip);
        return (zip, version);
    }

    /// <summary>Arquivos .md da skill (para a tela e o especialista).</summary>
    public IReadOnlyList<string> MarkdownFiles(string name) =>
        catalog.Files(name)?.Keys.Where(IsMarkdown).ToList() ?? [];

    public async Task<SkillFileView?> FileAsync(string name, string? file, CancellationToken ct)
    {
        var info = catalog.Info(name);
        var path = GovernanceSkillOverride.NormalizeFile(file);
        if (info is null || catalog.Files(info.Name) is not { } files || !files.TryGetValue(path, out var bytes) || !IsMarkdown(path)) return null;
        var mine = For(await overlay.ActiveAsync(ct), info.Name).Where(o => o.File == path).ToList();
        var text = Encoding.UTF8.GetString(bytes);
        var applied = SkillMarkdown.Apply(text, mine.Select(o => o.Patch));
        return new SkillFileView(info.Name, path, text, applied.Text, SkillMarkdown.Sections(applied.Text), mine, applied.Missing);
    }

    /// <summary>
    /// Confere o ajuste contra a skill do deploy: skill e arquivo existem; em replace/append a seção existe e não é o título
    /// principal (substituir o <c>#</c> apagaria a skill inteira). Devolve o erro em português ou null.
    /// </summary>
    public string? Validate(SkillOverrideData d)
    {
        var skills = GovernanceSkillOverride.NormalizeSkills(d.Skills);
        var file = GovernanceSkillOverride.NormalizeFile(d.File);
        if (skills.Count == 0) return "Informe a skill.";
        foreach (var s in skills)
        {
            if (catalog.Info(s) is null) return $"Skill '{s}' não existe (as publicadas: {string.Join(", ", catalog.List().Select(i => i.Name))}).";
            if (catalog.Files(s) is not { } files || !files.ContainsKey(file) || !IsMarkdown(file))
                return $"A skill {s} não tem o arquivo {file} (arquivos .md: {string.Join(", ", MarkdownFiles(s))}).";
        }
        var mode = (d.Mode ?? string.Empty).Trim().ToLowerInvariant();
        if (mode is SkillOverrideMode.Replace or SkillOverrideMode.Append)
        {
            var text = Encoding.UTF8.GetString(catalog.Files(skills[0])![file]);
            var section = SkillMarkdown.Find(text, d.Heading);
            if (section is null)
                return $"A seção \"{d.Heading}\" não existe em {skills[0]} › {file}. Títulos: " +
                       string.Join(" | ", SkillMarkdown.Sections(text).Where(x => x.Level > 1).Select(x => x.Heading).Take(60));
            if (section.Level == 1 && mode == SkillOverrideMode.Replace)
                return "Não dá para substituir o título principal (apagaria a skill inteira): escolha uma seção ou acrescente.";
        }
        return null;
    }

    /// <summary>Título exato da seção no deploy (o ajuste guarda o título como está no arquivo).</summary>
    public string? CanonicalHeading(string skill, string? file, string? heading)
    {
        var path = GovernanceSkillOverride.NormalizeFile(file);
        if (catalog.Files(skill) is not { } files || !files.TryGetValue(path, out var bytes)) return null;
        return SkillMarkdown.Find(Encoding.UTF8.GetString(bytes), heading)?.Heading;
    }

    public void Invalidate() => overlay.Invalidate();

    /// <summary>Texto de um arquivo da skill no deploy (sem ajustes); null = não existe.</summary>
    public string? BaseText(string skill, string? file)
    {
        var path = GovernanceSkillOverride.NormalizeFile(file);
        return catalog.Files(skill) is { } files && files.TryGetValue(path, out var bytes) ? Encoding.UTF8.GetString(bytes) : null;
    }

    /// <summary>
    /// Orientações da governança para a skill (as sessões já abertas não esperam a próxima instalação): ajustes ativos com o
    /// texto; acima de <see cref="MaxRulesOrientations"/>, só os títulos e o pedido para atualizar a skill.
    /// </summary>
    public async Task<string> OrientationsMarkdownAsync(string? skill, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(skill) || catalog.Info(skill.Trim()) is not { } info) return string.Empty;
        var mine = For(await overlay.ActiveAsync(ct), info.Name);
        if (mine.Count == 0) return string.Empty;
        var version = VersionOf(info.Version, mine);
        var sb = new StringBuilder();
        sb.AppendLine().AppendLine($"## Orientações da governança — skill {info.Name} (versão vigente {version})");
        sb.AppendLine("Ajustes feitos na Governança do PRMake, sem deploy: valem sobre o texto da sua SKILL.md quando conflitarem. Se a " +
                      $"versão em ~/.claude/skills/{info.Name}/.prmake-skill.json for outra, rode " +
                      $"`bash ~/.claude/skills/.prmake/prmake-skills.sh update --quiet {info.Name}` e releia o arquivo.");
        var full = mine.Sum(o => o.Text.Length) <= MaxRulesOrientations;
        foreach (var o in mine.OrderBy(o => o.File, StringComparer.Ordinal).ThenBy(o => o.Id))
        {
            var what = o.Mode switch
            {
                SkillOverrideMode.Replace => "substitui a seção",
                SkillOverrideMode.Append => "acrescenta na seção",
                _ => "orientação"
            };
            sb.AppendLine().AppendLine($"### A{o.Id} — {what} \"{o.Heading}\" ({o.File}, revisão {o.Revision})");
            if (full) sb.AppendLine(o.Text);
        }
        if (!full)
            sb.AppendLine().AppendLine("(Textos grandes demais para as regras: atualize a skill com o comando acima e leia os títulos citados.)");
        return sb.ToString();
    }

    private SkillState State(SkillInfo info, IReadOnlyList<GovernanceSkillOverride> mine)
    {
        if (mine.Count == 0) return new SkillState(info, info.Version, 0, null, null, []);
        var last = mine.MaxBy(o => o.UpdatedAt)!;
        // Ajuste de seção que não existe mais no deploy (vira orientação no fim, mas a tela avisa).
        var files = catalog.Files(info.Name);
        var missing = mine.Where(o => o.Mode != SkillOverrideMode.Add
                                      && (files is null || !files.TryGetValue(o.File, out var b) || SkillMarkdown.Find(Encoding.UTF8.GetString(b), o.Heading) is null))
            .Select(o => o.Id).ToList();
        return new SkillState(info with { Version = VersionOf(info.Version, mine) }, info.Version, mine.Count, last.UpdatedAt, last.UpdatedBy, missing);
    }

    private static List<GovernanceSkillOverride> For(IReadOnlyList<GovernanceSkillOverride> active, string skill) =>
        active.Where(o => o.AppliesTo(skill)).OrderBy(o => o.Id).ToList();

    private byte[] Patched(string rel, byte[] bytes, IReadOnlyList<GovernanceSkillOverride> mine)
    {
        var patches = mine.Where(o => o.File == rel).Select(o => o.Patch).ToList();
        return patches.Count == 0 ? bytes : Encoding.UTF8.GetBytes(SkillMarkdown.Apply(Encoding.UTF8.GetString(bytes), patches).Text);
    }

    /// <summary>Versão vigente: hash da versão do deploy + cada ajuste (id, revisão, lugar, modo, texto).</summary>
    public static string VersionOf(string baseVersion, IEnumerable<GovernanceSkillOverride> mine)
    {
        var list = mine.OrderBy(o => o.Id).ToList();
        if (list.Count == 0) return baseVersion;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(baseVersion + "\0"));
        foreach (var o in list)
            hash.AppendData(Encoding.UTF8.GetBytes($"{o.Id}\0{o.Revision}\0{o.File}\0{o.Heading}\0{o.Mode}\0{o.Text}\0"));
        return Convert.ToHexStringLower(hash.GetHashAndReset())[..12];
    }

    private static bool IsMarkdown(string rel) => rel.EndsWith(".md", StringComparison.OrdinalIgnoreCase);
}
