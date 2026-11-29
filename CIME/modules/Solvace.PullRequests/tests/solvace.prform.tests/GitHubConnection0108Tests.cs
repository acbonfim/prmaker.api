using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using solvace.github.application.Connection;
using solvace.github.domain.Options;
using solvace.prform.application.Security;
using solvace.prform.application.UserIntegrations;
using solvace.prform.domain.Entities;
using solvace.prform.Execution;
using Xunit;

namespace solvace.prform.tests;

/// <summary>0108: conectar o GitHub (OAuth com renovação, gh do executor, token colado) e o token do canal local.</summary>
public class GitHubConnection0108Tests
{
    private const string Secret = "segredo-de-teste-0108-0123456789abcdef0123456789abcdef";
    private static readonly Guid Alex = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Bia = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static IConfiguration Config() =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:Secret"] = Secret }).Build();

    /// <summary>Store em memória com o mesmo lock por usuário (uma renovação por vez).</summary>
    private sealed class MemoryStore : IGitHubConnectionStore
    {
        public GitHubSettings Settings = new(7, true, true, "Ov23licNOQeVrVu0uITc", "repo read:org", "electradv", "edv-solvace", new Uri("https://api.github.test/"));
        public readonly Dictionary<Guid, GitHubConnectionState> States = new();
        public int Saves;
        private readonly SemaphoreSlim _lock = new(1, 1);

        public Task<GitHubSettings?> GetSettingsAsync(Guid? user, CancellationToken ct) => Task.FromResult<GitHubSettings?>(Settings);

        public Task<GitHubConnectionState> ReadAsync(Guid user, bool fresh, CancellationToken ct)
        {
            lock (States)
                return Task.FromResult(States.TryGetValue(user, out var s) ? Copy(s) : new GitHubConnectionState());
        }

        public Task SaveAsync(Guid user, GitHubConnectionState state, CancellationToken ct)
        {
            lock (States)
            {
                Saves++;
                States[user] = Copy(state);
            }
            return Task.CompletedTask;
        }

        public Task ClearAsync(Guid user, CancellationToken ct)
        {
            lock (States) States.Remove(user);
            return Task.CompletedTask;
        }

        public async Task<T> WithRefreshLockAsync<T>(Guid user, Func<Task<T>> action, CancellationToken ct)
        {
            await _lock.WaitAsync(ct);
            try { return await action(); }
            finally { _lock.Release(); }
        }

        private static GitHubConnectionState Copy(GitHubConnectionState s) => GitHubConnectionStore.ToState(
            GitHubConnectionStore.ToValues(s).Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => kv.Value!));
    }

    /// <summary>GitHub falso: responde por caminho e conta as chamadas.</summary>
    private sealed class FakeGitHub : HttpMessageHandler, IHttpClientFactory
    {
        public readonly List<string> Calls = [];
        public Func<HttpRequestMessage, string, (HttpStatusCode, string)> Respond = (_, _) => (HttpStatusCode.NotFound, "{}");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(ct);
            lock (Calls) Calls.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            await Task.Delay(20, ct);
            var (status, json) = Respond(request, body);
            return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
    }

    private static (GitHubConnectionService Service, MemoryStore Store, FakeGitHub GitHub, Clock Clock) Build(string clientSecret = "segredo-do-app")
    {
        var store = new MemoryStore();
        var github = new FakeGitHub();
        var clock = new Clock(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));
        var options = Options.Create(new GitHubOptions
        {
            OAuth = new GitHubOAuthOptions
            {
                ClientSecret = clientSecret, CallbackUrl = "https://api.softhouse.app.br/api/v1/GitHub/oauth/callback",
                FrontUrl = "https://app.softhouse.app.br", WebBaseUrl = "https://github.test"
            }
        });
        return (new GitHubConnectionService(store, github, options, Config(), clock, NullLogger<GitHubConnectionService>.Instance), store, github, clock);
    }

    private static string StateFrom(string url) =>
        Uri.UnescapeDataString(url.Split("state=")[1].Split('&')[0]);

    // ── OAuth: liga/desliga, state e retorno ────────────────────────────────────────────────────────────

    [Fact]
    public async Task OAuth_is_off_without_the_client_secret_and_on_with_it()
    {
        var (off, _, _, _) = Build(clientSecret: "");
        var status = await off.GetOAuthStatusAsync(CancellationToken.None);
        Assert.False(status.Enabled);
        Assert.Contains("Client secret", status.Reason);
        await Assert.ThrowsAsync<DomainException>(() => off.StartOAuthAsync(Alex, "/", CancellationToken.None));

        var (on, _, _, _) = Build();
        Assert.True((await on.GetOAuthStatusAsync(CancellationToken.None)).Enabled);
    }

    [Fact]
    public async Task Start_builds_the_authorize_url_with_a_signed_state()
    {
        var (service, _, _, _) = Build();
        var start = await service.StartOAuthAsync(Alex, "/bancada/78723?tab=itens", CancellationToken.None);
        Assert.StartsWith("https://github.test/login/oauth/authorize?client_id=Ov23licNOQeVrVu0uITc", start.Url);
        Assert.Contains("redirect_uri=https%3A%2F%2Fapi.softhouse.app.br%2Fapi%2Fv1%2FGitHub%2Foauth%2Fcallback", start.Url);
        Assert.Contains("scope=repo%20read%3Aorg", start.Url);

        var back = service.CallbackRedirect("codigo123", StateFrom(start.Url), null);
        Assert.StartsWith("https://app.softhouse.app.br/bancada/78723?tab=itens&ghOauthCode=codigo123&ghOauthState=", back);
    }

    [Theory]
    [InlineData("//evil.example/x", "/")]
    [InlineData("https://evil.example", "/")]
    [InlineData("/\\evil", "/")]
    [InlineData("bancada", "/")]
    [InlineData("/home", "/home")]
    public void Return_path_is_only_a_path_of_the_front(string input, string expected) =>
        Assert.Equal(expected, GitHubConnectionService.SafeReturnPath(input));

    [Fact]
    public async Task Callback_with_a_forged_or_expired_state_returns_an_error_to_the_front()
    {
        var (service, _, _, clock) = Build();
        Assert.Equal("https://app.softhouse.app.br/?ghOauthError=state", service.CallbackRedirect("c", "forjado.abc", null));

        var start = await service.StartOAuthAsync(Alex, "/", CancellationToken.None);
        Assert.Contains("ghOauthError=access_denied", service.CallbackRedirect(null, StateFrom(start.Url), "access_denied"));
        clock.Now = clock.Now.AddMinutes(11);
        Assert.Contains("ghOauthError=state", service.CallbackRedirect("c", StateFrom(start.Url), null));
    }

    [Fact]
    public async Task Complete_only_for_the_same_person_who_started()
    {
        var (service, store, _, _) = Build();
        var state = StateFrom((await service.StartOAuthAsync(Alex, "/", CancellationToken.None)).Url);
        var e = await Assert.ThrowsAsync<DomainException>(() => service.CompleteOAuthAsync(Bia, "codigo", state, CancellationToken.None));
        Assert.Contains("outra pessoa", e.Message);
        Assert.Empty(store.States);
    }

    [Fact]
    public async Task Complete_saves_the_token_with_expiry_refresh_and_organization_access()
    {
        var (service, store, github, _) = Build();
        github.Respond = (req, body) => req.RequestUri!.AbsolutePath switch
        {
            "/login/oauth/access_token" when body.Contains("code=codigo") && body.Contains("client_secret=segredo-do-app") =>
                (HttpStatusCode.OK, """{"access_token":"ghu_novo000000000000000000","expires_in":28800,"refresh_token":"ghr_refresh0000000000000","refresh_token_expires_in":15897600,"token_type":"bearer"}"""),
            "/user" => (HttpStatusCode.OK, """{"login":"acbonfim"}"""),
            "/repos/electradv/edv-solvace" => (HttpStatusCode.Forbidden,
                """{"message":"Although you appear to have the correct authorization credentials, the `electradv` organization has enabled OAuth App access restrictions, meaning that data access to third-parties is limited."}"""),
            _ => (HttpStatusCode.NotFound, "{}")
        };
        var state = StateFrom((await service.StartOAuthAsync(Alex, "/", CancellationToken.None)).Url);

        var result = await service.CompleteOAuthAsync(Alex, "codigo", state, CancellationToken.None);

        Assert.True(result.Connected);
        Assert.Equal("acbonfim", result.Login);
        Assert.Equal("restricted", result.Access);
        Assert.Contains("ainda não aprovou o app PRMake", result.AccessMessage);
        Assert.Equal("https://github.test/settings/connections/applications/Ov23licNOQeVrVu0uITc", result.ApprovalUrl);
        var saved = store.States[Alex];
        Assert.Equal("ghu_novo000000000000000000", saved.Token);
        Assert.Equal(GitHubMethods.OAuth, saved.Method);
        Assert.Equal("ghr_refresh0000000000000", saved.RefreshToken);
        Assert.Equal(new DateTimeOffset(2026, 11, 29, 20, 0, 0, TimeSpan.Zero), saved.ExpiresAt);
    }

    // ── Renovação ──────────────────────────────────────────────────────────────────────────────────────

    private static GitHubConnectionState Expiring(DateTimeOffset now) => new()
    {
        Token = "ghu_velho00000000000000000", Method = GitHubMethods.OAuth, Recorded = true, Account = "acbonfim",
        ExpiresAt = now.AddMinutes(3), RefreshToken = "ghr_velho0000000000000000", RefreshExpiresAt = now.AddDays(100)
    };

    [Fact]
    public async Task Expiring_token_is_refreshed_once_even_with_parallel_requests()
    {
        var (service, store, github, clock) = Build();
        store.States[Alex] = Expiring(clock.Now);
        github.Respond = (req, body) => req.RequestUri!.AbsolutePath == "/login/oauth/access_token" && body.Contains("grant_type=refresh_token")
            ? (HttpStatusCode.OK, """{"access_token":"ghu_renovado0000000000000","expires_in":28800,"refresh_token":"ghr_novo00000000000000000"}""")
            : (HttpStatusCode.NotFound, "{}");

        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => service.ResolveTokenAsync(Alex, "ghu_velho00000000000000000", CancellationToken.None)));

        Assert.All(results, r => Assert.Equal(("ghu_renovado0000000000000", true), r));
        Assert.Single(github.Calls, c => c == "POST /login/oauth/access_token");
        Assert.Equal("ghr_novo00000000000000000", store.States[Alex].RefreshToken);
    }

    [Fact]
    public async Task Fresh_oauth_token_and_pasted_tokens_are_not_touched()
    {
        var (service, store, github, clock) = Build();
        store.States[Alex] = Expiring(clock.Now);
        store.States[Alex].ExpiresAt = clock.Now.AddHours(5);
        Assert.Equal(("ghu_velho00000000000000000", true), await service.ResolveTokenAsync(Alex, "ghu_velho00000000000000000", CancellationToken.None));
        // Token colado (sem registro, como antes da 0108): segue igual e não é renovável.
        Assert.Equal(("ghp_colado", false), await service.ResolveTokenAsync(Bia, "ghp_colado", CancellationToken.None));
        Assert.Empty(github.Calls);
        Assert.Equal(0, store.Saves);
    }

    [Fact]
    public async Task Revoked_refresh_token_marks_the_integration_to_reconnect()
    {
        var (service, store, github, clock) = Build();
        store.States[Alex] = Expiring(clock.Now);
        github.Respond = (_, _) => (HttpStatusCode.OK, """{"error":"bad_refresh_token","error_description":"The refresh token passed is incorrect or expired."}""");

        await Assert.ThrowsAsync<PersonalIntegrationRequiredException>(() => service.ResolveTokenAsync(Alex, "ghu_velho00000000000000000", CancellationToken.None));

        var saved = store.States[Alex];
        Assert.Null(saved.Token);
        Assert.Null(saved.RefreshToken);
        Assert.Equal("reconnect", saved.Status);
    }

    [Fact]
    public async Task GitHub_down_keeps_the_current_token()
    {
        var (service, store, github, clock) = Build();
        store.States[Alex] = Expiring(clock.Now);
        github.Respond = (_, _) => (HttpStatusCode.BadGateway, "<html>bad gateway</html>");

        Assert.Equal(("ghu_velho00000000000000000", true), await service.ResolveTokenAsync(Alex, "ghu_velho00000000000000000", CancellationToken.None));
        Assert.Equal("ghu_velho00000000000000000", store.States[Alex].Token);
        Assert.Equal(0, store.Saves);
    }

    [Fact]
    public async Task A_401_forces_a_refresh_and_a_second_401_reuses_what_another_request_renewed()
    {
        var (service, store, github, clock) = Build();
        store.States[Alex] = Expiring(clock.Now);
        store.States[Alex].ExpiresAt = clock.Now.AddHours(4);
        var n = 0;
        github.Respond = (_, _) => (HttpStatusCode.OK, $$"""{"access_token":"ghu_r{{++n}}000000000000000000","expires_in":28800}""");

        Assert.Equal("ghu_r1000000000000000000", await service.ForceRefreshAsync(Alex, "ghu_velho00000000000000000", CancellationToken.None));
        // Quem ainda tinha o token velho recebe o já renovado, sem outra renovação.
        Assert.Equal("ghu_r1000000000000000000", await service.ForceRefreshAsync(Alex, "ghu_velho00000000000000000", CancellationToken.None));
        Assert.Equal(1, n);
        Assert.Equal("ghr_velho0000000000000000", store.States[Alex].RefreshToken); // sem refresh novo na resposta: mantém
    }

    // ── Caminho B / conferência ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Gh_token_is_validated_and_saved_as_gh()
    {
        var (service, store, github, _) = Build();
        github.Respond = (req, _) => req.RequestUri!.AbsolutePath switch
        {
            "/user" => (HttpStatusCode.OK, """{"login":"acbonfim"}"""),
            "/repos/electradv/edv-solvace" => (HttpStatusCode.OK, """{"id":1}"""),
            _ => (HttpStatusCode.NotFound, "{}")
        };
        var result = await service.ConnectWithTokenAsync(Alex, "gho_abcdefghijklmnopqrstuvwxyz0123", GitHubMethods.Gh, CancellationToken.None);
        Assert.Equal(("acbonfim", "ok", GitHubMethods.Gh), (result.Login, result.Access, result.Method));
        Assert.Equal("gho_abcdefghijklmnopqrstuvwxyz0123", store.States[Alex].Token);
        Assert.Null(result.ApprovalUrl);
    }

    [Fact]
    public async Task Rejected_gh_token_is_not_saved()
    {
        var (service, store, github, _) = Build();
        github.Respond = (_, _) => (HttpStatusCode.Unauthorized, """{"message":"Bad credentials"}""");
        await Assert.ThrowsAsync<DomainException>(() => service.ConnectWithTokenAsync(Alex, "gho_abcdefghijklmnopqrstuvwxyz0123", GitHubMethods.Gh, CancellationToken.None));
        Assert.Empty(store.States);
    }

    [Fact]
    public async Task Disconnect_revokes_only_the_oauth_grant()
    {
        var (service, store, github, clock) = Build();
        github.Respond = (_, _) => (HttpStatusCode.NoContent, "");
        store.States[Alex] = Expiring(clock.Now);
        store.States[Bia] = new GitHubConnectionState { Token = "gho_daMaquina0000000000000", Method = GitHubMethods.Gh, Recorded = true };

        await service.DisconnectAsync(Alex, CancellationToken.None);
        await service.DisconnectAsync(Bia, CancellationToken.None);

        Assert.Equal(["DELETE /applications/Ov23licNOQeVrVu0uITc/grant"], github.Calls); // o token do gh é da máquina da pessoa: nunca revogado
        Assert.Empty(store.States);
    }

    [Theory]
    [InlineData(null, "https://api.github.com/")]
    [InlineData("https://api.github.com", "https://api.github.com/")]
    [InlineData("https://ghe.empresa.com", "https://ghe.empresa.com/api/v3/")]
    [InlineData("https://ghe.empresa.com/api/v3", "https://ghe.empresa.com/api/v3/")]
    public void Rest_base_follows_octokit_for_github_enterprise(string? configured, string expected) =>
        Assert.Equal(expected, GitHubConnectionStore.RestBase(configured).AbsoluteUri);

    [Theory]
    [InlineData(200, "", "ok")]
    [InlineData(403, "the `electradv` organization has enabled OAuth App access restrictions", "restricted")]
    [InlineData(403, "Resource protected by organization SAML enforcement. You must grant your OAuth token access to this organization.", "sso")]
    [InlineData(404, "{\"message\":\"Not Found\"}", "none")]
    public void Organization_access_is_classified_from_the_github_answer(int status, string body, string access) =>
        Assert.Equal(access, GitHubConnectionService.ClassifyAccess(status, body, "electradv", "acbonfim", GitHubMethods.OAuth).Access);

    [Fact]
    public void Grant_parsing_reads_tokens_and_errors()
    {
        var ok = GitHubConnectionService.ParseGrant("""{"access_token":"a","expires_in":"28800","refresh_token":"r","refresh_token_expires_in":15897600}""");
        Assert.Equal(("a", 28800, "r", 15897600), (ok.AccessToken, ok.ExpiresIn, ok.RefreshToken, ok.RefreshExpiresIn));
        var noExpiry = GitHubConnectionService.ParseGrant("""{"access_token":"a","token_type":"bearer","scope":"repo"}""");
        Assert.Null(noExpiry.ExpiresIn);
        var error = GitHubConnectionService.ParseGrant("""{"error":"bad_verification_code"}""");
        Assert.Equal(("bad_verification_code", true), (error.Error, error.Definitive));
    }

    // ── Chaves internas da integração pessoal ──────────────────────────────────────────────────────────

    [Fact]
    public void Internal_keys_survive_a_form_save_unless_the_secret_changes()
    {
        var stored = new Dictionary<string, string>
        {
            ["Token"] = "cifrado", ["Owner"] = "electradv", ["__method"] = "oauth", ["__account"] = "acbonfim", ["__refreshToken"] = "cifrado2"
        };
        var keep = new Dictionary<string, string> { ["Owner"] = "solvace" };
        UserIntegrationInternalKeys.Preserve(stored, keep, sensitiveChanged: false);
        Assert.Equal(["Owner", "__account", "__method", "__refreshToken"], keep.Keys.Order(StringComparer.Ordinal));

        var replaced = new Dictionary<string, string> { ["Token"] = "novo" };
        UserIntegrationInternalKeys.Preserve(stored, replaced, sensitiveChanged: true);
        Assert.Equal(["Token"], replaced.Keys);
    }

    [Fact]
    public void Connection_summary_never_carries_secrets()
    {
        var connection = UserIntegrationInternalKeys.ToConnection(new Dictionary<string, string>
        {
            ["Token"] = "ghu_x", ["__method"] = "oauth", ["__account"] = "acbonfim", ["__refreshToken"] = "ghr_x",
            ["__expiresAt"] = "2026-11-29T20:00:00.0000000Z", ["__access"] = "restricted", ["__organization"] = "electradv"
        })!;
        Assert.Equal(("oauth", "acbonfim", "restricted", true), (connection.Method, connection.Account, connection.Access, connection.Renewable));
        Assert.Equal(new DateTimeOffset(2026, 11, 29, 20, 0, 0, TimeSpan.Zero), connection.ExpiresAt);
        Assert.Null(UserIntegrationInternalKeys.ToConnection(new Dictionary<string, string> { ["Token"] = "ghp_colado" }));
        Assert.True(SensitiveFieldPolicy.IsSensitive(UserIntegrationInternalKeys.RefreshToken)); // gravado criptografado
    }

    // ── Canal local: token curto ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void Local_token_is_valid_for_its_purpose_for_five_minutes()
    {
        var clock = new Clock(DateTimeOffset.UtcNow);
        var tokens = new LocalChannelTokens(Config(), clock);
        var (token, expires) = tokens.Issue(Alex, "github");

        Assert.Equal(clock.Now.AddMinutes(5).ToUnixTimeSeconds(), expires.ToUnixTimeSeconds());
        Assert.Equal(Alex, tokens.Validate(token, "github")!.U);
        Assert.Null(tokens.Validate(token, "accesses"));               // outro propósito
        Assert.Null(tokens.Validate(token[..^2] + "xx", "github"));    // adulterado
        clock.Now = clock.Now.AddMinutes(6);
        Assert.Null(tokens.Validate(token, "github"));                 // vencido
    }

    [Theory]
    [InlineData("github", true)]
    [InlineData("accesses", true)]
    [InlineData("GitHub", false)]
    [InlineData("../x", false)]
    [InlineData("", false)]
    public void Local_token_purposes_are_simple_names(string purpose, bool valid) =>
        Assert.Equal(valid, LocalChannelTokens.IsValidPurpose(purpose));

    [Fact]
    public void Tickets_signed_for_one_use_do_not_open_another()
    {
        var a = SignedTicket.DeriveKey(Secret, "local-channel");
        var b = SignedTicket.DeriveKey(Secret, "github-oauth-state");
        var ticket = SignedTicket.Create(a, new LocalChannelTokens.LocalTicket(Alex, "github", long.MaxValue, "n"));
        Assert.NotNull(SignedTicket.Read<LocalChannelTokens.LocalTicket>(a, ticket));
        Assert.Null(SignedTicket.Read<LocalChannelTokens.LocalTicket>(b, ticket));
        Assert.Throws<InvalidOperationException>(() => SignedTicket.DeriveKey("", "x"));
    }
}
