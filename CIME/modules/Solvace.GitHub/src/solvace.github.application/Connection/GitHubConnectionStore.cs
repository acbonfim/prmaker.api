using System.Globalization;
using solvace.prform.application;
using solvace.prform.application.UserIntegrations;
using solvace.prform.domain.Entities;
using solvace.prform.domain.Extensions;
using K = solvace.prform.application.UserIntegrations.UserIntegrationInternalKeys;

namespace solvace.github.application.Connection;

/// <summary>Chaves do plugin "Github Configurations" usadas pela conexão (0108).</summary>
public static class GitHubPluginKeys
{
    public const string PluginName = "Github Configurations";
    public const string Token = "Token";
    public const string Owner = "Owner";
    public const string Repo = "Repo";
    public const string ApiBaseUrl = "ApiBaseUrl";
    /// <summary>Client ID do app OAuth (campo fixo e oculto, semeado pela migração SeedGitHubOAuth0108).</summary>
    public const string OAuthClientId = "OAuthClientId";
    /// <summary>Escopos pedidos na autorização (padrão <see cref="DefaultScopes"/>).</summary>
    public const string OAuthScopes = "OAuthScopes";
    public const string DefaultScopes = "repo read:org";
}

/// <summary>Configuração do plugin do GitHub como a conexão precisa (global + o que for do usuário).</summary>
public sealed record GitHubSettings(int PluginId, bool Personal, bool TokenIsUserField, string? ClientId, string Scopes,
    string Owner, string Repo, Uri ApiBase);

/// <summary>Token do GitHub do usuário e como ele foi obtido (chaves internas da integração pessoal).</summary>
public sealed class GitHubConnectionState
{
    public string? Token { get; set; }
    /// <summary><c>oauth</c> | <c>gh</c> | <c>token</c> — sem registro (token colado antes da 0108) = <c>token</c>.</summary>
    public string Method { get; set; } = GitHubMethods.Token;
    public bool Recorded { get; set; }
    public string? Account { get; set; }
    public string Status { get; set; } = "ok";
    public DateTimeOffset? ExpiresAt { get; set; }
    public string? RefreshToken { get; set; }
    public DateTimeOffset? RefreshExpiresAt { get; set; }
    public string? Access { get; set; }
    public string? AccessMessage { get; set; }
    public string? Organization { get; set; }
    public DateTimeOffset? CheckedAt { get; set; }
}

public static class GitHubMethods
{
    public const string OAuth = "oauth";
    public const string Gh = "gh";
    public const string Token = "token";
}

/// <summary>Onde a conexão do GitHub mora: a integração pessoal do usuário (segredos criptografados pela aplicação dela).</summary>
public interface IGitHubConnectionStore
{
    /// <summary>null = plugin do GitHub não existe.</summary>
    Task<GitHubSettings?> GetSettingsAsync(Guid? user, CancellationToken cancellationToken);
    Task<GitHubConnectionState> ReadAsync(Guid user, bool fresh, CancellationToken cancellationToken);
    /// <summary>Grava o token e as chaves internas (substitui as anteriores) e completa os campos do usuário ainda vazios com o valor sugerido do admin.</summary>
    Task SaveAsync(Guid user, GitHubConnectionState state, CancellationToken cancellationToken);
    /// <summary>Apaga o token e as chaves internas.</summary>
    Task ClearAsync(Guid user, CancellationToken cancellationToken);
    /// <summary>Uma renovação por vez por usuário, em todas as instâncias.</summary>
    Task<T> WithRefreshLockAsync<T>(Guid user, Func<Task<T>> action, CancellationToken cancellationToken);
}

public class GitHubConnectionStore(IUserPluginConfigurationApplication users, IPluginCacheManager plugins) : IGitHubConnectionStore
{
    public async Task<GitHubSettings?> GetSettingsAsync(Guid? user, CancellationToken cancellationToken)
    {
        var plugin = await FindAsync(cancellationToken);
        if (plugin is null)
            return null;
        var global = new Dictionary<string, string>(plugin.Configurations?.GetAllConfigurations() ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
        var effective = new Dictionary<string, string>(global, StringComparer.OrdinalIgnoreCase);
        if (plugin.IsPersonal && user is { } id)
        {
            // O que a pessoa salvou vale por cima; campo dela ainda vazio fica com o valor do admin (a mesma sugestão que o
            // formulário mostra e que SaveAsync grava ao conectar).
            var mine = (await users.GetUserValuesAsync(id, cancellationToken)).For(plugin.Id);
            foreach (var (k, v) in users.BuildEffectiveValues(plugin, mine))
                if (!string.IsNullOrWhiteSpace(v)) effective[k] = v;
        }
        string V(IReadOnlyDictionary<string, string> d, string k) =>
            d.FirstOrDefault(p => string.Equals(p.Key, k, StringComparison.OrdinalIgnoreCase)).Value?.Trim() ?? string.Empty;
        var apiBase = RestBase(V(effective, GitHubPluginKeys.ApiBaseUrl));
        var scopes = V(global, GitHubPluginKeys.OAuthScopes);
        return new GitHubSettings(plugin.Id, plugin.IsPersonal,
            plugin.IsPersonal && global.Keys.Any(k => string.Equals(k, GitHubPluginKeys.Token, StringComparison.OrdinalIgnoreCase)) && plugin.IsUserField(GitHubPluginKeys.Token),
            V(global, GitHubPluginKeys.OAuthClientId) is { Length: > 0 } clientId ? clientId : null,
            scopes.Length > 0 ? scopes : GitHubPluginKeys.DefaultScopes,
            V(effective, GitHubPluginKeys.Owner), V(effective, GitHubPluginKeys.Repo), apiBase);
    }

    /// <summary>
    /// Base da API REST como o Octokit usa: api.github.com como está; GitHub Enterprise (ApiBaseUrl do plugin) em
    /// <c>&lt;host&gt;/api/v3/</c>.
    /// </summary>
    public static Uri RestBase(string? apiBaseUrl)
    {
        if (!Uri.TryCreate(apiBaseUrl, UriKind.Absolute, out var custom))
            return new Uri("https://api.github.com/");
        var text = custom.AbsoluteUri.EndsWith('/') ? custom.AbsoluteUri : custom.AbsoluteUri + "/";
        if (string.Equals(custom.Host, "api.github.com", StringComparison.OrdinalIgnoreCase) || text.EndsWith("/api/v3/", StringComparison.OrdinalIgnoreCase))
            return new Uri(text);
        return new Uri(new Uri(text), "api/v3/");
    }

    public async Task<GitHubConnectionState> ReadAsync(Guid user, bool fresh, CancellationToken cancellationToken)
    {
        var plugin = await FindAsync(cancellationToken);
        if (plugin is null || !plugin.IsPersonal)
            return new GitHubConnectionState();
        var values = (await users.GetUserValuesAsync(user, cancellationToken, bypassCache: fresh)).For(plugin.Id);
        return ToState(values);
    }

    /// <summary>Valores guardados → estado (público para os testes).</summary>
    public static GitHubConnectionState ToState(IReadOnlyDictionary<string, string> values)
    {
        string? V(string k) => values.FirstOrDefault(p => string.Equals(p.Key, k, StringComparison.OrdinalIgnoreCase)).Value is { Length: > 0 } v ? v : null;
        DateTimeOffset? D(string k) => DateTimeOffset.TryParse(V(k), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null;
        return new GitHubConnectionState
        {
            Token = V(GitHubPluginKeys.Token),
            Method = V(K.Method) ?? GitHubMethods.Token,
            Recorded = V(K.Method) is not null,
            Account = V(K.Account),
            Status = V(K.Status) ?? "ok",
            ExpiresAt = D(K.ExpiresAt),
            RefreshToken = V(K.RefreshToken),
            RefreshExpiresAt = D(K.RefreshExpiresAt),
            Access = V(K.Access),
            AccessMessage = V(K.AccessMessage),
            Organization = V(K.Organization),
            CheckedAt = D(K.CheckedAt)
        };
    }

    /// <summary>Estado → valores a gravar (null apaga). Público para os testes.</summary>
    public static Dictionary<string, string?> ToValues(GitHubConnectionState s)
    {
        static string? Date(DateTimeOffset? d) => d?.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
        return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            [GitHubPluginKeys.Token] = s.Token,
            [K.Method] = s.Method,
            [K.Account] = s.Account,
            [K.Status] = s.Status,
            [K.ExpiresAt] = Date(s.ExpiresAt),
            [K.RefreshToken] = s.RefreshToken,
            [K.RefreshExpiresAt] = Date(s.RefreshExpiresAt),
            [K.Access] = s.Access,
            [K.AccessMessage] = s.AccessMessage,
            [K.Organization] = s.Organization,
            [K.CheckedAt] = Date(s.CheckedAt)
        };
    }

    public async Task SaveAsync(Guid user, GitHubConnectionState state, CancellationToken cancellationToken)
    {
        var plugin = await RequirePersonalAsync(cancellationToken);
        var values = ToValues(state);
        // Conectou por um botão: os campos do usuário ainda vazios recebem a sugestão do admin (a mesma que o formulário
        // preencheria) — senão a integração ficaria "pendente" por causa do Owner/Repo que ninguém digitou.
        if (!string.IsNullOrEmpty(state.Token))
        {
            var mine = (await users.GetUserValuesAsync(user, cancellationToken, bypassCache: true)).For(plugin.Id);
            foreach (var (key, globalValue) in plugin.Configurations?.GetAllConfigurations() ?? new Dictionary<string, string>())
                if (plugin.IsUserField(key) && !plugin.IsOptionalField(key) && !K.IsInternal(key) && !values.ContainsKey(key)
                    && !solvace.prform.application.Security.SensitiveFieldPolicy.IsSensitive(key)
                    && !string.IsNullOrWhiteSpace(globalValue) && !(mine.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v)))
                    values[key] = globalValue;
        }
        await users.SetSystemValuesAsync(user, plugin.Id, values, replaceInternal: true, cancellationToken);
    }

    public async Task ClearAsync(Guid user, CancellationToken cancellationToken)
    {
        var plugin = await RequirePersonalAsync(cancellationToken);
        await users.SetSystemValuesAsync(user, plugin.Id,
            new Dictionary<string, string?> { [GitHubPluginKeys.Token] = null }, replaceInternal: true, cancellationToken);
    }

    public Task<T> WithRefreshLockAsync<T>(Guid user, Func<Task<T>> action, CancellationToken cancellationToken) =>
        users.WithUserLockAsync(user, "github-refresh", action, cancellationToken);

    private async Task<Plugin> RequirePersonalAsync(CancellationToken cancellationToken) =>
        await FindAsync(cancellationToken) is { IsPersonal: true } plugin
            ? plugin
            : throw new DomainException("O GitHub não está configurado como integração pessoal — fale com o administrador.");

    private async Task<Plugin?> FindAsync(CancellationToken cancellationToken)
    {
        Plugin? Find() => plugins.GetCachedPlugins()?
            .FirstOrDefault(p => !p.IsDeleted && string.Equals(p.Description, GitHubPluginKeys.PluginName, StringComparison.OrdinalIgnoreCase));
        if (Find() is { } plugin)
            return plugin;
        await plugins.RefreshPluginsAsync(cancellationToken);
        return Find();
    }
}
