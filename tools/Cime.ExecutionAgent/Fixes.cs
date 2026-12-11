using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cime.ExecutionAgent;

/// <summary>
/// 0134: correção sugerida pelo PRMake. Problema conhecido vira um código; a mensagem que o executor manda para a tela
/// começa com <c>[fix:&lt;código&gt;]</c> e a tela troca o prefixo pelo botão da correção (que este executor aplica).
/// </summary>
public static partial class FixCodes
{
    public const string AwsCliMissing = "aws-cli-missing";
    public const string AwsCliSlow = "aws-cli-slow";
    public const string AwsSsoExpired = "aws-sso-expired";
    public const string AwsNoProfile = "aws-no-profile";
    public const string ClaudeMissing = "claude-missing";
    public const string ClaudeLogin = "claude-login";
    public const string McpAuth = "mcp-auth";
    public const string GhMissing = "gh-missing";
    public const string SkillsMissing = "skills-missing";
    public const string ReposMissing = "repos-missing";
    /// <summary>0134: componente de banco (python-tds no ambiente da analisar-bug) ausente — o Testar de Meus acessos.</summary>
    public const string DbDriverMissing = "db-driver-missing";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        AwsCliMissing, AwsCliSlow, AwsSsoExpired, AwsNoProfile, ClaudeMissing, ClaudeLogin, McpAuth, GhMissing, SkillsMissing, ReposMissing,
        DbDriverMissing
    };

    [GeneratedRegex(@"^\[fix:([a-z0-9-]+)\]\s*")]
    private static partial Regex Prefix();

    [GeneratedRegex(@"ERRO\[([a-z0-9-]+)\]:\s*(.*)")]
    private static partial Regex ScriptError();

    /// <summary>Mensagem com o código na frente (sem repetir se já tiver um).</summary>
    public static string Tag(string code, string text) => Prefix().IsMatch(text) ? text : $"[fix:{code}] {text}";

    /// <summary>Código e texto de uma mensagem (sem código: null e o texto como está).</summary>
    public static (string? Code, string Text) Parse(string? message)
    {
        if (string.IsNullOrEmpty(message)) return (null, message ?? "");
        var m = Prefix().Match(message);
        return m.Success ? (m.Groups[1].Value, message[m.Length..]) : (null, message);
    }

    /// <summary>
    /// Saída de um script das skills (aws-deploy) → mensagem para a tela: a linha <c>ERRO[código]: texto</c> vira
    /// <c>[fix:código] texto</c>; sem código, a última linha com ERRO (como antes).
    /// </summary>
    public static string? FromScriptOutput(string output)
    {
        var lines = output.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            var m = ScriptError().Match(lines[i]);
            if (m.Success && All.Contains(m.Groups[1].Value))
                return Tag(m.Groups[1].Value, Capitalize(m.Groups[2].Value.Trim()));
        }
        return lines.LastOrDefault(l => l.Contains("ERRO", StringComparison.Ordinal));
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}

/// <summary>
/// 0134: a CLI da AWS (só a aba AWS usa) — passo OPCIONAL da preparação (não impede a máquina pronta) e a correção dos
/// códigos <c>aws-*</c>. Conferir é barato (existe e responde à versão); a conta/SSO só é olhada quando alguém aplica a
/// correção.
/// </summary>
public sealed class AwsCliStep(ISetupHost host) : ISetupStep
{
    public static readonly TimeSpan VersionTimeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(20);
    public static readonly TimeSpan SsoTimeout = TimeSpan.FromMinutes(5);
    public const string PkgUrl = "https://awscli.amazonaws.com/AWSCLIV2.pkg";

    public string Id => "aws";
    public string Label => "CLI da AWS (aba AWS)";
    public bool Automatic => false;
    public bool Optional => true;

    public string? FindAws() =>
        host.Which("aws") ?? new[] { "/usr/local/bin/aws", "/opt/homebrew/bin/aws", Path.Combine(host.Home, ".local", "bin", "aws") }
            .FirstOrDefault(host.FileExists);

    public async Task<SetupCheck> CheckAsync(CancellationToken ct)
    {
        if (FindAws() is not { } aws)
            return new SetupCheck(SetupCheck.NeedsUser, "Não instalada — só a aba AWS precisa dela.", FixCodes.AwsCliMissing);
        var (code, output) = await host.RunAsync(aws, ["--version"], VersionTimeout, ct);
        if (code == -2)
            return new SetupCheck(SetupCheck.NeedsUser, "A CLI da AWS demorou para responder (a máquina pode estar ocupada).", FixCodes.AwsCliSlow);
        return code == 0
            ? new SetupCheck(SetupCheck.Ok, "Instalada (" + First(output) + ").")
            : new SetupCheck(SetupCheck.NeedsUser, "A CLI da AWS não respondeu: " + First(output), FixCodes.AwsCliMissing);
    }

    public Task<SetupCheck> RunAsync(string? action, CancellationToken ct) => action switch
    {
        FixCodes.AwsSsoExpired or FixCodes.AwsNoProfile => SsoLoginAsync(ct),
        FixCodes.AwsCliSlow => SlowAsync(ct),
        _ => InstallAsync(ct)
    };

    /// <summary>Instala sem senha quando dá (Homebrew, winget por usuário); sem Homebrew no macOS, o instalador oficial com a janela de senha.</summary>
    public async Task<SetupCheck> InstallAsync(CancellationToken ct)
    {
        if (FindAws() is not null) return await CheckAsync(ct);
        if (host.IsWindows)
        {
            string[] args = ["install", "--id", "Amazon.AWSCLI", "-e", "--silent", "--accept-package-agreements", "--accept-source-agreements"];
            var (code, output) = await host.RunAsync("winget", args, InstallTimeout, ct);
            if (code != 0 && !output.Contains("already installed", StringComparison.OrdinalIgnoreCase))
                Log.Warn($"winget Amazon.AWSCLI saiu com {code}: {First(output)}");
        }
        else if (host.IsMac)
        {
            if (Brew() is { } brew)
            {
                var (code, output) = await host.RunAsync(brew, ["install", "awscli"], InstallTimeout, ct,
                    new Dictionary<string, string> { ["HOMEBREW_NO_AUTO_UPDATE"] = "1", ["NONINTERACTIVE"] = "1", ["HOMEBREW_NO_ENV_HINTS"] = "1" });
                if (code != 0) Log.Warn($"brew install awscli falhou: {First(output)}");
            }
            else
            {
                var pkg = Path.Combine(Path.GetTempPath(), "AWSCLIV2-" + Guid.NewGuid().ToString("N")[..8] + ".pkg");
                if (!await host.DownloadAsync(PkgUrl, pkg, ct))
                    return new SetupCheck(SetupCheck.Error, "Não consegui baixar o instalador da CLI da AWS. Confira a internet e clique em Tentar de novo.",
                        FixCodes.AwsCliMissing);
                try
                {
                    var apple = "do shell script \"/usr/sbin/installer -pkg \" & quoted form of \"" + pkg.Replace("\"", "\\\"") +
                                "\" & \" -target /\" with prompt \"O PRMake vai instalar a CLI da AWS neste Mac (para a aba AWS).\" with administrator privileges";
                    var (code, output) = await host.RunAsync("/usr/bin/osascript", ["-e", apple], InstallTimeout, ct);
                    if (code != 0)
                        return new SetupCheck(SetupCheck.NeedsUser, output.Contains("-128")
                            ? "A senha de administrador foi cancelada. Clique em Instalar a CLI da AWS de novo quando quiser."
                            : "A instalação da CLI da AWS não terminou. Clique em Tentar de novo.", FixCodes.AwsCliMissing);
                }
                finally
                {
                    try { File.Delete(pkg); } catch { /* temporário */ }
                }
            }
        }
        else
        {
            return new SetupCheck(SetupCheck.NeedsUser,
                "Peça a quem administra a máquina para instalar a CLI da AWS: https://docs.aws.amazon.com/cli/latest/userguide/getting-started-install.html",
                FixCodes.AwsCliMissing);
        }
        var after = await CheckAsync(ct);
        return after.Status == SetupCheck.Ok
            ? new SetupCheck(SetupCheck.Ok, "CLI da AWS instalada. Pode atualizar a aba AWS.")
            : new SetupCheck(SetupCheck.Error, "A CLI da AWS ainda não aparece nesta máquina. Clique em Tentar de novo.", FixCodes.AwsCliMissing);
    }

    /// <summary>Nada a instalar: confere se ela responde agora (a coleta pode ser repetida).</summary>
    private async Task<SetupCheck> SlowAsync(CancellationToken ct)
    {
        var check = await CheckAsync(ct);
        return check.Status == SetupCheck.Ok
            ? new SetupCheck(SetupCheck.Ok, "A CLI da AWS está respondendo. Pode tentar de novo.")
            : check;
    }

    /// <summary>Login do SSO da AWS (abre o navegador) no perfil SSO desta máquina — o padrão primeiro.</summary>
    private async Task<SetupCheck> SsoLoginAsync(CancellationToken ct)
    {
        if (FindAws() is not { } aws) return await InstallAsync(ct);
        var profile = SsoProfiles(host.Home).FirstOrDefault();
        if (profile is null)
            return new SetupCheck(SetupCheck.NeedsUser,
                "Esta máquina não tem login único (SSO) da AWS configurado. Peça acesso à conta da Solvace na AWS a quem administra.",
                FixCodes.AwsNoProfile);
        var (code, output) = await host.RunInTerminalAsync(aws, ["sso", "login", "--profile", profile], SsoTimeout, ct);
        return code == 0
            ? new SetupCheck(SetupCheck.Ok, $"Login da AWS feito (perfil {profile}). Pode atualizar a aba AWS.")
            : new SetupCheck(SetupCheck.NeedsUser, $"O login da AWS (perfil {profile}) não terminou. Clique em Entrar na AWS de novo.",
                FixCodes.AwsSsoExpired);
    }

    /// <summary>Perfis com SSO em <c>~/.aws/config</c> (o <c>default</c> primeiro).</summary>
    public static IReadOnlyList<string> SsoProfiles(string home)
    {
        var path = Environment.GetEnvironmentVariable("AWS_CONFIG_FILE") is { Length: > 0 } f ? f : Path.Combine(home, ".aws", "config");
        if (!File.Exists(path)) return [];
        var profiles = new List<string>();
        string? current = null;
        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                var name = line[1..^1].Trim();
                current = name == "default" ? "default" : name.StartsWith("profile ", StringComparison.Ordinal) ? name[8..].Trim() : null;
                continue;
            }
            if (current is not null && (line.StartsWith("sso_session", StringComparison.Ordinal) || line.StartsWith("sso_start_url", StringComparison.Ordinal))
                && !profiles.Contains(current))
                profiles.Add(current);
        }
        return profiles.OrderBy(p => p != "default").ToList();
    }

    private string? Brew() => host.Which("brew") ?? new[] { "/opt/homebrew/bin/brew", "/usr/local/bin/brew" }.FirstOrDefault(host.FileExists);

    private static string First(string output) =>
        output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) is { } l ? (l.Length > 160 ? l[..160] : l) : "sem detalhe";
}

/// <summary>
/// 0134: código → passo que resolve e com qual ação. Os da preparação (0132) são reaproveitados; os da AWS usam o
/// <see cref="AwsCliStep"/>.
/// </summary>
public static class FixCatalog
{
    public static (string StepId, string? Action)? Resolve(string code) => code switch
    {
        FixCodes.AwsCliMissing or FixCodes.AwsCliSlow or FixCodes.AwsSsoExpired or FixCodes.AwsNoProfile => ("aws", code),
        FixCodes.ClaudeMissing => ("claude", null),
        FixCodes.ClaudeLogin => ("claude-login", ClaudeLoginStep.ActionLogin),
        FixCodes.McpAuth => ("mcp", McpStep.ActionConnect),
        FixCodes.GhMissing => ("deps", null),
        FixCodes.SkillsMissing => ("skills", null),
        FixCodes.DbDriverMissing => ("skills", SkillsStepActions.DbDriver),
        FixCodes.ReposMissing => ("repos", null),
        _ => null
    };

    /// <summary>Ação da preparação → código (para a mensagem do passo levar o mesmo botão em qualquer tela).</summary>
    public static string? CodeOfAction(string? action) => action switch
    {
        ClaudeLoginStep.ActionLogin => FixCodes.ClaudeLogin,
        McpStep.ActionConnect => FixCodes.McpAuth,
        _ when action is not null && FixCodes.All.Contains(action) => action,
        _ => null
    };
}

/// <summary>
/// 0134: aplica uma correção de cada vez (pelos passos da <see cref="SetupEngine"/>) e guarda o andamento por código para a
/// tela acompanhar (<c>GET /local/setup/fix/{code}</c>).
/// </summary>
public sealed class FixRunner(SetupEngine engine)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, SetupCheck> _results = new(StringComparer.Ordinal);
    private string? _running;

    public sealed record FixState(string Code, bool Running, string Status, string? Message);

    /// <summary>Começa em segundo plano. Erro: "desconhecido" (404) ou "ocupado" (409).</summary>
    public bool TryStart(string code, out string? error)
    {
        error = null;
        if (FixCatalog.Resolve(code) is not { } target || engine.Steps.All(s => s.Id != target.StepId))
        {
            error = "desconhecido";
            return false;
        }
        lock (_gate)
        {
            if (_running is not null || engine.Running)
            {
                error = "ocupado";
                return false;
            }
            _running = code;
            _results.Remove(code);
        }
        _ = Task.Run(async () =>
        {
            var step = engine.Steps.First(s => s.Id == target.StepId);
            SetupCheck result;
            try
            {
                Log.Info($"correção {code}: {step.Label}…");
                result = await step.RunAsync(target.Action, CancellationToken.None);
            }
            catch (Exception e)
            {
                Log.Warn($"correção {code} falhou: {e.Message}");
                result = new SetupCheck(SetupCheck.Error, "Algo deu errado aqui. Clique em Tentar de novo (detalhes no log do executor).");
            }
            Log.Info($"correção {code} → {result.Status}{(result.Message is { } m ? " (" + m + ")" : "")}");
            lock (_gate)
            {
                _results[code] = result;
                _running = null;
            }
            try { await engine.RefreshAsync(CancellationToken.None, force: true); } catch { /* a tela confere de novo */ }
        });
        return true;
    }

    public FixState State(string code)
    {
        lock (_gate)
        {
            if (_running == code) return new FixState(code, true, SetupCheck.Running, "Fazendo…");
            if (_results.TryGetValue(code, out var r))
                return new FixState(code, false, r.Status, Message(r));
            return new FixState(code, false, SetupCheck.Pending, null);
        }
    }

    /// <summary>Mensagem do resultado com o código da correção seguinte, se ainda faltar algo (ex.: instalou, falta o login).</summary>
    public static string? Message(SetupCheck check) =>
        check.Message is null ? null
        : check.Status is SetupCheck.Ok or SetupCheck.Running ? check.Message
        : FixCatalog.CodeOfAction(check.Action) is { } next ? FixCodes.Tag(next, check.Message)
        : check.Message;

    public static void Write(Utf8JsonWriter w, FixState s)
    {
        w.WriteString("code", s.Code);
        w.WriteBoolean("running", s.Running);
        w.WriteString("status", s.Status);
        if (s.Message is { } m) w.WriteString("message", m);
    }
}

/// <summary>0134: ações do passo das skills.</summary>
public static class SkillsStepActions
{
    /// <summary>Refaz só o ambiente da analisar-bug (componente de banco) — <c>prmake-skills.sh update --force analisar-bug</c>.</summary>
    public const string DbDriver = "db-driver";
}
