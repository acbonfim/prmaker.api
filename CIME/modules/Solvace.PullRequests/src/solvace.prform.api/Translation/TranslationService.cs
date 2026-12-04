using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Google.Apis.Auth.OAuth2;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using solvace.prform.domain.Entities;

namespace solvace.prform.Translation;

/// <summary>
/// 0119: tradutor da barra do topo. Google Cloud Translation (v2, tradução automática — não é IA de conversa, não cobra a
/// chave de ninguém). Sem <see cref="ApiKey"/>, usa a credencial padrão do Google: no Cloud Run, a conta de serviço.
/// </summary>
public sealed class TranslationOptions
{
    public const string SectionName = "Translation";
    public const string DefaultBaseUrl = "https://translation.googleapis.com/language/translate/v2";

    public string BaseUrl { get; set; } = DefaultBaseUrl;
    /// <summary>Opcional (teste local ou chave do Google): vai como <c>?key=</c> no lugar da conta de serviço.</summary>
    public string? ApiKey { get; set; }
    public int MaxChars { get; set; } = TranslationService.DefaultMaxChars;
}

/// <summary><c>Source</c>/<c>Target</c> vazios ou <c>auto</c>: detectar a origem / destino automático.</summary>
public sealed record TranslateRequest(string? Text, string? Source = null, string? Target = null);

/// <summary><c>Detected</c>: a origem veio da detecção (a pessoa não escolheu).</summary>
public sealed record TranslateResponse(string Text, string Source, string Target, bool Detected);

/// <summary>Tradutor fora do ar ou não liberado no Google Cloud — 503 com a mensagem para a tela.</summary>
public sealed class TranslationUnavailableException(string message) : Exception(message);

public sealed partial class TranslationService(
    IHttpClientFactory httpFactory,
    IMemoryCache cache,
    IOptions<TranslationOptions> options,
    GoogleTranslationCredential credential,
    ITranslationSettings settings,
    ITranslationUsageMeter usage,
    ILogger<TranslationService> logger)
{
    public const string HttpClientName = "Translation";
    public const int DefaultMaxChars = 5000;
    /// <summary>0120: limite padrão de caracteres por mês — a cota grátis do Google.</summary>
    public const long DefaultMonthlyCharLimit = 500_000;
    /// <summary>Destino automático: português; texto que já está em português vai para o inglês.</summary>
    public const string PreferredTarget = "pt";
    public const string FallbackTarget = "en";

    private static readonly TimeSpan CacheFor = TimeSpan.FromHours(1);

    public int MaxChars => options.Value.MaxChars > 0 ? options.Value.MaxChars : DefaultMaxChars;

    public async Task<TranslateResponse> TranslateAsync(TranslateRequest request, CancellationToken ct)
    {
        var text = request.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text)) throw new DomainException("Informe o texto para traduzir.");
        if (text.Length > MaxChars) throw new DomainException($"Texto grande demais: até {MaxChars} caracteres por vez.");
        var source = Lang(request.Source);
        var target = Lang(request.Target);
        var limit = await settings.MonthlyCharLimitAsync(ct);
        if (limit <= 0)
            throw new TranslationLimitException("O tradutor está desligado. Um administrador pode ligar em Configurações → Tradutor.");

        var resolved = target ?? (source is not null && Same(source, PreferredTarget) ? FallbackTarget : PreferredTarget);
        if (source is not null && Same(source, resolved))
            return new TranslateResponse(text, source, resolved, false);

        var result = await CachedAsync(text, source, resolved, limit, ct);
        // Destino automático e o texto já estava em português: a tradução útil é para o inglês.
        if (target is null && source is null && Same(result.Source, PreferredTarget))
            result = await CachedAsync(text, null, FallbackTarget, limit, ct);
        return result;
    }

    /// <summary>Código de idioma (<c>pt</c>, <c>en</c>, <c>zh-CN</c>); vazio/<c>auto</c> = null. Público para teste.</summary>
    public static string? Lang(string? code)
    {
        var c = (code ?? string.Empty).Trim();
        if (c.Length == 0 || c.Equals("auto", StringComparison.OrdinalIgnoreCase)) return null;
        if (!LangCode().IsMatch(c)) throw new DomainException($"Idioma inválido: {c}.");
        var dash = c.IndexOf('-');
        return dash < 0 ? c.ToLowerInvariant() : c[..dash].ToLowerInvariant() + "-" + c[(dash + 1)..].ToUpperInvariant();
    }

    /// <summary>Mesmo idioma? <c>pt</c> = <c>pt-BR</c>, mas <c>zh-CN</c> ≠ <c>zh-TW</c>. Público para teste.</summary>
    public static bool Same(string a, string b)
    {
        if (a.Equals(b, StringComparison.OrdinalIgnoreCase)) return true;
        var (ba, ra) = Split(a);
        var (bb, rb) = Split(b);
        return ba == bb && (ra is null || rb is null);

        static (string Base, string? Region) Split(string c)
        {
            var i = c.IndexOf('-');
            return i < 0 ? (c.ToLowerInvariant(), null) : (c[..i].ToLowerInvariant(), c[(i + 1)..]);
        }
    }

    private async Task<TranslateResponse> CachedAsync(string text, string? source, string target, long limit, CancellationToken ct)
    {
        var key = $"translate:{source ?? "auto"}:{target}:{Hash(text)}";
        if (cache.TryGetValue(key, out TranslateResponse? hit) && hit is not null) return hit;
        // 0120: só o que vai ao Google conta (o Google cobra pelos caracteres enviados).
        var used = (await usage.CurrentAsync(false, ct)).Characters;
        if (used + text.Length > limit)
            throw new TranslationLimitException(
                $"O limite de tradução do mês acabou ({Number(used)} de {Number(limit)} caracteres). Volta no dia 1º, ou um " +
                "administrador pode aumentar em Configurações → Tradutor.");
        var result = await CallAsync(text, source, target, ct);
        usage.Add(text.Length);
        cache.Set(key, result, CacheFor);
        return result;
    }

    private static string Number(long n) => n.ToString("N0", CultureInfo.GetCultureInfo("pt-BR"));

    private async Task<TranslateResponse> CallAsync(string text, string? source, string target, CancellationToken ct)
    {
        var o = options.Value;
        var url = string.IsNullOrWhiteSpace(o.BaseUrl) ? TranslationOptions.DefaultBaseUrl : o.BaseUrl.Trim();
        if (!string.IsNullOrWhiteSpace(o.ApiKey)) url += (url.Contains('?') ? "&" : "?") + "key=" + Uri.EscapeDataString(o.ApiKey.Trim());

        using var message = new HttpRequestMessage(HttpMethod.Post, url)
        {
            // Corpo pronto (com Content-Length), não em streaming: o texto tem no máximo alguns KB.
            Content = new StringContent(JsonSerializer.Serialize(new GoogleRequest(text, target, source, "text"), Json), Encoding.UTF8, "application/json")
        };
        if (string.IsNullOrWhiteSpace(o.ApiKey))
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await credential.TokenAsync(ct));

        HttpResponseMessage response;
        try
        {
            response = await httpFactory.CreateClient(HttpClientName).SendAsync(message, ct);
        }
        catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested))
        {
            logger.LogWarning(e, "Tradutor sem resposta");
            throw new TranslationUnavailableException("O tradutor não respondeu agora. Tente de novo em instantes.");
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode) throw Failure(response.StatusCode, body);

            var translation = JsonSerializer.Deserialize<GoogleResponse>(body, Json)?.Data?.Translations?.FirstOrDefault();
            if (translation?.TranslatedText is null)
                throw new TranslationUnavailableException("O tradutor devolveu uma resposta vazia.");
            var detected = Lang(translation.DetectedSourceLanguage);
            logger.LogInformation("Tradução: {Chars} caracteres, {Source} → {Target}", text.Length, source ?? detected ?? "?", target);
            return new TranslateResponse(translation.TranslatedText, source ?? detected ?? "und", target, source is null);
        }
    }

    private Exception Failure(HttpStatusCode status, string body)
    {
        logger.LogWarning("Tradutor respondeu {Status}: {Body}", (int)status, body.Length > 500 ? body[..500] : body);
        return status switch
        {
            HttpStatusCode.BadRequest => new DomainException("O tradutor não aceitou esse par de idiomas."),
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                new TranslationUnavailableException("O tradutor ainda não está liberado no Google Cloud do PRMake. Avise o administrador."),
            HttpStatusCode.TooManyRequests => new TranslationUnavailableException("Muitas traduções agora. Tente de novo em instantes."),
            _ => new TranslationUnavailableException("O tradutor não respondeu agora. Tente de novo em instantes.")
        };
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private sealed record GoogleRequest(string Q, string Target, string? Source, string Format);

    private sealed record GoogleResponse(GoogleData? Data);

    private sealed record GoogleData(List<GoogleTranslation>? Translations);

    private sealed record GoogleTranslation(string? TranslatedText, string? DetectedSourceLanguage);

    [GeneratedRegex(@"^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,4})?$")]
    private static partial Regex LangCode();
}

/// <summary>
/// Token do Google pela credencial padrão (no Cloud Run, a conta de serviço <c>cime-run-runtime</c>; local, o
/// <c>gcloud auth application-default login</c>). A biblioteca guarda e renova o token.
/// </summary>
public sealed class GoogleTranslationCredential(ILogger<GoogleTranslationCredential> logger)
{
    private const string Scope = "https://www.googleapis.com/auth/cloud-translation";
    private readonly SemaphoreSlim _lock = new(1, 1);
    private ITokenAccess? _credential;

    public async Task<string> TokenAsync(CancellationToken ct)
    {
        try
        {
            return await (await CredentialAsync(ct)).GetAccessTokenForRequestAsync(cancellationToken: ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(e, "Sem credencial do Google para o tradutor");
            throw new TranslationUnavailableException("O tradutor ainda não está configurado no servidor. Avise o administrador.");
        }
    }

    private async Task<ITokenAccess> CredentialAsync(CancellationToken ct)
    {
        if (_credential is not null) return _credential;
        await _lock.WaitAsync(ct);
        try
        {
            return _credential ??= (await GoogleCredential.GetApplicationDefaultAsync(ct)).CreateScoped(Scope);
        }
        finally
        {
            _lock.Release();
        }
    }
}
