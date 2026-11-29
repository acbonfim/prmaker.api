using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Configuration;
using solvace.github.domain.Options;
using solvace.github.application.Services;
using solvace.github.application.Contract;
using solvace.github.application.Connection;

namespace solvace.github.application.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddGitHubModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpClient();
        services.TryAddSingleton(TimeProvider.System);
        // 0108: conexão do GitHub (OAuth, gh do executor, token colado) e renovação do token do app OAuth.
        services.AddScoped<IGitHubConnectionStore, GitHubConnectionStore>();
        services.AddScoped<IGitHubConnectionService, GitHubConnectionService>();
        services.AddScoped<IGitHubService, GitHubService>();
        services.AddScoped<IPullRequestGithubApplication, PullRequestGithubApplication>();
        services.Configure<GitHubOptions>(configuration.GetSection(GitHubOptions.SectionName));
        services.AddOptions<GitHubOptions>()
            .ValidateOnStart();
        return services;
    }
}
