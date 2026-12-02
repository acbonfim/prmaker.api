using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace solvace.executionplans.domain.Entities;

/// <summary>
/// 0116: chave de uma conversa com o especialista. A principal é a do caso (<c>E123</c>, <c>PRMAKE</c>); as conversas a mais
/// do mesmo caso são <c>{caso}~{n}</c> (<c>E123~2</c>). Vai como <c>CardNumber</c> nas tabelas da conversa e no pedido do
/// especialista (cada conversa tem a sua sessão do Claude); o resto (itens de trabalho, épico, fotografias) usa a chave do
/// caso (<see cref="CaseOf"/>). Só épico e PRMAKE têm conversas a mais — a Bancada não.
/// </summary>
public static class ChatKey
{
    public const char Separator = '~';

    /// <summary>Conversa <paramref name="number"/> do caso (1 = a principal, sem sufixo).</summary>
    public static string Of(string caseKey, int number) =>
        number <= 1 ? caseKey : caseKey + Separator + number.ToString(CultureInfo.InvariantCulture);

    /// <summary>Chave do caso da conversa (<c>E123~2</c> → <c>E123</c>; sem sufixo, a própria chave).</summary>
    public static string CaseOf(string? key)
    {
        var k = (key ?? string.Empty).Trim();
        var i = k.IndexOf(Separator);
        return i > 0 ? k[..i] : k;
    }

    /// <summary>Número da conversa a mais (null = a principal ou chave inválida).</summary>
    public static int? NumberOf(string? key)
    {
        var k = (key ?? string.Empty).Trim();
        var i = k.IndexOf(Separator);
        return i > 0 && int.TryParse(k.AsSpan(i + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 1 ? n : null;
    }

    /// <summary>É uma conversa a mais (não a principal)?</summary>
    public static bool IsThread(string? key) => NumberOf(key) is not null;

    /// <summary>O caso aceita conversas a mais? (épico da Mesa e o Especialista do PRMake; a Bancada não)</summary>
    public static bool Supports(string? caseKey) => EpicKey.IsEpic(caseKey) || PrmakeKey.Is(caseKey);
}

/// <summary>
/// 0116: uma conversa a mais com o especialista de um caso (épico ou PRMAKE). A principal não tem registro — fica fixa no topo
/// da lista. Título: "Novo chat" até a primeira mensagem; depois um resumo do que foi pedido (da mensagem e, na primeira
/// resposta, do especialista); quando a pessoa edita, ninguém mais muda.
/// </summary>
public partial class CaseThread
{
    public const string DefaultTitle = "Novo chat";
    public const int MaxTitleLength = 80;
    private const int AutoTitleLength = 60;

    public Guid Id { get; private set; }
    public string CaseKey { get; private set; } = string.Empty;
    public int Number { get; private set; }
    public string Title { get; private set; } = DefaultTitle;
    /// <summary><see cref="CaseThreadTitleSource"/>: default | message | specialist | person.</summary>
    public string TitleSource { get; private set; } = CaseThreadTitleSource.Default;
    public Guid? CreatedBy { get; private set; }
    public string CreatedByName { get; private set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; private set; }
    /// <summary>Última mensagem (de qualquer um) — ordena a lista.</summary>
    public DateTimeOffset LastActivityAt { get; private set; }

    public string Key => ChatKey.Of(CaseKey, Number);

    protected CaseThread() { }

    public CaseThread(string caseKey, int number, Guid? createdBy, string createdByName, DateTimeOffset now)
    {
        if (!ChatKey.Supports(caseKey))
            throw new DomainException("Conversas a mais só na Mesa de gestão (épico) e no Especialista do PRMake.");
        if (number < 2)
            throw new DomainException("A conversa principal não se cria.");
        Id = Guid.NewGuid();
        CaseKey = caseKey;
        Number = number;
        CreatedBy = createdBy;
        CreatedByName = string.IsNullOrWhiteSpace(createdByName) ? "PRMake" : createdByName.Trim();
        CreatedAt = now;
        LastActivityAt = now;
    }

    /// <summary>A pessoa deu o título (vale para sempre).</summary>
    public void Rename(string? title)
    {
        var t = Clean(title);
        if (t.Length == 0) throw new DomainException("Informe o título da conversa.");
        if (t.Length > MaxTitleLength) throw new DomainException($"O título pode ter no máximo {MaxTitleLength} caracteres.");
        Title = t;
        TitleSource = CaseThreadTitleSource.Person;
    }

    /// <summary>1ª mensagem da pessoa: resumo do texto, se o título ainda é o padrão. Devolve se mudou.</summary>
    public bool TitleFromMessage(string? text)
    {
        if (TitleSource != CaseThreadTitleSource.Default) return false;
        var summary = Summarize(text);
        if (summary.Length == 0) return false;
        Title = summary;
        TitleSource = CaseThreadTitleSource.Message;
        return true;
    }

    /// <summary>O especialista resumiu o assunto (uma vez; nunca por cima do título da pessoa). Devolve se mudou.</summary>
    public bool TitleFromSpecialist(string? title)
    {
        if (TitleSource is not (CaseThreadTitleSource.Default or CaseThreadTitleSource.Message)) return false;
        var t = Clean(title);
        if (t.Length == 0) return false;
        Title = t.Length <= MaxTitleLength ? t : Cut(t, MaxTitleLength);
        TitleSource = CaseThreadTitleSource.Specialist;
        return true;
    }

    public void Touch(DateTimeOffset now)
    {
        if (now > LastActivityAt) LastActivityAt = now;
    }

    /// <summary>
    /// Resumo curto do pedido para título: a primeira frase, sem markdown, links nem menções, até ~60 caracteres no fim de uma
    /// palavra. Público para teste.
    /// </summary>
    public static string Summarize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var t = text.Replace("\r", string.Empty);
        t = FencedBlock().Replace(t, " ");
        t = MarkdownLink().Replace(t, "$1");
        t = Url().Replace(t, " ");
        t = Markup().Replace(t, " ");
        var line = t.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? string.Empty;
        var sentence = SentenceEnd().Match(line) is { Success: true } m ? line[..(m.Index + 1)] : line;
        var clean = Clean(sentence).TrimEnd('.', ':', ';', ',', ' ');
        if (clean.Length < 3) return string.Empty;
        clean = char.ToUpper(clean[0], CultureInfo.GetCultureInfo("pt-BR")) + clean[1..];
        return Cut(clean, AutoTitleLength);
    }

    private static string Cut(string text, int max)
    {
        if (text.Length <= max) return text;
        var cut = text[..max];
        var space = cut.LastIndexOf(' ');
        return (space > max / 2 ? cut[..space] : cut).TrimEnd(',', ';', ':', '-', ' ') + "…";
    }

    private static string Clean(string? text)
    {
        var sb = new StringBuilder();
        foreach (var ch in (text ?? string.Empty).Trim())
            sb.Append(char.IsControl(ch) ? ' ' : ch);
        return Spaces().Replace(sb.ToString(), " ").Trim().Trim('"', '\'', '“', '”').Trim();
    }

    [GeneratedRegex(@"```.*?```", RegexOptions.Singleline)]
    private static partial Regex FencedBlock();

    [GeneratedRegex(@"!?\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"https?://\S+", RegexOptions.IgnoreCase)]
    private static partial Regex Url();

    [GeneratedRegex(@"[*_`>#~]+")]
    private static partial Regex Markup();

    [GeneratedRegex(@"[?!.](\s|$)")]
    private static partial Regex SentenceEnd();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}

/// <summary>0116: de onde veio o título da conversa.</summary>
public static class CaseThreadTitleSource
{
    public const string Default = "default";
    public const string Message = "message";
    public const string Specialist = "specialist";
    public const string Person = "person";
}
