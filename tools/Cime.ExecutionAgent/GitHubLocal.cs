using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cime.ExecutionAgent;

/// <summary>
/// 0108 (caminho B): "Usar o GitHub desta máquina" — propósito <c>github</c> do <see cref="LocalChannel"/>.
/// <list type="bullet">
/// <item><c>GET status</c> → <c>{installed, version, loggedIn, login, login: {state, code, url}}</c>.</item>
/// <item><c>POST use</c> → lê <c>gh auth token</c> e manda DIRETO para a API (<c>POST ExecutionWorker/github-token</c>, com a
/// credencial do executor e o token local de quem pediu) — o token nunca passa pelo navegador; a resposta é a da API
/// (login, acesso à organização), sem o token.</item>
/// <item><c>POST login</c> → só com o gh NÃO logado: <c>gh auth login --web</c> (não interativo) e devolve o código de uso
/// único e o link <c>github.com/login/device</c>; <c>GET login</c> acompanha.</item>
/// </list>
/// Nunca troca o login de quem já está logado no gh nem mexe no git global (o login não interativo, sem
/// <c>--git-protocol</c>, não configura o git).
/// </summary>
public sealed partial class GitHubLocal(IGitHubTokenSink sink, GitHubLocal.GhRunner? runner = null, Func<string?>? findGh = null) : ILocalFeature
{
    public delegate Task<(int Code, string Output)> GhRunner(string gh, string[] args, TimeSpan timeout, CancellationToken ct);

    public const string Host = "github.com";
    private static readonly TimeSpan LoginTimeout = TimeSpan.FromMinutes(15);

    private readonly GhRunner _run = runner ?? DefaultRun;
    private readonly Func<string?> _findGh = findGh ?? FindGh;
    private readonly object _gate = new();
    private LoginFlow? _login;

    public string Purpose => "github";

    public async Task<LocalResponse> HandleAsync(LocalRequest request, CancellationToken ct) => (request.Method, request.Action) switch
    {
        ("GET", "status") => await StatusAsync(ct),
        ("POST", "use") => await UseAsync(request.Token, ct),
        ("POST", "login") => await StartLoginAsync(ct),
        ("GET", "login") => LoginState(),
        _ => LocalResponse.Error(404, "ação desconhecida")
    };

    private async Task<LocalResponse> StatusAsync(CancellationToken ct)
    {
        var gh = _findGh();
        if (gh is null)
            return LocalResponse.Json(200, w =>
            {
                w.WriteBoolean("installed", false);
                w.WriteBoolean("loggedIn", false);
                WriteLogin(w);
            });
        var version = await _run(gh, ["--version"], TimeSpan.FromSeconds(10), ct);
        var token = await _run(gh, ["auth", "token", "--hostname", Host], TimeSpan.FromSeconds(10), ct);
        var loggedIn = token.Code == 0 && ExtractToken(token.Output) is not null;
        string? login = null;
        if (loggedIn)
        {
            var user = await _run(gh, ["api", "user", "--hostname", Host, "--jq", ".login"], TimeSpan.FromSeconds(15), ct);
            if (user.Code == 0)
                login = user.Output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => LoginRegex().IsMatch(l));
        }
        return LocalResponse.Json(200, w =>
        {
            w.WriteBoolean("installed", true);
            w.WriteString("version", ParseVersion(version.Output));
            w.WriteBoolean("loggedIn", loggedIn);
            w.WriteString("login", login);
            w.WriteString("host", Host);
            WriteLogin(w);
        });
    }

    private async Task<LocalResponse> UseAsync(string localToken, CancellationToken ct)
    {
        var gh = _findGh();
        if (gh is null) return LocalResponse.Error(409, "GitHub CLI (gh) não instalado nesta máquina");
        var token = await _run(gh, ["auth", "token", "--hostname", Host], TimeSpan.FromSeconds(10), ct);
        if (token.Code != 0 || ExtractToken(token.Output) is not { } value)
            return LocalResponse.Error(409, "o gh desta máquina não está logado no github.com");
        Log.Info("canal local: token do gh entregue à API (caminho B)");
        return await sink.SendGitHubTokenAsync(value, localToken, ct);
    }

    private async Task<LocalResponse> StartLoginAsync(CancellationToken ct)
    {
        var gh = _findGh();
        if (gh is null) return LocalResponse.Error(409, "GitHub CLI (gh) não instalado nesta máquina");
        // Já logado: nunca troca a conta de quem usa o gh (use "Usar o GitHub desta máquina").
        var token = await _run(gh, ["auth", "token", "--hostname", Host], TimeSpan.FromSeconds(10), ct);
        if (token.Code == 0 && ExtractToken(token.Output) is not null)
            return LocalResponse.Error(409, "o gh desta máquina já está logado — use a conta dele");
        LoginFlow flow;
        lock (_gate)
        {
            if (_login is { State: "waiting" } running)
                return LoginJson(running);
            flow = _login = new LoginFlow();
        }
        _ = Task.Run(() => RunLoginAsync(gh, flow));
        // Espera o código aparecer (o gh pede o device code ao GitHub primeiro).
        await Task.WhenAny(flow.CodeReady.Task, Task.Delay(TimeSpan.FromSeconds(20), ct));
        return LoginJson(flow);
    }

    private LocalResponse LoginState()
    {
        lock (_gate)
            return _login is null ? LocalResponse.Json(200, w => w.WriteString("state", "idle")) : LoginJson(_login);
    }

    private void WriteLogin(Utf8JsonWriter w)
    {
        LoginFlow? flow;
        lock (_gate) flow = _login;
        if (flow is null) return;
        w.WriteStartObject("loginFlow");
        WriteFlow(w, flow);
        w.WriteEndObject();
    }

    private static LocalResponse LoginJson(LoginFlow flow) => LocalResponse.Json(200, w => WriteFlow(w, flow));

    private static void WriteFlow(Utf8JsonWriter w, LoginFlow flow)
    {
        w.WriteString("state", flow.State);
        w.WriteString("code", flow.Code);
        w.WriteString("url", flow.Url);
        w.WriteString("error", flow.Error);
    }

    /// <summary>gh auth login --web sem terminal: lê o código e o link da saída e espera a pessoa autorizar (até 15 min).</summary>
    private async Task RunLoginAsync(string gh, LoginFlow flow)
    {
        var psi = new ProcessStartInfo(gh)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var a in new[] { "auth", "login", "--web", "--hostname", Host }) psi.ArgumentList.Add(a);
        psi.Environment["NO_COLOR"] = "1";
        try
        {
            using var p = new Process { StartInfo = psi };
            p.Start();
            p.StandardInput.Close(); // sem terminal: o gh não pergunta nada (e não configura o git)
            var output = new StringBuilder();
            void OnLine(string? line)
            {
                if (line is null) return;
                lock (output) output.AppendLine(line);
                if (ParseDeviceCode(line) is { } code) flow.Code = code;
                if (ParseDeviceUrl(line) is { } url) flow.Url = url;
                if (flow.Code is not null) flow.CodeReady.TrySetResult();
            }
            p.OutputDataReceived += (_, e) => OnLine(e.Data);
            p.ErrorDataReceived += (_, e) => OnLine(e.Data);
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            using var timeout = new CancellationTokenSource(LoginTimeout);
            try
            {
                await p.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(entireProcessTree: true); } catch { /* já saiu */ }
                flow.Finish("failed", "o código expirou sem autorização — tente de novo");
                return;
            }
            if (p.ExitCode == 0)
                flow.Finish("done", null);
            else
            {
                string text;
                lock (output) text = output.ToString();
                flow.Finish("failed", FirstErrorLine(text) ?? $"gh auth login terminou com código {p.ExitCode}");
            }
        }
        catch (Exception e)
        {
            flow.Finish("failed", e.Message);
        }
    }

    // ── ajudantes (públicos para os testes) ─────────────────────────────────────────────────────────────

    public static string? ParseDeviceCode(string line) =>
        DeviceCodeRegex().Match(line) is { Success: true } m ? m.Groups[1].Value : null;

    public static string? ParseDeviceUrl(string line) =>
        DeviceUrlRegex().Match(line) is { Success: true } m ? m.Value : null;

    /// <summary>Token na saída do <c>gh auth token</c> (primeira linha sem espaço e com tamanho de token; avisos ficam de fora).</summary>
    public static string? ExtractToken(string output) =>
        output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length is >= 20 and <= 400 && !l.Any(char.IsWhiteSpace) && TokenRegex().IsMatch(l));

    [GeneratedRegex(@"^[A-Za-z0-9_\-.]+$")]
    private static partial Regex TokenRegex();

    public static string? ParseVersion(string output) =>
        VersionRegex().Match(output) is { Success: true } m ? m.Groups[1].Value : null;

    private static string? FirstErrorLine(string text) =>
        text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.Contains("one-time code") && !l.Contains("login/device")) is { } l
            ? (l.Length > 200 ? l[..200] : l)
            : null;

    [GeneratedRegex(@"one-time code:\s*([A-Z0-9]{4}-[A-Z0-9]{4})", RegexOptions.IgnoreCase)]
    private static partial Regex DeviceCodeRegex();

    [GeneratedRegex(@"https://[^\s]+/login/device")]
    private static partial Regex DeviceUrlRegex();

    [GeneratedRegex(@"gh version (\d+\.\d+\.\d+)")]
    private static partial Regex VersionRegex();

    [GeneratedRegex(@"^[A-Za-z0-9-]{1,39}$")]
    private static partial Regex LoginRegex();

    /// <summary>gh da máquina: PATH do serviço e os lugares de instalação comuns (o serviço não tem o PATH do terminal).</summary>
    public static string? FindGh()
    {
        if (Shell.Which("gh") is { } found) return found;
        var candidates = Paths.IsWindows
            ? new[]
            {
                Path.Combine(Environment.GetEnvironmentVariable("ProgramFiles") ?? @"C:\Program Files", "GitHub CLI", "gh.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "GitHub CLI", "gh.exe")
            }
            : ["/opt/homebrew/bin/gh", "/usr/local/bin/gh", "/usr/bin/gh", "/home/linuxbrew/.linuxbrew/bin/gh"];
        return candidates.FirstOrDefault(File.Exists);
    }

    private static Task<(int Code, string Output)> DefaultRun(string gh, string[] args, TimeSpan timeout, CancellationToken ct) =>
        Shell.RunAsync(gh, args, timeout: timeout, ct: ct, env: new Dictionary<string, string> { ["GH_PROMPT_DISABLED"] = "1", ["NO_COLOR"] = "1" });

    private sealed class LoginFlow
    {
        public volatile string State = "waiting";
        public volatile string? Code;
        public volatile string? Url;
        public volatile string? Error;
        public readonly TaskCompletionSource CodeReady = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Finish(string state, string? error)
        {
            Error = error;
            State = state;
            CodeReady.TrySetResult();
        }
    }
}

/// <summary>Entrega o token do gh à API (PrmakeClient) e devolve a resposta dela para a tela.</summary>
public interface IGitHubTokenSink
{
    Task<LocalResponse> SendGitHubTokenAsync(string token, string localToken, CancellationToken ct);
}
