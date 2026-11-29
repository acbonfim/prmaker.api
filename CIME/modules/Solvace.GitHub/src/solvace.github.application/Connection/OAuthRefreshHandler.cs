using System.Net;

namespace solvace.github.application.Connection;

/// <summary>
/// 0108: no cliente do Octokit de quem conectou pelo app OAuth — o GitHub respondeu 401 (token vencido antes da hora ou
/// renovado em outra instância): pede um token novo (<see cref="IGitHubConnectionService.ForceRefreshAsync"/>, uma
/// renovação por vez por usuário) e repete a mesma chamada uma vez com ele.
/// </summary>
public sealed class OAuthRefreshHandler(Func<CancellationToken, Task<string?>> refresh, Action<string> onToken) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // O corpo é lido antes: para repetir a chamada ele precisa continuar disponível.
        if (request.Content is not null)
            await request.Content.LoadIntoBufferAsync(cancellationToken);
        var response = await base.SendAsync(request, cancellationToken);
        if (response.StatusCode != HttpStatusCode.Unauthorized)
            return response;

        var fresh = await refresh(cancellationToken);
        if (string.IsNullOrEmpty(fresh))
            return response;
        response.Dispose();
        onToken(fresh);
        var scheme = request.Headers.TryGetValues("Authorization", out var values) && values.FirstOrDefault() is { } current && current.Contains(' ')
            ? current[..current.IndexOf(' ')]
            : "Bearer";
        request.Headers.Remove("Authorization");
        request.Headers.TryAddWithoutValidation("Authorization", $"{scheme} {fresh}");
        return await base.SendAsync(request, cancellationToken);
    }
}
