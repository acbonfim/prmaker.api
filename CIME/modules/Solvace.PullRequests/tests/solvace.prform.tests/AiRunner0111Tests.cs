using solvace.ai.application.Contract;
using solvace.ai.application.Services;
using solvace.ai.domain.Requests;
using solvace.ai.domain.Responses;
using solvace.prform.application.UserIntegrations;
using solvace.prform.domain.Entities;
using solvace.prform.Execution;
using solvace.prform.PluginSettings;
using Xunit;

namespace solvace.prform.tests;

/// <summary>
/// 0111: IA da tela pelo executor — o roteamento provedor × executor (padrão pela existência da chave), a recusa clara sem
/// executor, o executor sempre de QUEM PEDIU (card 78723) e quem já tem a chave continuando no provedor sem mudança.
/// </summary>
public class AiRunner0111Tests
{
    private static readonly Guid Alex = Guid.NewGuid();

    // ── Decisão pura ────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(AIRunner.Auto, true, true, AIRoute.Provider)]      // tem chave: continua no provedor (não muda nada)
    [InlineData(AIRunner.Auto, true, false, AIRoute.Provider)]
    [InlineData(AIRunner.Auto, false, true, AIRoute.Executor)]     // sem chave e com executor: executor
    [InlineData(AIRunner.Auto, false, false, AIRoute.Provider)]    // sem os dois: provedor (pede a chave, como hoje)
    [InlineData(AIRunner.Provider, false, true, AIRoute.Provider)] // escolheu o provedor: fica nele
    [InlineData(AIRunner.Executor, true, false, AIRoute.Executor)] // escolheu o executor: vai a ele (e explica se não houver)
    public void Route_by_mode_key_and_executor(string mode, bool hasKey, bool hasExecutor, AIRoute expected) =>
        Assert.Equal(expected, AIRunner.Decide(mode, hasKey, hasExecutor));

    [Theory]
    [InlineData(null, AIRunner.Auto)]
    [InlineData("", AIRunner.Auto)]
    [InlineData("qualquer", AIRunner.Auto)]
    [InlineData(" Executor ", AIRunner.Executor)]
    [InlineData("claude code", AIRunner.Executor)]
    [InlineData("provider", AIRunner.Provider)]
    [InlineData("Provedor", AIRunner.Provider)]
    public void Mode_is_normalized_and_falls_back_to_auto(string? value, string expected) =>
        Assert.Equal(expected, AIRunner.Normalize(value));

    [Fact]
    public void Mode_is_a_closed_choice_in_the_catalog_and_the_executor_settings_are_cataloged()
    {
        var def = Assert.Single(PluginSettingsCatalog.Fields, f => f.Key == AIRunner.Key);
        Assert.Equal(PluginSettingsCatalog.Ai, def.Plugin);
        Assert.Equal(SettingTypes.Enum, def.Type);
        Assert.False(def.AllowCustom);
        Assert.Equal([AIRunner.Auto, AIRunner.Provider, AIRunner.Executor], def.Options!.Select(o => o.Value));
        Assert.Equal(AIRunner.Auto, def.Default);
        foreach (var key in new[] { "AiExecutorModel", "AiExecutorEffort", "AiExecutorTimeoutSeconds" })
            Assert.Single(PluginSettingsCatalog.Fields, f => f.Key == key);
    }

    [Theory]
    [InlineData(5, ExecutorAIRunner.MinTimeoutSeconds)]
    [InlineData(180, 180)]
    [InlineData(900, ExecutorAIRunner.MaxTimeoutSeconds)]
    public void Wait_stays_below_the_cloud_run_limit(int configured, int expected) =>
        Assert.Equal(expected, ExecutorAIRunner.ClampTimeout(configured));

    // ── Resolver + serviço roteado ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task With_a_provider_key_the_action_stays_on_the_provider_and_the_executor_is_not_even_checked()
    {
        var (service, provider, executor) = Build(ai: Config(("Provider", "Claude")), providerPlugin: Config(("ApiKey", "sk-ant-x")),
            executor: new FakeExecutor(new AIExecutorStatus(true, true, "mac-alex", null)));

        var result = await service.GenerateContentAsync("gere o RCA");

        Assert.Equal("provedor", result!.Content);
        Assert.Equal(1, provider.Calls);
        Assert.Empty(executor.Generated);
        Assert.Equal(0, executor.StatusCalls);
    }

    [Fact]
    public async Task Without_a_key_and_with_an_executor_the_action_runs_on_the_executor_of_who_asked()
    {
        var (service, provider, executor) = Build(ai: Config(("Provider", "Claude")), providerPlugin: null,
            executor: new FakeExecutor(new AIExecutorStatus(true, true, "mac-alex", null)));

        var result = await service.GenerateContentAsync("gere o RCA");

        Assert.Equal("executor", result!.Content);
        Assert.Equal(AIRunner.ExecutorProvider, result.Provider);
        Assert.Equal(0, provider.Calls);
        var (user, prompt) = Assert.Single(executor.Generated);
        Assert.Equal(Alex, user); // sempre o usuário da requisição — nunca outra pessoa
        Assert.Equal("gere o RCA", prompt);
    }

    [Fact]
    public async Task AI_configurations_never_filled_still_goes_to_the_executor()
    {
        var (service, provider, executor) = Build(ai: null, providerPlugin: null,
            executor: new FakeExecutor(new AIExecutorStatus(true, false, "mac-alex", "offline")));

        await service.GenerateContentAsync("resuma");

        Assert.Equal(0, provider.Calls);
        Assert.Single(executor.Generated); // o executor (offline) responde com a mensagem clara — sem cair na chave de ninguém
    }

    [Fact]
    public async Task Without_key_and_without_executor_it_asks_for_the_key_as_before()
    {
        var (service, provider, executor) = Build(ai: Config(("Provider", "Claude")), providerPlugin: null,
            executor: new FakeExecutor(new AIExecutorStatus(false, false, null, "sem executor")));

        await service.GenerateContentAsync("resuma");

        Assert.Equal(1, provider.Calls); // o provedor lança o 403 de integração pessoal, como sempre
        Assert.Empty(executor.Generated);
    }

    [Fact]
    public async Task Chosen_executor_wins_even_with_a_key_and_chosen_provider_wins_without_a_key()
    {
        var exec = new FakeExecutor(new AIExecutorStatus(true, true, "mac-alex", null));
        var (s1, p1, _) = Build(ai: Config(("Provider", "Claude"), (AIRunner.Key, "executor")), providerPlugin: Config(("ApiKey", "sk")), executor: exec);
        await s1.GenerateContentAsync("x");
        Assert.Equal(0, p1.Calls);
        Assert.Single(exec.Generated);

        var exec2 = new FakeExecutor(new AIExecutorStatus(true, true, "mac-alex", null));
        var (s2, p2, _) = Build(ai: Config(("Provider", "Claude"), (AIRunner.Key, "provider")), providerPlugin: null, executor: exec2);
        await s2.GenerateContentAsync("x");
        Assert.Equal(1, p2.Calls);
        Assert.Empty(exec2.Generated);
    }

    [Fact]
    public async Task Outside_an_authenticated_request_it_never_goes_to_an_executor()
    {
        var exec = new FakeExecutor(new AIExecutorStatus(true, true, "mac-alex", null));
        var (service, provider, _) = Build(ai: Config(("Provider", "Claude"), (AIRunner.Key, "executor")), providerPlugin: null, executor: exec, authenticated: false);

        await service.GenerateContentAsync("x");

        Assert.Equal(1, provider.Calls);
        Assert.Empty(exec.Generated);
    }

    [Fact]
    public async Task Executor_route_refuses_attachments_with_a_clear_message()
    {
        var exec = new FakeExecutor(new AIExecutorStatus(true, true, "mac-alex", null));
        var (service, _, _) = Build(ai: Config(("Provider", "Claude")), providerPlugin: null, executor: exec);

        var result = await service.GenerateContentAsync("x", [new AIAttachment("a.png", "image/png", [1])]);

        Assert.Contains("anexos", result!.Error);
        Assert.Empty(exec.Generated);
    }

    // ── Fakes ───────────────────────────────────────────────────────────────────────────────────

    private static Dictionary<string, string> Config(params (string Key, string Value)[] values) =>
        values.ToDictionary(v => v.Key, v => v.Value, StringComparer.OrdinalIgnoreCase);

    private static (RoutedAIService Service, FakeProvider Provider, FakeExecutor Executor) Build(Dictionary<string, string>? ai,
        Dictionary<string, string>? providerPlugin, FakeExecutor executor, bool authenticated = true)
    {
        var resolver = new FakeResolver(ai, providerPlugin, authenticated ? Alex : null);
        var provider = new FakeProvider();
        var runner = new AIRunnerResolver(resolver, executor);
        return (new RoutedAIService(provider, runner, resolver, executor), provider, executor);
    }

    /// <summary>Plugin pessoal não preenchido = PersonalIntegrationRequiredException (como o resolver real).</summary>
    private sealed class FakeResolver(Dictionary<string, string>? ai, Dictionary<string, string>? provider, Guid? user) : IPluginConfigurationResolver
    {
        public Guid? CurrentUserExternalId => user;

        public Task<PluginConfiguration> GetEffectiveConfigurationAsync(string pluginName, CancellationToken cancellationToken = default)
        {
            var values = pluginName == "AI Configurations" ? ai : pluginName.EndsWith(" Plugin") ? provider : null;
            if (values is null) throw new PersonalIntegrationRequiredException([pluginName]);
            return Task.FromResult(new PluginConfiguration(new List<IDictionary<string, string>> { values }));
        }
    }

    private sealed class FakeProvider : IProviderAIService
    {
        public int Calls;
        public Task<AIGenerateResponse?> GenerateContentAsync(string prompt, CancellationToken cancellationToken = default) =>
            GenerateContentAsync(prompt, [], cancellationToken);
        public Task<AIGenerateResponse?> GenerateContentAsync(string prompt, IReadOnlyList<AIAttachment> attachments, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult<AIGenerateResponse?>(new AIGenerateResponse { Content = "provedor", Provider = "Claude" });
        }
    }

    private sealed class FakeExecutor(AIExecutorStatus status) : IAIExecutorRunner
    {
        public int StatusCalls;
        public List<(Guid User, string Prompt)> Generated { get; } = [];

        public Task<AIExecutorStatus> GetStatusAsync(Guid userId, CancellationToken cancellationToken)
        {
            StatusCalls++;
            return Task.FromResult(status);
        }

        public Task<AIGenerateResponse> GenerateAsync(Guid userId, string prompt, CancellationToken cancellationToken)
        {
            Generated.Add((userId, prompt));
            return Task.FromResult(status.Online
                ? new AIGenerateResponse { Content = "executor", Provider = AIRunner.ExecutorProvider }
                : new AIGenerateResponse { Error = status.Reason, ErrorCode = AIRunner.ExecutorUnavailableCode });
        }
    }
}
