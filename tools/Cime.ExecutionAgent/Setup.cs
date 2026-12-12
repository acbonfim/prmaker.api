using System.Runtime.InteropServices;
using System.Text.Json;

namespace Cime.ExecutionAgent;

/// <summary>0132: situação de um passo da preparação (o que a tela mostra).</summary>
public sealed record SetupCheck(string Status, string? Message = null, string? Action = null)
{
    public const string Ok = "ok";
    public const string Pending = "pending";
    public const string Running = "running";
    public const string NeedsUser = "needs-user";
    public const string Error = "error";
}

/// <summary>Um passo da preparação: confere (barato) e faz (pode demorar). <see cref="Automatic"/> = roda sem a pessoa.</summary>
public interface ISetupStep
{
    string Id { get; }
    string Label { get; }
    bool Automatic { get; }
    /// <summary>0134: passo opcional (ex.: CLI da AWS, só a aba AWS usa) — não impede a máquina pronta.</summary>
    bool Optional => false;
    Task<SetupCheck> CheckAsync(CancellationToken ct);
    /// <param name="action">A ação que a tela mandou (ex.: <c>claude-login</c>); null = o que o passo faz sozinho.</param>
    Task<SetupCheck> RunAsync(string? action, CancellationToken ct);
}

/// <summary>O que os passos usam da máquina (trocável nos testes).</summary>
public interface ISetupHost
{
    bool IsMac { get; }
    bool IsWindows { get; }
    bool IsLinux { get; }
    bool IsArm64 { get; }
    string Home { get; }
    string? Which(string name);
    bool FileExists(string path);
    Task<(int Code, string Output)> RunAsync(string file, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct,
        IReadOnlyDictionary<string, string>? env = null);
    Task<bool> DownloadAsync(string url, string target, CancellationToken ct);
    Task<string?> GetTextAsync(string url, CancellationToken ct);
    /// <summary>0132: comando que exige terminal (logins do Claude Code) — terminal virtual na máquina real.</summary>
    Task<(int Code, string Output)> RunInTerminalAsync(string file, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct) =>
        RunAsync(file, args, timeout, ct);
}

public sealed class SystemSetupHost : ISetupHost
{
    public Task<(int Code, string Output)> RunInTerminalAsync(string file, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct) =>
        Shell.InTerminal(file, args, timeout, ct);

    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"prmake-agent/{Agent.Version}");
        return http;
    }

    public bool IsMac => Paths.IsMac;
    public bool IsWindows => Paths.IsWindows;
    public bool IsLinux => OperatingSystem.IsLinux();
    public bool IsArm64 => RuntimeInformation.OSArchitecture == Architecture.Arm64;
    public string Home => Paths.Home;
    public string? Which(string name) => Shell.Which(name);
    public bool FileExists(string path) => File.Exists(path);

    public Task<(int Code, string Output)> RunAsync(string file, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct,
        IReadOnlyDictionary<string, string>? env = null) =>
        Shell.RunAsync(file, args, timeout: timeout, ct: ct, env: env);

    public async Task<bool> DownloadAsync(string url, string target, CancellationToken ct)
    {
        try
        {
            using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var tmp = target + ".download";
            await using (var file = File.Create(tmp))
                await response.Content.CopyToAsync(file, ct);
            File.Move(tmp, target, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            Log.Warn($"download falhou ({url}): {e.Message}");
            return false;
        }
    }

    public async Task<string?> GetTextAsync(string url, CancellationToken ct)
    {
        try
        {
            return await Http.GetStringAsync(url, ct);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }
}

/// <summary>
/// 0132: ferramentas que as skills usam (jq, python3, git — no Windows o Git Bash —, gh; o ffmpeg do leitor de evidências é o
/// <see cref="FfmpegStep"/>). Instala sem pedir senha quando dá: Homebrew (se houver) ou os binários oficiais em ~/.local/bin no
/// macOS/Linux, winget por usuário no Windows. Sem as ferramentas da Apple (git/python3) ou no Linux sem permissão: a pessoa
/// precisa agir (botão ou o comando exato).
/// </summary>
public sealed class DepsStep(ISetupHost host) : ISetupStep
{
    public const string ActionXcode = "xcode-clt";
    public string Id => "deps";
    public string Label => "Ferramentas da máquina";
    public bool Automatic => true;

    private static readonly string[] Required = ["jq", "python3", "git", "gh"];

    private static readonly Dictionary<string, string> WingetIds = new()
    {
        ["git"] = "Git.Git", ["jq"] = "jqlang.jq", ["gh"] = "GitHub.cli", ["python3"] = "Python.Python.3.12"
    };

    /// <summary>O que falta e se as ferramentas da Apple estão instaladas.</summary>
    public async Task<(List<string> Missing, bool AppleToolsMissing)> ProbeAsync(CancellationToken ct)
    {
        var appleMissing = false;
        if (host.IsMac)
        {
            var (code, _) = await host.RunAsync("xcode-select", ["-p"], TimeSpan.FromSeconds(10), ct);
            appleMissing = code != 0;
        }
        var missing = Required.Where(t => !Has(t, appleMissing)).ToList();
        return (missing, appleMissing);
    }

    private bool Has(string tool, bool appleMissing)
    {
        if (host.IsWindows)
            return tool switch
            {
                "git" => GitBash() is not null,
                "python3" => new[] { "python3", "py", "python" }.Select(host.Which)
                    .Any(p => p is not null && !p.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase)),
                _ => host.Which(tool) is not null || host.FileExists(Path.Combine(host.Home, "bin", tool + ".exe"))
                     || host.FileExists(Path.Combine(host.Home, ".local", "bin", tool + ".exe"))
            };
        var path = host.Which(tool) ?? LocalBin(tool);
        if (path is null) return false;
        // macOS: /usr/bin/git e /usr/bin/python3 são só atalhos que pedem as ferramentas da Apple.
        return !(host.IsMac && appleMissing && path.StartsWith("/usr/bin/", StringComparison.Ordinal));
    }

    private string? LocalBin(string tool)
    {
        foreach (var dir in new[] { Path.Combine(host.Home, ".local", "bin"), Path.Combine(host.Home, "bin"), "/opt/homebrew/bin", "/usr/local/bin" })
            if (host.FileExists(Path.Combine(dir, tool))) return Path.Combine(dir, tool);
        return null;
    }

    private string? GitBash() => host.IsWindows ? (Shell.Bash() ?? host.Which("bash")) : host.Which("bash");

    private string? Brew() => host.Which("brew") ?? new[] { "/opt/homebrew/bin/brew", "/usr/local/bin/brew" }.FirstOrDefault(host.FileExists);

    public async Task<SetupCheck> CheckAsync(CancellationToken ct)
    {
        var (missing, apple) = await ProbeAsync(ct);
        if (missing.Count == 0)
            return new SetupCheck(SetupCheck.Ok, "Tudo instalado.");
        if (host.IsMac && apple && missing.Any(m => m is "git" or "python3") && Brew() is null)
            return new SetupCheck(SetupCheck.NeedsUser, "Instale as ferramentas de linha de comando da Apple (abre uma janela do sistema).", ActionXcode);
        if (host.IsLinux && missing.Any(m => m is "git" or "python3"))
            return new SetupCheck(SetupCheck.NeedsUser, LinuxMessage(missing));
        return new SetupCheck(SetupCheck.Pending, "Faltam: " + string.Join(", ", missing) + ".");
    }

    public async Task<SetupCheck> RunAsync(string? action, CancellationToken ct)
    {
        if (action == ActionXcode && host.IsMac)
        {
            await host.RunAsync("xcode-select", ["--install"], TimeSpan.FromSeconds(30), ct);
            return new SetupCheck(SetupCheck.NeedsUser,
                "Confirme a instalação na janela da Apple. Quando terminar, clique em Verificar de novo.", ActionXcode);
        }
        var (wanted, _) = await ProbeAsync(ct);
        if (wanted.Count == 0) return await CheckAsync(ct);

        if (host.IsWindows)
            foreach (var tool in wanted)
            {
                if (!WingetIds.TryGetValue(tool, out var id)) continue;
                string[] baseArgs = ["install", "-e", "--id", id, "--silent", "--accept-package-agreements", "--accept-source-agreements"];
                var (code, output) = await host.RunAsync("winget", [.. baseArgs, "--scope", "user"], TimeSpan.FromMinutes(10), ct);
                if (code != 0 && !output.Contains("already installed", StringComparison.OrdinalIgnoreCase))
                    await host.RunAsync("winget", baseArgs, TimeSpan.FromMinutes(10), ct);
            }
        else if (Brew() is { } brew)
        {
            var formulas = wanted.Select(t => t == "python3" ? "python" : t).ToList();
            var (code, output) = await host.RunAsync(brew, ["install", .. formulas], TimeSpan.FromMinutes(20), ct,
                new Dictionary<string, string> { ["HOMEBREW_NO_AUTO_UPDATE"] = "1", ["NONINTERACTIVE"] = "1" });
            if (code != 0) Log.Warn($"brew install {string.Join(' ', formulas)} falhou: {Last(output)}");
        }
        else
        {
            if (wanted.Contains("jq")) await InstallJqAsync(ct);
            if (wanted.Contains("gh")) await InstallGhAsync(ct);
        }

        var after = await CheckAsync(ct);
        return after.Status == SetupCheck.Pending
            ? new SetupCheck(SetupCheck.Error, "Não consegui instalar: " + after.Message?.Replace("Faltam: ", "") + " Clique em Tentar de novo.")
            : after;
    }

    private string LocalBinDir => Path.Combine(host.Home, ".local", "bin");

    private async Task InstallJqAsync(CancellationToken ct)
    {
        var os = host.IsMac ? "macos" : "linux";
        var arch = host.IsArm64 ? "arm64" : "amd64";
        var target = Path.Combine(LocalBinDir, "jq");
        if (await host.DownloadAsync($"https://github.com/jqlang/jq/releases/latest/download/jq-{os}-{arch}", target, ct))
            await MakeExecutableAsync(target, ct);
    }

    private async Task InstallGhAsync(CancellationToken ct)
    {
        var json = await host.GetTextAsync("https://api.github.com/repos/cli/cli/releases/latest", ct);
        string? tag = null;
        try
        {
            if (json is not null) tag = JsonDocument.Parse(json).RootElement.GetProperty("tag_name").GetString();
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException)
        {
            tag = null;
        }
        if (tag is null) return;
        var version = tag.TrimStart('v');
        var arch = host.IsArm64 ? "arm64" : "amd64";
        var name = host.IsMac ? $"gh_{version}_macOS_{arch}" : $"gh_{version}_linux_{arch}";
        var archive = Path.Combine(Path.GetTempPath(), name + (host.IsMac ? ".zip" : ".tar.gz"));
        if (!await host.DownloadAsync($"https://github.com/cli/cli/releases/download/{tag}/{Path.GetFileName(archive)}", archive, ct)) return;
        var dir = Path.Combine(Path.GetTempPath(), "prmake-gh-" + version);
        Directory.CreateDirectory(dir);
        var (code, output) = host.IsMac
            ? await host.RunAsync("unzip", ["-o", "-q", archive, "-d", dir], TimeSpan.FromMinutes(2), ct)
            : await host.RunAsync("tar", ["-xzf", archive, "-C", dir], TimeSpan.FromMinutes(2), ct);
        if (code != 0)
        {
            Log.Warn($"gh: não descompactei ({Last(output)})");
            return;
        }
        var source = Path.Combine(dir, name, "bin", "gh");
        if (!File.Exists(source)) return;
        Directory.CreateDirectory(LocalBinDir);
        var target = Path.Combine(LocalBinDir, "gh");
        File.Copy(source, target, overwrite: true);
        await MakeExecutableAsync(target, ct);
    }

    private async Task MakeExecutableAsync(string file, CancellationToken ct)
    {
        await host.RunAsync("chmod", ["+x", file], TimeSpan.FromSeconds(10), ct);
        if (host.IsMac)
            await host.RunAsync("xattr", ["-d", "com.apple.quarantine", file], TimeSpan.FromSeconds(10), ct);
    }

    public static string LinuxMessage(IEnumerable<string> missing)
    {
        var packages = missing.Distinct();
        return "Peça a quem administra a máquina para rodar: sudo apt-get install -y " + string.Join(' ', packages) +
               " (no Fedora: sudo dnf install -y …).";
    }

    private static string Last(string output) => output.Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "";
}

/// <summary>
/// Leitor de vídeos das evidências (ffmpeg + ffprobe) — passo opcional e automático: o executor instala sozinho, sem senha e
/// sem a pessoa, ao iniciar (<see cref="SetupEngine.EnsureAsync"/>) e o leitor pede na hora (<c>prmake-agent setup ffmpeg</c>).
/// Homebrew ou winget (por usuário) quando houver; senão os binários prontos em ~/.local/bin — macOS: builds assinados e
/// notarizados de ffmpeg.martin-riedl.de; Linux: estáticos de johnvansickle.com.
/// </summary>
public sealed class FfmpegStep(ISetupHost host) : ISetupStep
{
    public const string StepId = "ffmpeg";
    public static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(15);
    public string Id => StepId;
    public string Label => "Leitor de vídeos das evidências";
    public bool Automatic => true;
    public bool Optional => true;

    private static readonly string[] Tools = ["ffmpeg", "ffprobe"];

    public static string MacUrl(bool arm64, string tool) =>
        $"https://ffmpeg.martin-riedl.de/redirect/latest/macos/{(arm64 ? "arm64" : "amd64")}/release/{tool}.zip";

    public static string LinuxUrl(bool arm64) =>
        $"https://johnvansickle.com/ffmpeg/releases/ffmpeg-release-{(arm64 ? "arm64" : "amd64")}-static.tar.xz";

    private string LocalBinDir => Path.Combine(host.Home, ".local", "bin");

    private bool Has(string tool) =>
        host.Which(tool) is not null
        || new[] { LocalBinDir, Path.Combine(host.Home, "bin"), "/opt/homebrew/bin", "/usr/local/bin" }
            .Any(d => host.FileExists(Path.Combine(d, host.IsWindows ? tool + ".exe" : tool)));

    private string? Brew() => host.IsWindows ? null : host.Which("brew") ?? new[] { "/opt/homebrew/bin/brew", "/usr/local/bin/brew" }.FirstOrDefault(host.FileExists);

    public Task<SetupCheck> CheckAsync(CancellationToken ct) => Task.FromResult(Tools.All(Has)
        ? new SetupCheck(SetupCheck.Ok, "Instalado.")
        : new SetupCheck(SetupCheck.Pending, "Ainda não instalado — o PRMake instala sozinho."));

    public async Task<SetupCheck> RunAsync(string? action, CancellationToken ct)
    {
        if (Tools.All(Has)) return await CheckAsync(ct);
        if (host.IsWindows)
        {
            string[] args = ["install", "-e", "--id", "Gyan.FFmpeg", "--silent", "--accept-package-agreements", "--accept-source-agreements", "--scope", "user"];
            var (code, output) = await host.RunAsync("winget", args, InstallTimeout, ct);
            if (code != 0 && !output.Contains("already installed", StringComparison.OrdinalIgnoreCase))
                Log.Warn($"winget Gyan.FFmpeg saiu com {code}: {Last(output)}");
        }
        else if (Brew() is { } brew)
        {
            var (code, output) = await host.RunAsync(brew, ["install", "ffmpeg"], InstallTimeout, ct,
                new Dictionary<string, string> { ["HOMEBREW_NO_AUTO_UPDATE"] = "1", ["NONINTERACTIVE"] = "1", ["HOMEBREW_NO_ENV_HINTS"] = "1" });
            if (code != 0) Log.Warn($"brew install ffmpeg falhou: {Last(output)}");
        }
        if (!Tools.All(Has) && !host.IsWindows)
        {
            if (host.IsMac) await DownloadMacAsync(ct);
            else await DownloadLinuxAsync(ct);
        }
        return Tools.All(Has)
            ? new SetupCheck(SetupCheck.Ok, "Instalado.")
            : new SetupCheck(SetupCheck.Error, "Não consegui instalar agora (internet?). O PRMake tenta de novo sozinho.");
    }

    private async Task DownloadMacAsync(CancellationToken ct)
    {
        await host.RunAsync("mkdir", ["-p", LocalBinDir], TimeSpan.FromSeconds(10), ct);
        foreach (var tool in Tools.Where(t => !Has(t)))
        {
            var zip = Path.Combine(Path.GetTempPath(), $"prmake-{tool}-{Guid.NewGuid().ToString("N")[..8]}.zip");
            if (!await host.DownloadAsync(MacUrl(host.IsArm64, tool), zip, ct)) continue;
            try
            {
                var (code, output) = await host.RunAsync("unzip", ["-o", "-q", zip, tool, "-d", LocalBinDir], TimeSpan.FromMinutes(2), ct);
                if (code != 0)
                {
                    Log.Warn($"{tool}: não descompactei ({Last(output)})");
                    continue;
                }
                var target = Path.Combine(LocalBinDir, tool);
                await host.RunAsync("chmod", ["+x", target], TimeSpan.FromSeconds(10), ct);
                await host.RunAsync("xattr", ["-d", "com.apple.quarantine", target], TimeSpan.FromSeconds(10), ct);
            }
            finally
            {
                try { File.Delete(zip); } catch { /* temporário */ }
            }
        }
    }

    private async Task DownloadLinuxAsync(CancellationToken ct)
    {
        var archive = Path.Combine(Path.GetTempPath(), $"prmake-ffmpeg-{Guid.NewGuid().ToString("N")[..8]}.tar.xz");
        if (!await host.DownloadAsync(LinuxUrl(host.IsArm64), archive, ct)) return;
        await host.RunAsync("mkdir", ["-p", LocalBinDir], TimeSpan.FromSeconds(10), ct);
        try
        {
            // Só os dois binários (a pasta do pacote tem a versão no nome): --strip-components tira essa pasta.
            var (code, output) = await host.RunAsync("tar", ["-xJf", archive, "-C", LocalBinDir, "--strip-components=1", "--wildcards", "*/ffmpeg", "*/ffprobe"],
                TimeSpan.FromMinutes(5), ct);
            if (code != 0) Log.Warn($"ffmpeg: não descompactei ({Last(output)})");
            foreach (var tool in Tools)
                await host.RunAsync("chmod", ["+x", Path.Combine(LocalBinDir, tool)], TimeSpan.FromSeconds(10), ct);
        }
        finally
        {
            try { File.Delete(archive); } catch { /* temporário */ }
        }
    }

    /// <summary><c>prmake-agent setup ffmpeg</c> — o leitor de evidências pede na hora, quando o vídeo chega antes da instalação.</summary>
    public static async Task<int> CliAsync(string[] args)
    {
        var what = args.Length > 1 ? args[1].ToLowerInvariant() : "";
        if (what != StepId)
        {
            Console.Error.WriteLine("uso: prmake-agent setup ffmpeg");
            return 2;
        }
        var result = await new FfmpegStep(new SystemSetupHost()).RunAsync(null, CancellationToken.None);
        Console.WriteLine(result.Message);
        return result.Status == SetupCheck.Ok ? 0 : 1;
    }

    private static string Last(string output) => output.Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "";
}

/// <summary>0132: o Claude Code (instalador oficial, sem senha: vai para ~/.local/bin).</summary>
public sealed class ClaudeInstallStep(ISetupHost host, Func<string?> findClaude) : ISetupStep
{
    public string Id => "claude";
    public string Label => "Claude Code";
    public bool Automatic => true;

    public Task<SetupCheck> CheckAsync(CancellationToken ct) => Task.FromResult(findClaude() is not null
        ? new SetupCheck(SetupCheck.Ok, "Instalado.")
        : new SetupCheck(SetupCheck.Pending, "Ainda não instalado."));

    public async Task<SetupCheck> RunAsync(string? action, CancellationToken ct)
    {
        if (findClaude() is not null) return await CheckAsync(ct);
        if (host.IsWindows)
            await host.RunAsync("powershell.exe", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", "irm https://claude.ai/install.ps1 | iex"],
                TimeSpan.FromMinutes(15), ct);
        else
        {
            var script = Path.Combine(Path.GetTempPath(), "claude-install-" + Guid.NewGuid().ToString("N")[..8] + ".sh");
            if (!await host.DownloadAsync("https://claude.ai/install.sh", script, ct))
                return new SetupCheck(SetupCheck.Error, "Não consegui baixar o instalador do Claude Code. Confira a internet e tente de novo.");
            try
            {
                await host.RunAsync("bash", [script], TimeSpan.FromMinutes(15), ct);
            }
            finally
            {
                try { File.Delete(script); } catch { /* temporário */ }
            }
        }
        return findClaude() is not null
            ? new SetupCheck(SetupCheck.Ok, "Instalado.")
            : new SetupCheck(SetupCheck.Error, "A instalação do Claude Code não terminou. Clique em Tentar de novo.");
    }
}

/// <summary>0132: login da pessoa no Claude (assinatura). O botão abre a página de login do Claude no navegador.</summary>
public sealed class ClaudeLoginStep(ISetupHost host, Func<string?> findClaude) : ISetupStep
{
    public const string ActionLogin = "claude-login";
    public static readonly TimeSpan LoginTimeout = TimeSpan.FromMinutes(5);
    public string Id => "claude-login";
    public string Label => "Entrar no Claude";
    public bool Automatic => false;

    public async Task<SetupCheck> CheckAsync(CancellationToken ct)
    {
        if (findClaude() is not { } claude) return new SetupCheck(SetupCheck.Pending, "Depois de instalar o Claude Code.");
        return await LoggedInAsync(claude, ct)
            ? new SetupCheck(SetupCheck.Ok, "Você está conectado ao Claude.")
            : new SetupCheck(SetupCheck.NeedsUser, "Entre com a sua conta do Claude (abre o navegador).", ActionLogin);
    }

    public async Task<SetupCheck> RunAsync(string? action, CancellationToken ct)
    {
        if (findClaude() is not { } claude) return await CheckAsync(ct);
        if (await LoggedInAsync(claude, ct)) return await CheckAsync(ct);
        // 0132: "claude auth login" exige terminal — roda num terminal virtual (o serviço não tem um); abre o navegador.
        var psi = ClaudeLocator.StartInfo(claude, ["auth", "login", "--claudeai"]);
        await host.RunInTerminalAsync(psi.FileName, psi.ArgumentList.ToList(), LoginTimeout, ct);
        return await LoggedInAsync(claude, ct)
            ? new SetupCheck(SetupCheck.Ok, "Você está conectado ao Claude.")
            : new SetupCheck(SetupCheck.NeedsUser,
                "O login no Claude não terminou. Clique em Entrar no Claude de novo (ou abra o Claude Code no terminal e use /login).", ActionLogin);
    }

    private async Task<bool> LoggedInAsync(string claude, CancellationToken ct)
    {
        var psi = ClaudeLocator.StartInfo(claude, ["auth", "status"]);
        var (code, output) = await host.RunAsync(psi.FileName, psi.ArgumentList.ToList(), TimeSpan.FromSeconds(20), ct);
        return IsLoggedIn(code, output);
    }

    /// <summary>Mesma leitura do doctor: saída 0 e sem "not logged"/"no auth".</summary>
    public static bool IsLoggedIn(int code, string output) =>
        code == 0 && !output.Contains("not logged", StringComparison.OrdinalIgnoreCase)
                  && !output.Contains("no auth", StringComparison.OrdinalIgnoreCase)
                  && !output.Contains("\"loggedIn\": false", StringComparison.OrdinalIgnoreCase)
                  && !output.Contains("\"loggedIn\":false", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// 0132: skills, subagentes, hooks e permissões do Claude Code — a ferramenta das skills (<c>GET Skills/tool</c>) e o
/// <c>prmake-skills.sh install</c> sem perguntas, com a chave curta da pessoa (nada de chave em arquivo).
/// </summary>
public sealed class SkillsStep(ISetupHost host, Func<CancellationToken, Task<string?>> userToken,
    Func<string, CancellationToken, Task<string?>> fetchTool, Func<string?> bash) : ISetupStep
{
    public string Id => "skills";
    public string Label => "Skills do PRMake no Claude Code";
    public bool Automatic => true;

    public static string ToolPath => Path.Combine(Paths.ClaudeHome, "skills", ".prmake", "prmake-skills.sh");
    public static string MarkerSkill => Path.Combine(Paths.ClaudeHome, "skills", "analisar-bug", "SKILL.md");

    public Task<SetupCheck> CheckAsync(CancellationToken ct) => Task.FromResult(host.FileExists(ToolPath) && host.FileExists(MarkerSkill)
        ? new SetupCheck(SetupCheck.Ok, "Instaladas (atualizam sozinhas).")
        : new SetupCheck(SetupCheck.Pending, "Ainda não instaladas."));

    public async Task<SetupCheck> RunAsync(string? action, CancellationToken ct)
    {
        if (bash() is not { } sh)
            return new SetupCheck(SetupCheck.Error, host.IsWindows
                ? "Falta o Git (Git Bash). Conclua as Ferramentas da máquina e tente de novo."
                : "Falta o bash nesta máquina.");
        var token = await userToken(ct);
        if (string.IsNullOrEmpty(token))
            return new SetupCheck(SetupCheck.Error, "O PRMake não entregou a chave desta máquina. Tente de novo em instantes.");
        var tool = await fetchTool(token, ct);
        if (string.IsNullOrEmpty(tool) || !tool.StartsWith("#!", StringComparison.Ordinal))
            return new SetupCheck(SetupCheck.Error, "Não consegui baixar a ferramenta das skills do PRMake. Tente de novo.");
        Directory.CreateDirectory(Path.GetDirectoryName(ToolPath)!);
        await File.WriteAllTextAsync(ToolPath, tool.Replace("\r\n", "\n"), ct);
        if (!host.IsWindows)
            File.SetUnixFileMode(ToolPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var env = new Dictionary<string, string>
        {
            ["PRMAKE_TOKEN"] = token, ["PRMAKE_AGENT"] = "0", ["PRMAKE_GITHUB"] = "0", ["PRMAKE_NO_PROMPT"] = "1"
        };
        if (action == SkillsStepActions.DbDriver)
        {
            // 0134: só o ambiente Python da analisar-bug (o --force refaz o setup; o setup tenta outros Pythons da máquina).
            var (dbCode, dbOutput) = await host.RunAsync(sh, [ToolPath, "update", "--quiet", "--force", "analisar-bug"], TimeSpan.FromMinutes(5), ct, env);
            if (dbCode != 0) Log.Warn($"skills: componente de banco saiu com {dbCode}: {dbOutput.Split('\n').LastOrDefault()}");
            var driverOk = host.FileExists(Path.Combine(Path.GetDirectoryName(MarkerSkill)!, ".venv", host.IsWindows ? "Scripts/python.exe" : "bin/python"))
                && (await host.RunAsync(Path.Combine(Path.GetDirectoryName(MarkerSkill)!, ".venv", host.IsWindows ? "Scripts/python.exe" : "bin/python"),
                    ["-c", "import pytds"], TimeSpan.FromSeconds(30), ct)).Code == 0;
            return driverOk
                ? new SetupCheck(SetupCheck.Ok, "Componente de banco instalado. Pode testar de novo.")
                : new SetupCheck(SetupCheck.Error, FixCodes.Tag(FixCodes.DbDriverMissing,
                    "Não consegui instalar o componente de banco nesta máquina. Tente de novo (detalhes no log do executor)."));
        }
        var (code, output) = await host.RunAsync(sh, [ToolPath, "install", "--quiet"], TimeSpan.FromMinutes(15), ct, env);
        if (code != 0) Log.Warn($"skills: install saiu com {code}: {output.Split('\n').LastOrDefault()}");
        var after = await CheckAsync(ct);
        return after.Status == SetupCheck.Ok
            ? after
            : new SetupCheck(SetupCheck.Error, "A instalação das skills não terminou. Clique em Tentar de novo (detalhes no log do executor).");
    }
}

/// <summary>0132: o PRMake dentro do Claude Code (0131 — a pessoa clica em Autorizar e depois em Permitir).</summary>
public sealed class McpStep(Func<string?> findClaude, ClaudeMcp.Runner run, Func<CancellationToken, Task<ClaudeConnector.Result>> connect)
    : ISetupStep
{
    public const string ActionConnect = "claude-connect";
    public string Id => "mcp";
    public string Label => "PRMake no Claude Code";
    public bool Automatic => false;

    public async Task<SetupCheck> CheckAsync(CancellationToken ct)
    {
        if (findClaude() is null) return new SetupCheck(SetupCheck.Pending, "Depois de instalar o Claude Code.");
        var state = await ClaudeMcp.ReadAsync(run, ct);
        return state is { Mode: ClaudeMcp.ModeOAuth, Connected: true }
            ? new SetupCheck(SetupCheck.Ok, "Claude Code autorizado no PRMake.")
            : new SetupCheck(SetupCheck.NeedsUser, "Autorize o Claude Code desta máquina (abre o PRMake no navegador para você clicar em Permitir).",
                ActionConnect);
    }

    public async Task<SetupCheck> RunAsync(string? action, CancellationToken ct)
    {
        if (findClaude() is null) return await CheckAsync(ct);
        var result = await connect(ct);
        return result.Ok
            ? new SetupCheck(SetupCheck.Ok, "Claude Code autorizado no PRMake.")
            : new SetupCheck(SetupCheck.NeedsUser, result.Error ?? "A autorização não terminou. Clique em Autorizar de novo.", ActionConnect);
    }
}

/// <summary>0132: onde estão os repositórios desta máquina (o mapa da 0048), sem perguntas.</summary>
public sealed class ReposStep(ISetupHost host, Func<string?> bash) : ISetupStep
{
    public string Id => "repos";
    public string Label => "Repositórios desta máquina";
    public bool Automatic => true;

    public Task<SetupCheck> CheckAsync(CancellationToken ct)
    {
        if (host.FileExists(RepoMap.FilePath)) return Task.FromResult(new SetupCheck(SetupCheck.Ok, "Mapeados (o PRMake clona sozinho o que faltar)."));
        if (!host.FileExists(SkillsStep.ToolPath)) return Task.FromResult(new SetupCheck(SetupCheck.Pending, "Depois das skills."));
        return Task.FromResult(new SetupCheck(SetupCheck.Pending, "Ainda não mapeados."));
    }

    public async Task<SetupCheck> RunAsync(string? action, CancellationToken ct)
    {
        if (!host.FileExists(SkillsStep.ToolPath) || bash() is not { } sh) return await CheckAsync(ct);
        await host.RunAsync(sh, [SkillsStep.ToolPath, "repos", "scan", "--quiet"], TimeSpan.FromMinutes(3), ct,
            new Dictionary<string, string> { ["PRMAKE_NO_PROMPT"] = "1" });
        var after = await CheckAsync(ct);
        // Sem repositório nenhum na máquina não é erro: o executor clona sob demanda (0110).
        return after.Status == SetupCheck.Ok ? after : new SetupCheck(SetupCheck.Ok, "Nenhum clone achado: o PRMake clona sob demanda.");
    }
}

/// <summary>
/// 0132: a preparação da máquina — os passos em ordem, um de cada vez (uma execução por vez), com o estado de cada um para a
/// tela. "Tudo" roda os automáticos que não estão prontos; os que precisam da pessoa esperam o botão dela.
/// </summary>
public sealed class SetupEngine(IReadOnlyList<ISetupStep> steps)
{
    public static readonly TimeSpan RefreshEvery = TimeSpan.FromSeconds(15);

    private readonly object _gate = new();
    private readonly Dictionary<string, SetupCheck> _state = new();
    private bool _running;
    private string? _current;
    private Task? _task;
    private DateTimeOffset _checkedAt = DateTimeOffset.MinValue;

    public IReadOnlyList<ISetupStep> Steps => steps;

    public bool Running { get { lock (_gate) return _running; } }
    public Task? Current { get { lock (_gate) return _task; } }

    public sealed record StepView(string Id, string Label, SetupCheck Check, bool Optional = false);

    public IReadOnlyList<StepView> Snapshot()
    {
        lock (_gate)
            return steps.Select(s => new StepView(s.Id, s.Label,
                _current == s.Id ? new SetupCheck(SetupCheck.Running, _state.GetValueOrDefault(s.Id)?.Message ?? "Fazendo…")
                : _state.GetValueOrDefault(s.Id) ?? new SetupCheck(SetupCheck.Pending), s.Optional)).ToList();
    }

    /// <summary>Confere todos os passos (fora de uma execução; no máximo a cada 15 s, a não ser forçado).</summary>
    public async Task RefreshAsync(CancellationToken ct, bool force = false)
    {
        lock (_gate)
        {
            if (_running) return;
            if (!force && DateTimeOffset.UtcNow - _checkedAt < RefreshEvery && _state.Count == steps.Count) return;
            _checkedAt = DateTimeOffset.UtcNow;
        }
        foreach (var step in steps)
        {
            var check = await SafeAsync(() => step.CheckAsync(ct), "conferir");
            lock (_gate) _state[step.Id] = check;
        }
    }

    /// <summary>Começa em segundo plano: um passo (com a ação dele) ou, sem passo, todos os automáticos. false = já há uma andando.</summary>
    public bool TryStart(string? stepId, string? action, out string? error)
    {
        error = null;
        ISetupStep? only = null;
        if (stepId is not null && (only = steps.FirstOrDefault(s => s.Id == stepId)) is null)
        {
            error = "passo desconhecido";
            return false;
        }
        lock (_gate)
        {
            if (_running)
            {
                error = "A preparação já está andando.";
                return false;
            }
            _running = true;
            var act = action ?? (only is not null ? _state.GetValueOrDefault(only.Id)?.Action : null);
            _task = Task.Run(() => only is null ? RunAllCoreAsync(CancellationToken.None) : RunOneCoreAsync(only, act, CancellationToken.None));
        }
        return true;
    }

    /// <summary>
    /// Um passo automático em segundo plano (ex.: o leitor de vídeos a cada partida do executor): confere e, se faltar, faz —
    /// sem disputar com uma preparação que já esteja andando.
    /// </summary>
    public async Task EnsureAsync(string id, CancellationToken ct)
    {
        if (steps.FirstOrDefault(s => s.Id == id) is not { Automatic: true } step) return;
        var check = await SafeAsync(() => step.CheckAsync(ct), "conferir");
        lock (_gate)
        {
            _state[step.Id] = check;
            if (check.Status is SetupCheck.Ok or SetupCheck.NeedsUser || _running) return;
            _running = true;
        }
        try
        {
            await RunStepAsync(step, null, ct);
        }
        finally
        {
            Finish();
        }
    }

    /// <summary>Roda os automáticos agora (no serviço, logo depois do Permitir) e espera terminar.</summary>
    public async Task RunAllAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (_running) return;
            _running = true;
        }
        await RunAllCoreAsync(ct);
    }

    private async Task RunAllCoreAsync(CancellationToken ct)
    {
        try
        {
            foreach (var step in steps)
            {
                var check = await SafeAsync(() => step.CheckAsync(ct), "conferir");
                lock (_gate) _state[step.Id] = check;
                if (!step.Automatic || check.Status is SetupCheck.Ok or SetupCheck.NeedsUser) continue;
                await RunStepAsync(step, null, ct);
            }
        }
        finally
        {
            Finish();
        }
    }

    private async Task RunOneCoreAsync(ISetupStep step, string? action, CancellationToken ct)
    {
        try
        {
            await RunStepAsync(step, action, ct);
            // O que depende dele pode ter mudado (ex.: Claude instalado → login e MCP agora dá para conferir).
            foreach (var other in steps.Where(s => s.Id != step.Id))
            {
                var check = await SafeAsync(() => other.CheckAsync(ct), "conferir");
                lock (_gate) _state[other.Id] = check;
            }
        }
        finally
        {
            Finish();
        }
    }

    private async Task RunStepAsync(ISetupStep step, string? action, CancellationToken ct)
    {
        lock (_gate) _current = step.Id;
        Log.Info($"preparação: {step.Label}…");
        var result = await SafeAsync(() => step.RunAsync(action, ct), "fazer");
        lock (_gate)
        {
            _state[step.Id] = result;
            _current = null;
        }
        Log.Info($"preparação: {step.Label} → {result.Status}{(result.Message is { } m ? " (" + m + ")" : "")}");
    }

    private void Finish()
    {
        lock (_gate)
        {
            _running = false;
            _current = null;
            _checkedAt = DateTimeOffset.UtcNow;
        }
    }

    private static async Task<SetupCheck> SafeAsync(Func<Task<SetupCheck>> work, string what)
    {
        try
        {
            return await work();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Warn($"preparação: não consegui {what} ({e.Message})");
            return new SetupCheck(SetupCheck.Error, "Algo deu errado aqui. Clique em Tentar de novo (detalhes no log do executor).");
        }
    }

    /// <summary>Os passos de verdade desta máquina.</summary>
    public static SetupEngine ForMachine(AgentConfig config, PrmakeClient client)
    {
        var host = new SystemSetupHost();
        string? Claude() => ClaudeLocator.Find(config);
        string? Bash() => Shell.Bash();
        var run = ClaudeMcp.DefaultRunner(config);
        var apiBase = ConfigStore.ResolveApiBase(config);
        async Task<string?> Token(CancellationToken ct) => (await UserTokens.GetAsync(config, ct, client))?.Token;
        async Task<string?> Tool(string token, CancellationToken ct)
        {
            using var user = new PrmakeClient(apiBase, token, TimeSpan.FromSeconds(60));
            return await user.GetTextAsync("Skills/tool", ct);
        }
        return new SetupEngine([
            new DepsStep(host),
            new ClaudeInstallStep(host, Claude),
            new ClaudeLoginStep(host, Claude),
            new SkillsStep(host, Token, Tool, Bash),
            new McpStep(Claude, run, ct => new ClaudeConnector(config, run, client.ClaudeKeyAsync, ClaudeMcp.TerminalRunner(config)).ConnectAsync(_ => { }, ct)),
            new ReposStep(host, Bash),
            new AwsCliStep(host),
            new FfmpegStep(host)
        ]);
    }
}

/// <summary>
/// 0132: propósito <c>setup</c> do <see cref="LocalChannel"/> — a lista "Preparando esta máquina" dos Primeiros passos.
/// <list type="bullet">
/// <item><c>GET status</c> → <c>{running, steps:[{id, label, status, message, action}]}</c></item>
/// <item><c>POST run {step?}</c> → sem passo: tudo o que dá sem a pessoa; com passo: ele (e a ação que ele pede — Entrar no
/// Claude, Autorizar, ferramentas da Apple). 409 se já houver uma execução andando.</item>
/// </list>
/// </summary>
public sealed class SetupLocal(SetupEngine engine, FixRunner? fixes = null) : ILocalFeature
{
    public const string PurposeName = "setup";
    public string Purpose => PurposeName;

    private readonly FixRunner _fixes = fixes ?? new FixRunner(engine);

    public async Task<LocalResponse> HandleAsync(LocalRequest request, CancellationToken ct) => (request.Method, request.Action) switch
    {
        ("GET", "status") => await StatusAsync(ct),
        ("POST", "run") => Run(request.Body),
        // 0134: correção sugerida — aplica pelo código e acompanha.
        ("POST", "fix") => Fix(request.Body),
        ("GET", var a) when a.StartsWith("fix/", StringComparison.Ordinal) => FixState(a[4..]),
        _ => LocalResponse.Error(404, "ação desconhecida")
    };

    private LocalResponse Fix(string body)
    {
        string? code = null;
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("code", out var c)
                && c.ValueKind == JsonValueKind.String)
                code = c.GetString();
        }
        catch (JsonException)
        {
            return LocalResponse.Error(400, "corpo inválido");
        }
        if (string.IsNullOrWhiteSpace(code)) return LocalResponse.Error(400, "informe o código da correção");
        if (!_fixes.TryStart(code, out var error))
            return error == "desconhecido"
                ? LocalResponse.Error(404, "este executor não conhece esta correção — atualize o executor")
                : LocalResponse.Error(409, "outra correção ou a preparação já está andando — espere terminar");
        return LocalResponse.Json(200, w => w.WriteBoolean("started", true));
    }

    private LocalResponse FixState(string code)
    {
        if (FixCatalog.Resolve(code) is null) return LocalResponse.Error(404, "correção desconhecida");
        var state = _fixes.State(code);
        return LocalResponse.Json(200, w => FixRunner.Write(w, state));
    }

    private async Task<LocalResponse> StatusAsync(CancellationToken ct)
    {
        await engine.RefreshAsync(ct);
        var running = engine.Running;
        var steps = engine.Snapshot();
        return LocalResponse.Json(200, w =>
        {
            w.WriteBoolean("running", running);
            w.WriteStartArray("steps");
            foreach (var s in steps)
            {
                w.WriteStartObject();
                w.WriteString("id", s.Id);
                w.WriteString("label", s.Label);
                w.WriteString("status", s.Check.Status);
                if (s.Check.Message is { } m) w.WriteString("message", m);
                if (s.Check.Action is { } a) w.WriteString("action", a);
                if (s.Optional) w.WriteBoolean("optional", true);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        });
    }

    private LocalResponse Run(string body)
    {
        string? step = null, action = null;
        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    if (doc.RootElement.TryGetProperty("step", out var s) && s.ValueKind == JsonValueKind.String) step = s.GetString();
                    if (doc.RootElement.TryGetProperty("action", out var a) && a.ValueKind == JsonValueKind.String) action = a.GetString();
                }
            }
            catch (JsonException)
            {
                return LocalResponse.Error(400, "corpo inválido");
            }
        }
        if (!engine.TryStart(string.IsNullOrWhiteSpace(step) ? null : step, action, out var error))
            return LocalResponse.Error(error == "passo desconhecido" ? 404 : 409, error ?? "não deu");
        return LocalResponse.Json(200, w => w.WriteBoolean("started", true));
    }
}
