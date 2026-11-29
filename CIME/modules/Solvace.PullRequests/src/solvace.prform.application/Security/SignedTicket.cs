using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace solvace.prform.application.Security;

/// <summary>
/// 0108: bilhete curto assinado (HMAC-SHA256) e sem estado no servidor — <c>base64url(json).base64url(hmac)</c>. Serve ao
/// <c>state</c> do OAuth do GitHub e ao token do canal local tela ↔ executor: quem lê confere a assinatura, a validade e o
/// propósito; nada é guardado (vale em qualquer instância do Cloud Run). A chave é derivada de um segredo do servidor
/// (<c>Auth:Secret</c>) com um rótulo por uso — um bilhete de um uso nunca vale em outro.
/// </summary>
public static class SignedTicket
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Chave de um uso: HMAC(segredo, rótulo). Segredo vazio = erro de configuração (nunca assina com chave vazia).</summary>
    public static byte[] DeriveKey(string? secret, string label)
    {
        if (string.IsNullOrEmpty(secret))
            throw new InvalidOperationException("Segredo do servidor não configurado (Auth:Secret).");
        return HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes("prmake:" + label));
    }

    public static string Create<T>(byte[] key, T payload)
    {
        var body = Base64Url(JsonSerializer.SerializeToUtf8Bytes(payload, Json));
        return body + "." + Base64Url(HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(body)));
    }

    /// <summary>Lê o bilhete se a assinatura confere (comparação em tempo constante); null = adulterado ou malformado.</summary>
    public static T? Read<T>(byte[] key, string? ticket) where T : class
    {
        if (string.IsNullOrWhiteSpace(ticket) || ticket.Length > 4096)
            return null;
        var dot = ticket.IndexOf('.');
        if (dot <= 0 || dot == ticket.Length - 1)
            return null;
        var body = ticket[..dot];
        byte[] signature;
        try
        {
            signature = FromBase64Url(ticket[(dot + 1)..]);
        }
        catch (FormatException)
        {
            return null;
        }
        var expected = HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(body));
        if (!CryptographicOperations.FixedTimeEquals(expected, signature))
            return null;
        try
        {
            return JsonSerializer.Deserialize<T>(FromBase64Url(body), Json);
        }
        catch (Exception e) when (e is JsonException or FormatException)
        {
            return null;
        }
    }

    public static string NewNonce() => Base64Url(RandomNumberGenerator.GetBytes(12));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string text)
    {
        var s = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }
}
