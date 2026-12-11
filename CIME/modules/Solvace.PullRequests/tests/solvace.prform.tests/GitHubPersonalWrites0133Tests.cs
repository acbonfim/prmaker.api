using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using solvace.github.application.Services;
using solvace.github.domain.Options;
using solvace.prform.application.UserIntegrations;
using solvace.prform.domain.Entities;
using Xunit;

namespace solvace.prform.tests;

/// <summary>
/// 0133: alterar o GitHub (abrir/editar/fechar PR, aprovar, mesclar, auto-merge, comentar, pedir revisão) só com a integração
/// PESSOAL de quem pediu; o token global do servidor fica só para consulta — e nada chega ao GitHub quando a escrita é recusada.
/// </summary>
public class GitHubPersonalWrites0133Tests
{
    private sealed class Resolver(bool personal) : IPluginConfigurationResolver
    {
        public Guid? CurrentUserExternalId => personal ? Guid.NewGuid() : null;
        public Task<PluginConfiguration> GetEffectiveConfigurationAsync(string pluginName, CancellationToken cancellationToken = default) =>
            Task.FromResult(new PluginConfiguration(new List<IDictionary<string, string>>
            {
                new Dictionary<string, string> { ["Token"] = "tok", ["ApiBaseUrl"] = "http://github.local/", ["Owner"] = "electradv", ["Repo"] = "edv-solvace" }
            }));
        public Task<bool> IsUserValueAsync(string pluginName, string key, CancellationToken cancellationToken = default) => Task.FromResult(personal);
    }

    private sealed class Recorder : HttpMessageHandler
    {
        public List<string> Calls { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"login":"alex-gh","html_url":"https://github.com/x/pull/1","sha":"abc","node_id":"PR_1"}""")
            });
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static (GitHubService Service, Recorder Http) Service(bool personal)
    {
        var http = new Recorder();
        return (new GitHubService(Options.Create(new GitHubOptions()), new Factory(http), new Resolver(personal), null!, NullLogger<GitHubService>.Instance), http);
    }

    public static IEnumerable<object[]> Writes() =>
    [
        [(Func<GitHubService, Task>)(s => s.ApprovePullRequestAsync("edv-solvace", 1, null))],
        [(Func<GitHubService, Task>)(s => s.MergePullRequestAsync("edv-solvace", 1, "merge"))],
        [(Func<GitHubService, Task>)(s => s.SetAutoMergeAsync("edv-solvace", 1, true, null))],
        [(Func<GitHubService, Task>)(s => s.CommentOnPullRequestAsync("edv-solvace", 1, "oi"))],
        [(Func<GitHubService, Task>)(s => s.ReplyToReviewCommentAsync("edv-solvace", 1, 2, "oi"))],
        [(Func<GitHubService, Task>)(s => s.RequestReviewAsync("edv-solvace", 1, ["ana"]))],
        [(Func<GitHubService, Task>)(s => s.CreatePullRequestAsync("hotfix/1", "master", "t", false, null))],
        [(Func<GitHubService, Task>)(s => s.UpdatePullRequestAsync("edv-solvace", 1, "t", null))],
        [(Func<GitHubService, Task>)(s => s.SetPullRequestStatusAsync("edv-solvace", 1, "CLOSED"))],
        [(Func<GitHubService, Task>)(s => s.ReviewPullRequestAsync("edv-solvace", 1, "REQUEST_CHANGES", "ajuste"))],
        [(Func<GitHubService, Task>)(s => s.ReviewPullRequestAsync("edv-solvace", 1, "COMMENT", "oi"))],
        [(Func<GitHubService, Task>)(s => s.ClosePullRequestAsync("edv-solvace", 1))],
    ];

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task Global_token_never_writes(Func<GitHubService, Task> write)
    {
        var (service, http) = Service(personal: false);
        var e = await Assert.ThrowsAsync<PersonalIntegrationRequiredException>(() => write(service));
        Assert.Contains("integração pessoal do GitHub", e.Message);
        Assert.Equal(["Github Configurations"], e.Plugins);
        Assert.Empty(http.Calls);
    }

    [Fact]
    public async Task Global_token_still_reads()
    {
        var (service, http) = Service(personal: false);
        Assert.Equal("alex-gh", await service.GetViewerLoginAsync());
        Assert.Equal(["GET /api/v3/user"], http.Calls);
    }

    [Fact]
    public async Task Personal_token_writes()
    {
        var (service, http) = Service(personal: true);
        Assert.Equal("https://github.com/x/pull/1", await service.ApprovePullRequestAsync("edv-solvace", 1, null));
        Assert.Equal(["POST /api/v3/repos/electradv/edv-solvace/pulls/1/reviews"], http.Calls);
    }
}
