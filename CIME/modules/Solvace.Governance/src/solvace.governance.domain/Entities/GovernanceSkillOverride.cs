using System.Text.RegularExpressions;
using solvace.governance.domain.Skills;

namespace solvace.governance.domain.Entities;

/// <summary>
/// 0112: ajuste da governança numa skill — vale sem deploy. O pacote da skill servido pelo PRMake já sai com o ajuste
/// (versão nova: todos instalam a mesma) e as sessões abertas recebem as orientações nas regras. Três modos:
/// <list type="bullet">
/// <item><c>replace</c> — troca o corpo de uma seção (título fica);</item>
/// <item><c>append</c> — acrescenta no fim de uma seção;</item>
/// <item><c>add</c> — orientação nova (<c>## título</c> no fim do arquivo), que pode valer para várias skills ao mesmo
/// tempo (ex.: "Situação atual" nas skills que escrevem a situação).</item>
/// </list>
/// Toda mudança vira revisão no histórico (quem, quando, por quê, pela tela ou pelo especialista) e qualquer revisão volta.
/// </summary>
public partial class GovernanceSkillOverride
{
    public const int MaxText = 20_000;
    public const int MaxHeading = 200;
    public const int MaxReason = 1000;
    public const int MaxHistory = 50;
    public const string DefaultFile = "SKILL.md";

    public long Id { get; private set; }
    /// <summary>Skills a que se aplica — uma só em replace/append; uma ou mais em add.</summary>
    public List<string> Skills { get; private set; } = [];
    /// <summary>Arquivo da skill (só <c>.md</c>), relativo à pasta dela.</summary>
    public string File { get; private set; } = DefaultFile;
    public string Heading { get; private set; } = string.Empty;
    public string Mode { get; private set; } = SkillOverrideMode.Append;
    public string Text { get; private set; } = string.Empty;
    public string Status { get; private set; } = SkillOverrideStatus.Active;
    public int Revision { get; private set; } = 1;
    public string? Reason { get; private set; }
    public string Origin { get; private set; } = SkillOverrideOrigin.Screen;
    public DateTimeOffset CreatedAt { get; private set; }
    public string CreatedBy { get; private set; } = string.Empty;
    public DateTimeOffset UpdatedAt { get; private set; }
    public string UpdatedBy { get; private set; } = string.Empty;
    public List<SkillOverrideRevision> History { get; private set; } = [];

    public string Code => $"A{Id}";

    protected GovernanceSkillOverride() { }

    public GovernanceSkillOverride(SkillOverrideData data, string? reason, string origin, string actor, DateTimeOffset now)
    {
        Apply(data);
        Reason = Clip(reason, MaxReason);
        Origin = SkillOverrideOrigin.IsValid(origin) ? origin : SkillOverrideOrigin.Screen;
        CreatedAt = UpdatedAt = now;
        CreatedBy = UpdatedBy = Clip(actor, 200) ?? "PRMake";
        Snapshot(now);
    }

    /// <summary>Texto/modo/skills novos = revisão nova (volta a valer se estava desligado).</summary>
    public void Update(SkillOverrideData data, string? reason, string origin, string actor, DateTimeOffset now)
    {
        Apply(data);
        Status = SkillOverrideStatus.Active;
        Touch(reason, origin, actor, now);
    }

    public void Disable(string? reason, string origin, string actor, DateTimeOffset now)
    {
        if (Status == SkillOverrideStatus.Disabled) return;
        Status = SkillOverrideStatus.Disabled;
        Touch(reason ?? "Desligado.", origin, actor, now);
    }

    /// <summary>Volta ao texto/modo/skills de uma revisão anterior — como revisão nova (o histórico não se reescreve).</summary>
    public void Restore(int revision, string? reason, string origin, string actor, DateTimeOffset now)
    {
        var old = History.FirstOrDefault(h => h.Revision == revision)
                  ?? throw new DomainException($"A revisão {revision} do ajuste A{Id} não existe (há {History.Count} no histórico).");
        Apply(new SkillOverrideData { Skills = old.Skills ?? Skills, File = File, Heading = Heading, Mode = old.Mode, Text = old.Text });
        Status = old.Status;
        Touch(reason ?? $"Voltou à revisão {revision}.", origin, actor, now);
    }

    public bool IsActive => Status == SkillOverrideStatus.Active;

    public bool AppliesTo(string skill, string? file = null) =>
        Skills.Contains(skill.Trim().ToLowerInvariant()) && (file is null || string.Equals(File, file, StringComparison.Ordinal));

    public SkillPatch Patch => new(Id, Mode, Heading, Text, Revision);

    /// <summary>Mesmo lugar? replace/append: mesma skill, arquivo e título; add: mesmo arquivo e título.</summary>
    public bool SamePlace(SkillOverrideData d)
    {
        var file = NormalizeFile(d.File);
        var heading = Clip(d.Heading, MaxHeading)?.TrimStart('#').Trim();
        if (!string.Equals(File, file, StringComparison.Ordinal) || !string.Equals(Heading, heading, StringComparison.Ordinal)) return false;
        var mode = (d.Mode ?? string.Empty).Trim().ToLowerInvariant();
        if ((mode == SkillOverrideMode.Add) != (Mode == SkillOverrideMode.Add)) return false;
        return Mode == SkillOverrideMode.Add || NormalizeSkills(d.Skills).SequenceEqual(Skills);
    }

    private void Touch(string? reason, string origin, string actor, DateTimeOffset now)
    {
        Revision++;
        Reason = Clip(reason, MaxReason);
        Origin = SkillOverrideOrigin.IsValid(origin) ? origin : SkillOverrideOrigin.Screen;
        UpdatedAt = now;
        UpdatedBy = Clip(actor, 200) ?? "PRMake";
        Snapshot(now);
    }

    private void Snapshot(DateTimeOffset now)
    {
        History.Add(new SkillOverrideRevision
        {
            Revision = Revision, Mode = Mode, Text = Text, Status = Status, Skills = [.. Skills], Reason = Reason, Origin = Origin,
            By = UpdatedBy, At = now
        });
        if (History.Count > MaxHistory) History = History.Skip(History.Count - MaxHistory).ToList();
    }

    private void Apply(SkillOverrideData d)
    {
        var mode = (d.Mode ?? string.Empty).Trim().ToLowerInvariant();
        if (!SkillOverrideMode.IsValid(mode))
            throw new DomainException("Modo inválido: use replace (substituir a seção), append (acrescentar no fim da seção) ou add (orientação nova).");
        var skills = NormalizeSkills(d.Skills);
        if (skills.Count == 0) throw new DomainException("Informe a skill do ajuste.");
        foreach (var s in skills)
            if (!SkillPattern().IsMatch(s)) throw new DomainException($"Skill inválida: {s}.");
        if (mode != SkillOverrideMode.Add && skills.Count > 1)
            throw new DomainException("Substituir/acrescentar numa seção vale para uma skill só — orientação para várias skills é o modo add.");
        var file = NormalizeFile(d.File);
        if (!FilePattern().IsMatch(file) || file.Contains("..", StringComparison.Ordinal))
            throw new DomainException($"Arquivo inválido: {file} (só .md da skill, ex.: SKILL.md ou references/correcao.md).");
        var heading = Clip(d.Heading, MaxHeading)?.TrimStart('#').Trim();
        if (string.IsNullOrEmpty(heading)) throw new DomainException("Informe o título da seção (ou da orientação nova).");
        if (heading.Contains('\n')) throw new DomainException("O título é uma linha só.");
        var text = (d.Text ?? string.Empty).Replace("\r\n", "\n").Trim('\n', ' ');
        if (text.Length == 0) throw new DomainException(mode == SkillOverrideMode.Replace
            ? "Texto vazio apagaria a seção: escreva o texto novo (ou desligue o ajuste)."
            : "Informe o texto da orientação.");
        if (text.Length > MaxText) throw new DomainException($"Texto grande demais ({text.Length} caracteres; o máximo é {MaxText}).");
        if (GovernanceLesson.LoosensFixedRules(text))
            throw new DomainException("Ajuste de skill não pode liberar o que as regras fixas proíbem (mesclar/aprovar PR, senha, gravar fora do PRMake).");
        Skills = skills;
        File = file;
        Heading = heading;
        Mode = mode;
        Text = text;
    }

    public static List<string> NormalizeSkills(IEnumerable<string>? skills) =>
        (skills ?? []).Select(s => (s ?? string.Empty).Trim().ToLowerInvariant()).Where(s => s.Length > 0).Distinct().Order(StringComparer.Ordinal).ToList();

    public static string NormalizeFile(string? file)
    {
        var f = (file ?? string.Empty).Trim().Replace('\\', '/').TrimStart('/');
        return f.Length == 0 ? DefaultFile : f;
    }

    private static string? Clip(string? v, int max)
    {
        if (string.IsNullOrWhiteSpace(v)) return null;
        var t = v.Trim();
        return t.Length <= max ? t : t[..max];
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,59}$")]
    private static partial Regex SkillPattern();

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_./-]{0,150}\.md$")]
    private static partial Regex FilePattern();
}

public sealed record SkillOverrideData
{
    public List<string>? Skills { get; init; }
    public string? File { get; init; }
    public string? Heading { get; init; }
    public string? Mode { get; init; }
    public string? Text { get; init; }
}

public sealed record SkillOverrideRevision
{
    public int Revision { get; init; }
    public string Mode { get; init; } = SkillOverrideMode.Append;
    public string Text { get; init; } = string.Empty;
    public string Status { get; init; } = SkillOverrideStatus.Active;
    public List<string>? Skills { get; init; }
    public string? Reason { get; init; }
    public string Origin { get; init; } = SkillOverrideOrigin.Screen;
    public string By { get; init; } = string.Empty;
    public DateTimeOffset At { get; init; }
}

public static class SkillOverrideMode
{
    public const string Replace = "replace";
    public const string Append = "append";
    public const string Add = "add";
    public static bool IsValid(string? v) => v is Replace or Append or Add;
}

public static class SkillOverrideStatus
{
    public const string Active = "active";
    public const string Disabled = "disabled";
}

public static class SkillOverrideOrigin
{
    public const string Screen = "screen";
    public const string Specialist = "specialist";
    public static bool IsValid(string? v) => v is Screen or Specialist;
}
