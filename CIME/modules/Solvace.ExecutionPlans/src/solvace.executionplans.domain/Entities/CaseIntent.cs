using System.Text.Json;

namespace solvace.executionplans.domain.Entities;

/// <summary>
/// 0129: o "cartão do pedido" — quando a pessoa pede algo ao Mako por um botão (importar memória, Vamos lá! do feed, ligar uma
/// sugestão…), a mensagem dela mostra o cartão (ícone, título, subtítulo) e a fala curta ("Vamos lá!"). <c>Prompt</c> é o pedido
/// completo para a IA: vai no contexto, não aparece na tela.
/// </summary>
public sealed class CaseIntent
{
    public const int MaxKeyLength = 40;
    public const int MaxTitleLength = 160;
    public const int MaxSubtitleLength = 300;
    public const int MaxPromptLength = 4_000;

    public string? Key { get; set; }
    public string Icon { get; set; } = "bolt";
    public string Title { get; set; } = string.Empty;
    public string? Subtitle { get; set; }
    public string? Prompt { get; set; }

    /// <summary>Normaliza o que veio da tela (sem título = sem cartão).</summary>
    public static CaseIntent? Create(string? key, string? icon, string? title, string? subtitle, string? prompt)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        return new CaseIntent
        {
            Key = string.IsNullOrWhiteSpace(key) ? null : Clip(key.Trim().ToLowerInvariant(), MaxKeyLength),
            Icon = string.IsNullOrWhiteSpace(icon) || !IconPattern(icon.Trim()) ? "bolt" : icon.Trim(),
            Title = Clip(title.Trim(), MaxTitleLength),
            Subtitle = string.IsNullOrWhiteSpace(subtitle) ? null : Clip(subtitle.Trim(), MaxSubtitleLength),
            Prompt = string.IsNullOrWhiteSpace(prompt) ? null : Clip(prompt.Trim(), MaxPromptLength)
        };
    }

    public static CaseIntent? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var raw = JsonSerializer.Deserialize<CaseIntent>(json, Options);
            return raw is null ? null : Create(raw.Key, raw.Icon, raw.Title, raw.Subtitle, raw.Prompt);
        }
        catch (JsonException) { return null; }
    }

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    /// <summary>Como a IA lê a mensagem: o pedido do botão e o que a pessoa escreveu.</summary>
    public string ContextText(string? said) =>
        $"[pedido pelo botão \"{Title}\"]{(Prompt is { Length: > 0 } p ? " " + p : string.Empty)}" +
        (string.IsNullOrWhiteSpace(said) ? string.Empty : $" — a pessoa disse: {said.Trim()}");

    private static bool IconPattern(string icon) => icon.Length <= 40 && icon.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_');

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max];

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}
