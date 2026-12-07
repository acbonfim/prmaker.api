namespace solvace.prform.Teams;

/// <summary>
/// 0122 (teste local): em Development e só com <c>Teams:FakeWebhookBase</c> configurado, o POST ao Workflow do Teams vai para
/// esse servidor (mesmo caminho e query) — o e2e confere as mensagens sem o Teams de verdade. Fora disso não é registrado.
/// </summary>
public class TeamsWebhookRedirectHandler(Uri fakeBase) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is { } uri)
        {
            request.Headers.TryAddWithoutValidation("X-Original-Host", uri.Host);
            request.RequestUri = new Uri(fakeBase, uri.PathAndQuery.TrimStart('/'));
        }
        return base.SendAsync(request, cancellationToken);
    }
}
