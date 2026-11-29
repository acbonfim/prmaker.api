using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Cime.ExecutionAgent;

/// <summary>
/// 0108: canal seguro tela ↔ executor desta máquina — as rotas <c>/local/*</c> do servidor local da tela ao vivo
/// (<see cref="LiveView"/>, só em 127.0.0.1). Base do "Usar o GitHub desta máquina" (0108) e do "Meus acessos" (0109).
/// <para><b>Protocolo</b> (HTTP/1.1 + JSON, sem estado entre chamadas):</para>
/// <list type="bullet">
/// <item><c>GET /local/hello</c> — sem token: <c>{worker, version, protocol, features[]}</c>. A tela descobre se há
/// executor aqui e o que ele sabe fazer. Nada sensível.</item>
/// <item><c>GET|POST /local/{propósito}/{ação}</c> — exige o cabeçalho <c>X-PRMake-Local-Token</c>: token curto (5 min)
/// que a tela pede à API (<c>POST ExecutionWorker/local-token {purpose}</c>) para aquele propósito. O executor confere
/// na API com a credencial DELE (<c>POST ExecutionWorker/local-token/verify</c>): só vale se o token for do dono do
/// executor e do mesmo propósito (regra 78723). Resultado guardado em memória até o token vencer.</item>
/// <item>Só as origens do PRMake (<c>liveViewOrigins</c>) e Host 127.0.0.1/localhost; preflight com
/// <c>Access-Control-Allow-Private-Network</c> (Chrome: permissão Local Network Access).</item>
/// <item>Respostas: <c>200</c> JSON da ação; <c>401</c> sem token; <c>403</c> token recusado ou origem fora da lista;
/// <c>404</c> propósito/ação desconhecidos; erros da ação como <c>{error}</c>. Nunca segredo na resposta nem no log.</item>
/// </list>
/// <para><b>Novo propósito</b>: implemente <see cref="ILocalFeature"/> (Purpose = o nome pedido no token) e registre no
/// <see cref="Runner"/>; a tela usa o mesmo serviço genérico (<c>LocalExecutorService</c> no front).</para>
/// </summary>
public sealed class LocalChannel(IReadOnlyList<ILocalFeature> features, ILocalTokenVerifier verifier, string? workerName)
{
    public const string TokenHeader = "X-PRMake-Local-Token";
    public const int Protocol = 1;
    /// <summary>Recusa recente: não pergunta de novo à API por este tempo (tela insistindo com token vencido).</summary>
    private static readonly TimeSpan RejectionCache = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<string, DateTimeOffset> _accepted = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _rejected = new();

    public async Task<LocalResponse> HandleAsync(string method, string path, string query, IReadOnlyDictionary<string, string> headers,
        string body, CancellationToken ct)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts is ["local", "hello"])
            return method == "GET" ? LocalResponse.Json(200, w => Hello(w)) : LocalResponse.Error(405, "método");
        if (parts.Length < 3 || parts[0] != "local")
            return LocalResponse.Error(404, "nada aqui");
        var feature = features.FirstOrDefault(f => f.Purpose == parts[1]);
        if (feature is null)
            return LocalResponse.Error(404, $"este executor não sabe '{parts[1]}' — atualize o executor");
        if (!headers.TryGetValue(TokenHeader, out var token) || string.IsNullOrWhiteSpace(token))
            return LocalResponse.Error(401, "token local ausente");
        if (!await AcceptAsync(token.Trim(), feature.Purpose, ct))
            return LocalResponse.Error(403, "token local recusado: este executor é de outra pessoa ou o token venceu — reabra a tela");
        try
        {
            return await feature.HandleAsync(new LocalRequest(method, string.Join('/', parts.Skip(2)), query, body, token.Trim()), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Warn($"canal local ({feature.Purpose}): {e.Message}");
            return LocalResponse.Error(500, "o executor não conseguiu concluir — veja o log do executor");
        }
    }

    /// <summary>Token aceito? Pergunta à API uma vez por token (guardado até vencer).</summary>
    public async Task<bool> AcceptAsync(string token, string purpose, CancellationToken ct)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(purpose + "\n" + token)));
        var now = DateTimeOffset.UtcNow;
        if (_accepted.TryGetValue(key, out var until) && until > now) return true;
        if (_rejected.TryGetValue(key, out var retry) && retry > now) return false;
        foreach (var (k, v) in _accepted) if (v <= now) _accepted.TryRemove(k, out _);
        foreach (var (k, v) in _rejected) if (v <= now) _rejected.TryRemove(k, out _);

        var expires = await verifier.VerifyAsync(token, purpose, ct);
        if (expires is { } e && e > now)
        {
            _accepted[key] = e;
            return true;
        }
        _rejected[key] = now + RejectionCache;
        return false;
    }

    private void Hello(Utf8JsonWriter w)
    {
        w.WriteString("worker", workerName);
        w.WriteString("version", Agent.Version);
        w.WriteNumber("protocol", Protocol);
        w.WriteStartArray("features");
        foreach (var f in features) w.WriteStringValue(f.Purpose);
        w.WriteEndArray();
    }
}

/// <summary>Uma capacidade do canal local (ex.: <c>github</c>). <see cref="Purpose"/> = propósito do token e 2º segmento da rota.</summary>
public interface ILocalFeature
{
    string Purpose { get; }
    Task<LocalResponse> HandleAsync(LocalRequest request, CancellationToken ct);
}

/// <summary>Confere o token local na API; devolve a validade (null = recusado).</summary>
public interface ILocalTokenVerifier
{
    Task<DateTimeOffset?> VerifyAsync(string token, string purpose, CancellationToken ct);
}

/// <param name="Action">O que vem depois de <c>/local/{propósito}/</c> (ex.: <c>status</c>).</param>
/// <param name="Token">O token local já conferido (a ação pode repassá-lo à API, como no <c>github-token</c>).</param>
public sealed record LocalRequest(string Method, string Action, string Query, string Body, string Token);

public sealed record LocalResponse(int Status, byte[] Body)
{
    public static LocalResponse Json(int status, Action<Utf8JsonWriter> write)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            write(w);
            w.WriteEndObject();
        }
        return new LocalResponse(status, buffer.ToArray());
    }

    public static LocalResponse Error(int status, string message) => Json(status, w => w.WriteString("error", message));
}
