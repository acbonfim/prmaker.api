using System.Net;
using System.Text;
using System.Text.Json;

namespace Cime.ExecutionAgent;

/// <summary>0130: leitura do JWT sem validar (a validação é do servidor) — <c>kid</c>, <c>iat</c> e <c>exp</c>.</summary>
public static class JwtInfo
{
    /// <summary>Formato novo (com <c>kid</c> no cabeçalho)? Sem <c>kid</c> = chave antiga, sem validade.</summary>
    public static bool HasKid(string? jwt)
    {
        using var header = Part(jwt, 0);
        return header is not null && header.RootElement.TryGetProperty("kid", out var kid) && kid.ValueKind == JsonValueKind.String
               && kid.GetString() is { Length: > 0 };
    }

    public static DateTimeOffset? IssuedAt(string? jwt) => Seconds(jwt, "iat");
    public static DateTimeOffset? Expires(string? jwt) => Seconds(jwt, "exp");

    /// <summary>Chave antiga (troca pelo formato novo) ou já passou da metade da validade.</summary>
    public static bool NeedsRenewal(string? jwt, DateTimeOffset now)
    {
        using (var header = Part(jwt, 0))
            if (header is null) return false; // não é JWT: nada a renovar (o servidor recusa)
        if (!HasKid(jwt)) return true;
        return Expires(jwt) is { } exp && IssuedAt(jwt) is { } iat && exp > iat && now >= iat + (exp - iat) / 2;
    }

    private static DateTimeOffset? Seconds(string? jwt, string claim)
    {
        using var payload = Part(jwt, 1);
        return payload is not null && payload.RootElement.TryGetProperty(claim, out var v) && v.TryGetInt64(out var s)
            ? DateTimeOffset.FromUnixTimeSeconds(s)
            : null;
    }

    private static JsonDocument? Part(string? jwt, int index)
    {
        var parts = jwt?.Trim().Split('.');
        if (parts is not { Length: >= 2 }) return null;
        try
        {
            var b64 = parts[index].Replace('-', '+').Replace('_', '/');
            b64 = b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=');
            return JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(b64)));
        }
        catch (Exception e) when (e is FormatException or JsonException or ArgumentException)
        {
            return null;
        }
    }
}

public sealed class AccessTokenResponse
{
    public Guid? Id { get; set; }
    public string Token { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; set; }
}

public sealed class UserTokenRequest
{
    public Guid? RequestId { get; set; }
}

public sealed class ClaudeKeyRequest
{
    public Guid? PreviousId { get; set; }
}

/// <summary>
/// 0130: a credencial do executor tem validade (30 dias). A antiga (sem <c>kid</c>) é trocada pelo formato novo e a nova é
/// renovada depois da metade da validade. A anterior ainda vale 10 min no servidor, então pedidos em andamento seguem.
/// Servidor antigo (404/405) ou falha de rede: tenta de novo mais tarde — nunca entra no modo "revogado" por isso.
/// </summary>
public static class CredentialKeeper
{
    private static DateTimeOffset _nextTry = DateTimeOffset.MinValue;

    public static async Task<bool> EnsureFreshAsync(AgentConfig config, PrmakeClient client, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        if (config.Token is null || now < _nextTry || !JwtInfo.NeedsRenewal(config.Token, now)) return false;
        var legacy = !JwtInfo.HasKid(config.Token);
        try
        {
            var renewed = await client.RenewCredentialAsync(ct);
            if (renewed is null || string.IsNullOrWhiteSpace(renewed.Token)) return false;
            config.Token = renewed.Token;
            ConfigStore.Save(config);
            client.UpdateToken(renewed.Token);
            Log.Info(legacy
                ? $"credencial do executor trocada pelo formato com validade (vale até {renewed.ExpiresAt.ToLocalTime():dd/MM/yyyy})"
                : $"credencial do executor renovada (vale até {renewed.ExpiresAt.ToLocalTime():dd/MM/yyyy})");
            return true;
        }
        catch (PrmakeException e) when (e.Status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
        {
            _nextTry = now.AddHours(1); // PRMake ainda sem a 0130
        }
        catch (PrmakeException e) when (e.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            _nextTry = now.AddMinutes(10);
            Log.Warn($"renovação da credencial do executor recusada ({e.Message}) — nova tentativa em 10 min");
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            _nextTry = now.AddMinutes(5);
            Log.Warn($"renovação da credencial do executor falhou ({e.Message}) — nova tentativa em 5 min");
        }
        return false;
    }
}

/// <summary>
/// 0130: chave curta da pessoa para as skills (<c>prmake-agent token</c>) — pedida com a credencial do executor e guardada em
/// <c>~/.prmake-agent/user-token.json</c> (só o dono lê) até 5 min antes de vencer. Substitui o <c>prmake-token.txt</c>.
/// </summary>
public static class UserTokens
{
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan CliTimeout = TimeSpan.FromSeconds(10);
    public static string CacheFile => Path.Combine(Paths.Root, "user-token.json");

    public static AccessTokenResponse? Cached(DateTimeOffset? now = null)
    {
        try
        {
            if (!File.Exists(CacheFile)) return null;
            var cached = JsonSerializer.Deserialize(File.ReadAllText(CacheFile), AgentJson.Default.AccessTokenResponse);
            return cached is { Token.Length: > 0 } && cached.ExpiresAt - (now ?? DateTimeOffset.UtcNow) > Margin ? cached : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static async Task<AccessTokenResponse?> GetAsync(AgentConfig config, CancellationToken ct, PrmakeClient? client = null)
    {
        if (Cached() is { } cached) return cached;
        if (config.Token is null) return null;
        var own = client is null ? new PrmakeClient(ConfigStore.ResolveApiBase(config), config.Token, CliTimeout) : null;
        try
        {
            var fresh = await (client ?? own!).UserTokenAsync(null, ct);
            if (fresh is null || string.IsNullOrWhiteSpace(fresh.Token)) return null;
            Save(fresh);
            return fresh;
        }
        finally
        {
            own?.Dispose();
        }
    }

    /// <summary>Para quem roda fora do Claude (coleta da AWS, conectar o GitHub): env → chave do executor → arquivo antigo.</summary>
    public static async Task<string?> ResolveAsync(AgentConfig config, CancellationToken ct, PrmakeClient? client = null)
    {
        if (Environment.GetEnvironmentVariable("PRMAKE_TOKEN") is { Length: > 0 } env) return env.Trim();
        try
        {
            if (await GetAsync(config, ct, client) is { } t) return t.Token;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            Log.Warn($"chave curta do executor indisponível ({e.Message})");
        }
        return ConfigStore.UserToken();
    }

    /// <summary>Sem rede (hook do guard): env → chave guardada → arquivo antigo.</summary>
    public static string? ResolveOffline() =>
        Environment.GetEnvironmentVariable("PRMAKE_TOKEN") is { Length: > 0 } env ? env.Trim() : Cached()?.Token ?? ConfigStore.UserToken();

    /// <summary><c>prmake-agent token [--json]</c>: 0 ok, 2 não registrado, 3 erro do servidor.</summary>
    public static async Task<int> CliAsync(string[] args)
    {
        Log.Console = false;
        var config = ConfigStore.Load();
        if (config.Token is null || config.WorkerId is null)
        {
            Console.Error.WriteLine("executor não registrado nesta máquina");
            return 2;
        }
        AccessTokenResponse? token;
        try
        {
            using var timeout = new CancellationTokenSource(CliTimeout + TimeSpan.FromSeconds(2));
            token = await GetAsync(config, timeout.Token);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"o PRMake não entregou a chave: {e.Message}");
            return 3;
        }
        if (token is null)
        {
            Console.Error.WriteLine("o PRMake não entregou a chave");
            return 3;
        }
        Console.WriteLine(args.Contains("--json") ? JsonSerializer.Serialize(token, AgentJson.Default.AccessTokenResponse) : token.Token);
        return 0;
    }

    private static void Save(AccessTokenResponse token)
    {
        try
        {
            Directory.CreateDirectory(Paths.Root);
            var tmp = CacheFile + "." + Environment.ProcessId + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new AccessTokenResponse { Token = token.Token, ExpiresAt = token.ExpiresAt },
                AgentJson.Default.AccessTokenResponse));
            if (!Paths.IsWindows)
                File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(tmp, CacheFile, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // cache é só economia de chamada
        }
    }
}

/// <summary>
/// 0130: o MCP do PRMake no Claude Code da pessoa usa uma chave com validade, emitida para esta máquina ("Claude Code em
/// &lt;máquina&gt;", permissão de skills) — no lugar da api-key eterna que o instalador gravava no cabeçalho. Renovada depois
/// da metade da validade (a anterior é revogada pelo servidor). Até a 0131 (login pelo navegador).
/// </summary>
public static class ClaudeMcpKey
{
    private static DateTimeOffset _nextTry = DateTimeOffset.MinValue;

    public static bool Due(AgentConfig config, DateTimeOffset now) =>
        config.McpKeyId is null || config.McpKeyIssuedAt is not { } iat || config.McpKeyExpiresAt is not { } exp || exp <= iat
        || now >= iat + (exp - iat) / 2;

    /// <summary>Endereço do MCP a partir da API (<c>https://h/api/v1</c> → <c>https://h/mcp</c>), como o <c>${BASE%/api/v*}/mcp</c> das skills.</summary>
    public static string McpUrl(string apiBase)
    {
        var b = apiBase.TrimEnd('/');
        var i = b.LastIndexOf("/api/v", StringComparison.OrdinalIgnoreCase);
        return (i >= 0 ? b[..i] : b) + "/mcp";
    }

    public static async Task EnsureAsync(AgentConfig config, PrmakeClient client, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        // 0131: autorizado pelo navegador (ou o "Autorizar" está andando) — a chave da máquina não volta para o cabeçalho.
        if (ClaudeMcp.Busy || config.McpAuth == ClaudeMcp.ModeOAuth) return;
        if (now < _nextTry || !JwtInfo.HasKid(config.Token) || !Due(config, now)) return;
        if (ClaudeLocator.Find(config) is not { } claude)
        {
            _nextTry = now.AddHours(1);
            return;
        }
        // O cadastro pode ter virado OAuth por fora (CLI "prmake-agent claude connect", outra instalação): respeita.
        var current = await ClaudeMcp.ReadAsync(ClaudeMcp.DefaultRunner(config), ct);
        if (current.Mode == ClaudeMcp.ModeOAuth)
        {
            config.McpAuth = ClaudeMcp.ModeOAuth;
            ConfigStore.Save(config);
            return;
        }
        AccessTokenResponse key;
        try
        {
            key = await client.ClaudeKeyAsync(config.McpKeyId, ct) ?? throw new InvalidOperationException("resposta vazia");
        }
        catch (PrmakeException e) when (e.Status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
        {
            _nextTry = now.AddHours(6);
            return;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            _nextTry = now.AddMinutes(30);
            Log.Warn($"MCP do PRMake: não consegui a chave do Claude Code ({e.Message})");
            return;
        }
        // Guarda o id mesmo se o cadastro falhar: o próximo pedido revoga esta chave (previousId).
        config.McpKeyId = key.Id;
        config.McpKeyIssuedAt = now;
        config.McpKeyExpiresAt = key.ExpiresAt;
        config.McpAuth = ClaudeMcp.ModeHeader;
        ConfigStore.Save(config);

        var url = McpUrl(ConfigStore.ResolveApiBase(config));
        var remove = ClaudeLocator.StartInfo(claude, ["mcp", "remove", "--scope", "user", "prmake"]);
        await Shell.RunAsync(remove.FileName, remove.ArgumentList, timeout: TimeSpan.FromSeconds(30), ct: ct);
        var add = ClaudeLocator.StartInfo(claude, ["mcp", "add", "--transport", "http", "--scope", "user", "prmake", url, "--header", $"x-api-key: {key.Token}"]);
        var (code, _) = await Shell.RunAsync(add.FileName, add.ArgumentList, timeout: TimeSpan.FromSeconds(30), ct: ct);
        if (code != 0)
        {
            config.McpKeyIssuedAt = DateTimeOffset.MinValue; // tenta cadastrar de novo
            ConfigStore.Save(config);
            _nextTry = now.AddMinutes(30);
            Log.Warn($"MCP do PRMake: o Claude Code não aceitou o cadastro (saída {code}) — nova tentativa em 30 min");
            return;
        }
        Log.Info($"MCP do PRMake no Claude Code com chave desta máquina (vale até {key.ExpiresAt.ToLocalTime():dd/MM/yyyy})");
    }
}

/// <summary>
/// 0130: apaga o <c>~/.claude/prmake-token.txt</c> (api-key eterna) quando a máquina já não depende dele: credencial do executor
/// no formato novo, chave curta funcionando e as skills instaladas já pedindo a chave ao executor.
/// </summary>
public static class LegacyTokenFile
{
    private static bool _done;
    public const string ToolMarker = "prmake-agent token";

    public static bool ToolSupportsAgentToken()
    {
        var tool = Path.Combine(Paths.ClaudeHome, "skills", ".prmake", "prmake-skills.sh");
        try
        {
            return File.Exists(tool) && File.ReadAllText(tool).Contains(ToolMarker, StringComparison.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static async Task TryRetireAsync(AgentConfig config, PrmakeClient client, CancellationToken ct)
    {
        if (_done) return;
        var file = Paths.UserTokenFile;
        if (!File.Exists(file))
        {
            _done = true;
            return;
        }
        if (!JwtInfo.HasKid(config.Token) || !ToolSupportsAgentToken()) return;
        // Arquivo de outra pessoa (instalou aqui): quem resolve é o EnsureOwner (registra para ela) — não apaga.
        string content;
        try { content = File.ReadAllText(file).Trim(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        if (Registration.OwnerChanged(config.Token, content)) return;
        try
        {
            if (await UserTokens.GetAsync(config, ct, client) is null) return;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            return;
        }
        try
        {
            File.Delete(file);
            if (File.Exists(file + ".bak")) File.Delete(file + ".bak");
            _done = true;
            Log.Info($"a chave antiga desta máquina ({file}) foi apagada: as skills agora pedem uma chave curta ao executor");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"não consegui apagar a chave antiga ({file}): {e.Message}");
        }
    }
}
