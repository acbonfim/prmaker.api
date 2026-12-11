using System.Net;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cime.ExecutionAgent;

/// <summary>0132: pedido de pareamento (<c>POST /pair/start</c>, anônimo).</summary>
public sealed class PairStartRequest
{
    public string Host { get; set; } = string.Empty;
    public string? Name { get; set; }
    public string? Os { get; set; }
    public string? Arch { get; set; }
    public string? AgentVersion { get; set; }
}

public sealed class PairStartResponse
{
    public string PairingId { get; set; } = string.Empty;
    public string DeviceSecret { get; set; } = string.Empty;
    public string UserCode { get; set; } = string.Empty;
    public string VerificationUrl { get; set; } = string.Empty;
    public int ExpiresIn { get; set; } = 900;
    public int Interval { get; set; } = 3;
}

public sealed class PairPollRequest
{
    public string PairingId { get; set; } = string.Empty;
    public string DeviceSecret { get; set; } = string.Empty;
}

/// <summary>Resposta do <c>POST /pair/poll</c>: pending (202), approved (200, uma vez só), denied/expired/used (410).</summary>
public sealed class PairPollResponse
{
    public string Status { get; set; } = string.Empty;
    public WorkerInfo? Worker { get; set; }
    public string? Token { get; set; }
    public string? ApiBase { get; set; }
    public List<string>? LiveViewOrigins { get; set; }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(PairStartRequest))]
[JsonSerializable(typeof(PairStartResponse))]
[JsonSerializable(typeof(PairPollRequest))]
[JsonSerializable(typeof(PairPollResponse))]
public partial class PairJson : JsonSerializerContext;

/// <summary>As duas rotas anônimas do pareamento (trocável nos testes).</summary>
public interface IPairApi
{
    Task<PairStartResponse> StartAsync(PairStartRequest request, CancellationToken ct);
    /// <summary>Código HTTP + corpo (202 aguardando, 200 aprovado, 410 negado/vencido/usado, 429 devagar).</summary>
    Task<(int Status, PairPollResponse? Body)> PollAsync(PairPollRequest request, CancellationToken ct);
}

/// <summary>Cliente anônimo do pareamento (sem chave nenhuma — é para isso que ele existe).</summary>
public sealed class PairHttpApi(string origin) : IPairApi, IDisposable
{
    private readonly HttpClient _http = CreateClient(origin);

    private static HttpClient CreateClient(string origin)
    {
        var http = new HttpClient { BaseAddress = new Uri(origin.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"prmake-agent/{Agent.Version}");
        return http;
    }

    public async Task<PairStartResponse> StartAsync(PairStartRequest request, CancellationToken ct)
    {
        using var response = await _http.PostAsJsonAsync("pair/start", request, PairJson.Default.PairStartRequest, ct);
        if (!response.IsSuccessStatusCode)
            throw new PrmakeException(response.StatusCode, response.StatusCode == HttpStatusCode.TooManyRequests
                ? "muitas tentativas de conectar daqui — espere alguns minutos e rode de novo"
                : $"o PRMake recusou o pedido de conexão (HTTP {(int)response.StatusCode})");
        return await response.Content.ReadFromJsonAsync(PairJson.Default.PairStartResponse, ct)
               ?? throw new InvalidOperationException("resposta vazia do PRMake");
    }

    public async Task<(int Status, PairPollResponse? Body)> PollAsync(PairPollRequest request, CancellationToken ct)
    {
        using var response = await _http.PostAsJsonAsync("pair/poll", request, PairJson.Default.PairPollRequest, ct);
        PairPollResponse? body = null;
        try
        {
            if (response.Content.Headers.ContentLength is not 0)
                body = await response.Content.ReadFromJsonAsync(PairJson.Default.PairPollResponse, ct);
        }
        catch (JsonException)
        {
            body = null;
        }
        return ((int)response.StatusCode, body);
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>
/// 0132: conectar esta máquina à conta pela tela "Permitir" (como o login de TV): pede um pareamento, mostra o código no
/// terminal, abre o navegador na página do PRMake e espera a pessoa clicar em Permitir. Nenhuma chave passa pelo terminal.
/// </summary>
public static class Pairing
{
    public static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(15);

    /// <summary>Resultado: 0 conectado, 3 negado/vencido/sem resposta.</summary>
    public sealed record Outcome(int ExitCode, string Message);

    /// <summary>Origem da API (sem <c>/api/v1</c>) e a base com ela.</summary>
    public static string OriginOf(string apiOrBase)
    {
        var b = apiOrBase.Trim().TrimEnd('/');
        var i = b.IndexOf("/api/v", StringComparison.OrdinalIgnoreCase);
        return i >= 0 ? b[..i] : b;
    }

    public static string ApiBaseOf(string origin) => OriginOf(origin) + "/api/v1";

    /// <summary>Nome amigável da máquina (o que a pessoa reconhece na tela do Permitir).</summary>
    public static async Task<string> FriendlyNameAsync()
    {
        if (Paths.IsMac)
        {
            var (code, output) = await Shell.RunAsync("scutil", ["--get", "ComputerName"], timeout: TimeSpan.FromSeconds(5));
            if (code == 0 && output.Trim() is { Length: > 0 } n) return n.Trim();
        }
        if (Paths.IsWindows && Environment.GetEnvironmentVariable("COMPUTERNAME") is { Length: > 0 } c) return c;
        return Paths.HostName;
    }

    public static string Arch => RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();

    public static string OsName => Paths.IsMac ? "macOS" : Paths.IsWindows ? "Windows" : OperatingSystem.IsLinux() ? "Linux" : RuntimeInformation.OSDescription;

    /// <summary>
    /// O laço do pareamento (puro o bastante para testar): pede, mostra, abre o navegador, espera. Aprovado → grava a
    /// credencial na config (e marca a preparação automática para quando o serviço subir).
    /// </summary>
    public static async Task<Outcome> RunAsync(AgentConfig config, string origin, IPairApi api, PairStartRequest request,
        Func<string, bool>? openBrowser, Action<string> print, Func<TimeSpan, CancellationToken, Task>? delay = null,
        TimeProvider? time = null, CancellationToken ct = default)
    {
        delay ??= Task.Delay;
        time ??= TimeProvider.System;
        var start = await api.StartAsync(request, ct);
        var deadline = time.GetUtcNow() + TimeSpan.FromSeconds(Math.Min(start.ExpiresIn > 0 ? start.ExpiresIn : 900, MaxWait.TotalSeconds));

        print("");
        print("  ┌──────────────────────────────────────────────┐");
        print($"  │   Confirme no navegador o código  {start.UserCode,-11}│");
        print("  └──────────────────────────────────────────────┘");
        print("");
        var opened = openBrowser?.Invoke(start.VerificationUrl) == true;
        print(opened
            ? "  Abrimos o PRMake no navegador: confira o código e clique em Permitir."
            : "  Abra este endereço no navegador, confira o código e clique em Permitir:");
        print($"  {start.VerificationUrl}");
        print("");
        print("  Esperando o Permitir… (Ctrl+C cancela)");

        var interval = TimeSpan.FromSeconds(Math.Clamp(start.Interval, 1, 30));
        var poll = new PairPollRequest { PairingId = start.PairingId, DeviceSecret = start.DeviceSecret };
        while (time.GetUtcNow() < deadline)
        {
            await delay(interval, ct);
            int status;
            PairPollResponse? body;
            try
            {
                (status, body) = await api.PollAsync(poll, ct);
            }
            catch (HttpRequestException)
            {
                continue; // rede oscilou: tenta de novo no próximo intervalo
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                continue;
            }
            if (status == 200 && body is { Token.Length: > 0 })
            {
                Apply(config, origin, body);
                ConfigStore.Save(config);
                var name = body.Worker?.Name is { Length: > 0 } n ? n : config.Name;
                return new Outcome(0, $"Pronto! Esta máquina ({name}) está conectada ao seu PRMake.");
            }
            if (status == 429) interval += TimeSpan.FromSeconds(5);
            else if (status == 410 || body?.Status is "denied" or "expired" or "used")
                return new Outcome(3, (body?.Status ?? "expired") switch
                {
                    "denied" => "A conexão foi negada na tela do PRMake. Se foi engano, rode o comando de novo.",
                    "used" => "Este pedido de conexão já foi usado. Rode o comando de novo.",
                    _ => "O pedido de conexão venceu. Rode o comando de novo e clique em Permitir no navegador."
                });
            else if (status is >= 400 and not 408 and < 500 && status != 404)
                return new Outcome(3, $"O PRMake recusou a conexão (HTTP {status}). Rode o comando de novo.");
        }
        return new Outcome(3, "Não recebemos o Permitir a tempo. Rode o comando de novo e clique em Permitir no navegador.");
    }

    /// <summary>Grava o que o Permitir devolveu: credencial, executor, base da API, origens da tela e a preparação pendente.</summary>
    public static void Apply(AgentConfig config, string origin, PairPollResponse body)
    {
        config.Token = body.Token;
        if (body.Worker is { } w)
        {
            config.WorkerId = w.Id;
            if (!string.IsNullOrWhiteSpace(w.Name)) config.Name = w.Name;
        }
        config.ApiBase = body.ApiBase is { Length: > 0 } b ? b.TrimEnd('/') : ApiBaseOf(origin);
        foreach (var o in body.LiveViewOrigins ?? [])
        {
            var clean = o.Trim().TrimEnd('/');
            if (clean.Length > 0 && !config.LiveViewOrigins.Contains(clean, StringComparer.OrdinalIgnoreCase))
                config.LiveViewOrigins.Add(clean);
        }
        config.SetupPending = true;
        // Máquina nova: nada da chave da máquina anterior (0130/0131) vale aqui.
        config.McpKeyId = null;
        config.McpKeyIssuedAt = null;
        config.McpKeyExpiresAt = null;
    }

    /// <summary>Abre o navegador padrão (false = não deu: a pessoa copia o endereço do terminal).</summary>
    public static bool OpenBrowser(string url)
    {
        try
        {
            var (file, args) = Paths.IsMac ? ("open", new[] { url })
                : Paths.IsWindows ? ("cmd.exe", new[] { "/c", "start", "", url })
                : ("xdg-open", new[] { url });
            if (!Paths.IsMac && !Paths.IsWindows && Shell.Which("xdg-open") is null) return false;
            var psi = new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = System.Diagnostics.Process.Start(psi);
            return p is not null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary><c>prmake-agent pair [--api URL] [--no-browser]</c>: 0 conectado (ou já estava), 3 não conectou.</summary>
    public static async Task<int> CliAsync(string[] args)
    {
        Log.Console = false;
        string? Option(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        var config = ConfigStore.Load();
        var origin = OriginOf(Option("--api") ?? Environment.GetEnvironmentVariable("PRMAKE_API_BASE") ?? config.ApiBase);

        if (config.Token is { Length: > 0 } && config.WorkerId is not null)
        {
            try
            {
                using var client = new PrmakeClient(ApiBaseOf(origin), config.Token, TimeSpan.FromSeconds(20));
                var me = await client.MeAsync(CancellationToken.None);
                if (!string.Equals(me.Status, "revoked", StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine($"Esta máquina já está conectada ao PRMake ({me.Name}).");
                    return 0;
                }
            }
            catch (PrmakeException e) when (e.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                // credencial revogada ou vencida: conecta de novo
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"Não consegui falar com o PRMake agora ({e.Message}). Confira a internet e rode de novo.");
                return 3;
            }
        }

        using var api = new PairHttpApi(origin);
        var request = new PairStartRequest
        {
            Host = Paths.HostName,
            Name = await FriendlyNameAsync(),
            Os = OsName,
            Arch = Arch,
            AgentVersion = Agent.Version
        };
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        try
        {
            var outcome = await RunAsync(config, origin, api, request, args.Contains("--no-browser") ? null : OpenBrowser,
                Console.WriteLine, ct: stop.Token);
            (outcome.ExitCode == 0 ? Console.Out : Console.Error).WriteLine(outcome.Message);
            return outcome.ExitCode;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Cancelado.");
            return 3;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Não consegui conectar esta máquina: {e.Message}");
            return 3;
        }
    }
}
