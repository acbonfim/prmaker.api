using System.Net;
using System.Text;
using System.Text.Json;
using solvace.prform.domain.Extensions;
using solvace.github.domain.Responses;

namespace solvace.github.application.Services;

/// <summary>
/// 0115: leitura de código pelo GitHub com a integração de quem pede — o especialista da Mesa (perfil de gestão, sem clone
/// na máquina) busca e lê o código online, e a fotografia do trecho citado na conversa é capturada pelo servidor.
/// Só leitura.
/// </summary>
public partial class GitHubService
{
    /// <summary>Arquivos acima disso não são lidos (a API de conteúdo do GitHub também para em 1 MB).</summary>
    private const int MaxFileBytes = 1024 * 1024;
    private const int MaxSearchHits = 30;

    public Task<GitHubFileResponse> GetFileAsync(string repository, string path, string? gitRef, CancellationToken cancellationToken = default) =>
        Readable(() => GetFileCoreAsync(repository, path, gitRef, cancellationToken));

    public Task<IReadOnlyList<GitHubCodeHit>> SearchCodeAsync(string? repository, string query, int max, CancellationToken cancellationToken = default) =>
        Readable(() => SearchCodeCoreAsync(repository, query, max, cancellationToken));

    /// <summary>Erro da REST do GitHub (sem acesso, limite) vira mensagem para quem chamou, como os outros erros de leitura.</summary>
    private static async Task<T> Readable<T>(Func<Task<T>> read)
    {
        try
        {
            return await read();
        }
        catch (GitHubRestException e)
        {
            var hint = e.Status switch
            {
                HttpStatusCode.Unauthorized => " — a integração do GitHub venceu; reconecte em Minhas integrações.",
                HttpStatusCode.Forbidden => " — sem acesso com a sua integração do GitHub (ou limite de buscas: tente em 1 minuto).",
                _ => string.Empty
            };
            throw new InvalidOperationException(e.Message + hint);
        }
    }

    private async Task<GitHubFileResponse> GetFileCoreAsync(string repository, string path, string? gitRef, CancellationToken cancellationToken)
    {
        await EnsureClientAsync(cancellationToken);
        var (owner, repo) = ResolveRepository(repository);
        if (owner.Length == 0 || repo.Length == 0)
            throw new InvalidOperationException("Informe o repositório (ex.: edv-solvace).");
        var rel = (path ?? string.Empty).Trim().Replace('\\', '/').TrimStart('/');
        if (rel.Length == 0)
            throw new InvalidOperationException("Informe o caminho do arquivo no repositório.");

        var reference = string.IsNullOrWhiteSpace(gitRef) ? await DefaultBranchAsync(owner, repo, cancellationToken) : gitRef.Trim();
        string sha;
        try
        {
            // O commit da branch agora: o conteúdo é lido nele (fotografia consistente mesmo se a branch andar durante a leitura).
            using var commit = await RestAsync(HttpMethod.Get, $"repos/{owner}/{repo}/commits/{Uri.EscapeDataString(reference)}", null, cancellationToken);
            sha = Str(commit.RootElement, "sha") ?? reference;
        }
        catch (GitHubRestException e) when (e.Status is HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity)
        {
            throw new InvalidOperationException($"Branch/commit '{reference}' não encontrado em {owner}/{repo}.");
        }

        JsonDocument doc;
        try
        {
            doc = await RestAsync(HttpMethod.Get, $"repos/{owner}/{repo}/contents/{EscapePath(rel)}?ref={sha}", null, cancellationToken);
        }
        catch (GitHubRestException e) when (e.Status == HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException($"Arquivo '{rel}' não encontrado em {owner}/{repo}@{reference}.");
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
                throw new InvalidOperationException($"'{rel}' é uma pasta em {owner}/{repo} — informe um arquivo.");
            if (Long(root, "size") is > MaxFileBytes)
                throw new InvalidOperationException($"'{rel}' passa de 1 MB — leia outro arquivo ou um trecho menor.");
            var content = Str(root, "content") ?? string.Empty;
            var bytes = Convert.FromBase64String(content.Replace("\n", string.Empty).Replace("\r", string.Empty));
            return new GitHubFileResponse
            {
                Repository = repository.Trim(), Path = rel, Ref = reference, CommitSha = sha, Text = Decode(bytes),
                Url = Str(root, "html_url")
            };
        }
    }

    private async Task<IReadOnlyList<GitHubCodeHit>> SearchCodeCoreAsync(string? repository, string query, int max, CancellationToken cancellationToken)
    {
        await EnsureClientAsync(cancellationToken);
        var terms = (query ?? string.Empty).Trim();
        if (terms.Length == 0)
            throw new InvalidOperationException("Informe o que procurar.");
        string scope;
        if (string.IsNullOrWhiteSpace(repository))
        {
            var org = Config.GetConfigurationValue("Owner") ?? string.Empty;
            if (org.Length == 0) throw new InvalidOperationException("Informe o repositório (o plugin do GitHub não tem Owner).");
            scope = $"org:{org}";
        }
        else
        {
            var (owner, repo) = ResolveRepository(repository);
            scope = $"repo:{owner}/{repo}";
        }
        var q = Uri.EscapeDataString($"{terms} {scope}");
        var take = Math.Clamp(max, 1, MaxSearchHits);
        using var doc = await RestAsync(HttpMethod.Get, $"search/code?q={q}&per_page={take}", null, "application/vnd.github.text-match+json", cancellationToken);
        if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            return [];
        return items.EnumerateArray().Take(take).Select(i => new GitHubCodeHit
        {
            Path = Str(i, "path") ?? string.Empty,
            Repository = i.TryGetProperty("repository", out var r) ? Str(r, "full_name") ?? string.Empty : string.Empty,
            Url = Str(i, "html_url"),
            Fragments = i.TryGetProperty("text_matches", out var tm) && tm.ValueKind == JsonValueKind.Array
                ? tm.EnumerateArray().Select(m => Str(m, "fragment")).Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f!.Trim()).Take(3).ToList()
                : []
        }).ToList();
    }

    private async Task<string> DefaultBranchAsync(string owner, string repo, CancellationToken ct)
    {
        try
        {
            using var doc = await RestAsync(HttpMethod.Get, $"repos/{owner}/{repo}", null, ct);
            return Str(doc.RootElement, "default_branch") ?? "master";
        }
        catch (GitHubRestException e) when (e.Status == HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException($"Repositório {owner}/{repo} não encontrado (ou sem acesso com a sua integração do GitHub).");
        }
    }

    private static string EscapePath(string path) => string.Join('/', path.Split('/').Select(Uri.EscapeDataString));

    /// <summary>ASP/legado costuma estar em cp1252/latin-1 (como o coderef.py): UTF-8 válido primeiro, senão latin-1.</summary>
    private static string Decode(byte[] bytes)
    {
        try
        {
            var text = new UTF8Encoding(false, true).GetString(bytes);
            return text.Length > 0 && text[0] == '﻿' ? text[1..] : text;
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }
}
