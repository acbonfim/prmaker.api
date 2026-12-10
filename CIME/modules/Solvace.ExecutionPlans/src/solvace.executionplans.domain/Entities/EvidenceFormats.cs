namespace solvace.executionplans.domain.Entities;

/// <summary>
/// 0076: formatos de evidência que a análise consegue ler (e por isso precisa abrir antes de concluir): imagem, PDF,
/// texto/log/dados, e-mail e documentos do Office (a skill converte para texto). 0128: vídeo, áudio, compactados e toda
/// evidência que ficou só no DevOps (grande demais) precisam da LEITURA do leitor de evidências (texto gravado no plano).
/// </summary>
public static class EvidenceFormats
{
    private static readonly HashSet<string> ReadableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".pdf", ".txt", ".log", ".csv", ".tsv", ".json", ".xml", ".html",
        ".htm", ".md", ".sql", ".eml", ".msg", ".docx", ".xlsx", ".pptx", ".har", ".yaml", ".yml", ".ini", ".config"
    };

    public static bool IsReadable(string fileName, string? contentType)
    {
        var ext = Path.GetExtension(fileName);
        if (ReadableExtensions.Contains(ext)) return true;
        var type = contentType ?? "";
        if (type.StartsWith("video/", StringComparison.OrdinalIgnoreCase) || type.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
            return false;
        return type.StartsWith("image/", StringComparison.OrdinalIgnoreCase) && !type.Contains("svg", StringComparison.OrdinalIgnoreCase)
               || type.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
               || type.Contains("pdf", StringComparison.OrdinalIgnoreCase)
               || type.Contains("json", StringComparison.OrdinalIgnoreCase);
    }

    private static readonly HashSet<string> ReaderExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".m4v", ".webm", ".mkv", ".avi", ".wmv", ".flv", ".3gp", ".mpeg", ".mpg", ".ts",
        ".mp3", ".wav", ".m4a", ".aac", ".ogg", ".oga", ".opus", ".flac", ".wma", ".amr",
        ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".xz"
    };

    /// <summary>0128: só o leitor de evidências abre (vídeo, áudio, compactado) — a análise cobra a leitura em texto.</summary>
    public static bool NeedsReader(string fileName, string? contentType)
    {
        if (ReaderExtensions.Contains(Path.GetExtension(fileName))) return true;
        var type = contentType ?? "";
        return type.StartsWith("video/", StringComparison.OrdinalIgnoreCase) || type.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)
               || type.Contains("zip", StringComparison.OrdinalIgnoreCase) || type.Contains("x-7z", StringComparison.OrdinalIgnoreCase)
               || type.Contains("x-rar", StringComparison.OrdinalIgnoreCase) || type.Contains("x-tar", StringComparison.OrdinalIgnoreCase);
    }
}
