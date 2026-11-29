using System.Security.Cryptography;
using Cime.BuildingBlocks.Cache;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using solvace.prform.application.Security;
using solvace.prform.domain.Entities;
using solvace.prform.domain.Extensions;
using solvace.prform.domain.Requests;
using solvace.prform.domain.Responses;
using solvace.prform.Infra.Contexts;

namespace solvace.prform.application.UserIntegrations;

/// <summary>Valores já descriptografados de um usuário: pluginId → { chave: valor }.</summary>
public sealed class UserPluginValues
{
    public Dictionary<int, Dictionary<string, string>> Values { get; init; } = new();
    public Dictionary<int, DateTimeOffset?> UpdatedAt { get; init; } = new();

    public Dictionary<string, string> For(int pluginId) =>
        Values.TryGetValue(pluginId, out var v) ? v : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

public interface IUserPluginConfigurationApplication
{
    Task<IReadOnlyList<UserIntegrationResponse>> ListAsync(Guid userExternalId, CancellationToken cancellationToken);
    Task<UserIntegrationResponse> SaveAsync(Guid userExternalId, int pluginId, SaveUserIntegrationRequest request, CancellationToken cancellationToken);
    Task<UserIntegrationStatusResponse> GetStatusAsync(Guid userExternalId, CancellationToken cancellationToken);

    /// <summary>Valores do usuário (cache; bypassCache relê do banco).</summary>
    Task<UserPluginValues> GetUserValuesAsync(Guid userExternalId, CancellationToken cancellationToken, bool bypassCache = false);

    /// <summary>Plugins de uso pessoal ativos (não excluídos).</summary>
    Task<IReadOnlyList<Plugin>> GetPersonalPluginsAsync(CancellationToken cancellationToken);

    /// <summary>Configurado = todos os campos DO USUÁRIO preenchidos (os fixos vêm do global).</summary>
    bool IsConfigured(Plugin plugin, IReadOnlyDictionary<string, string> userValues);

    /// <summary>
    /// Configuração efetiva de um plugin pessoal: campos fixos com o valor global + campos do
    /// usuário com o valor dele (sem fallback para o global, exceto os opcionais com
    /// UseGlobalDefault — feature 0011).
    /// </summary>
    Dictionary<string, string> BuildEffectiveValues(Plugin plugin, IReadOnlyDictionary<string, string> userValues);

    /// <summary>
    /// 0108: grava valores vindos do servidor (ex.: a conexão do GitHub pelo OAuth ou pelo gh do executor) — campos do
    /// usuário do modelo e chaves internas <see cref="UserIntegrationInternalKeys.Prefix"/> (fora do formulário). null
    /// remove a chave; sensíveis vão criptografados. <paramref name="replaceInternal"/> apaga as internas antes.
    /// </summary>
    Task SetSystemValuesAsync(Guid userExternalId, int pluginId, IReadOnlyDictionary<string, string?> values, bool replaceInternal,
        CancellationToken cancellationToken);

    /// <summary>
    /// 0108: roda <paramref name="action"/> com um lock por usuário e assunto válido em todas as instâncias (advisory lock
    /// de sessão do PostgreSQL, espera com prazo) — ex.: uma renovação do token do GitHub por vez por usuário.
    /// </summary>
    Task<T> WithUserLockAsync<T>(Guid userExternalId, string scope, Func<Task<T>> action, CancellationToken cancellationToken);
}

/// <summary>
/// 0108: chaves internas de uma integração pessoal — gravadas pelo servidor junto com os valores do usuário, nunca pelo
/// formulário, e fora do modelo do plugin (não contam para "configurado" nem viram campo). Ex.: como o token do GitHub foi
/// obtido (<c>oauth</c> | <c>gh</c> | <c>token</c>), o login, a validade e o refresh token (sensível, criptografado).
/// Salvar pelo formulário um campo sensível novo (ou apagá-lo) descarta todas: elas descreviam o segredo anterior.
/// </summary>
public static class UserIntegrationInternalKeys
{
    public const string Prefix = "__";
    public const string Method = "__method";
    public const string Account = "__account";
    public const string Status = "__status";
    public const string ExpiresAt = "__expiresAt";
    public const string RefreshToken = "__refreshToken";
    public const string RefreshExpiresAt = "__refreshExpiresAt";
    public const string Access = "__access";
    public const string AccessMessage = "__accessMessage";
    public const string Organization = "__organization";
    public const string CheckedAt = "__checkedAt";

    public static bool IsInternal(string key) => key.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>
    /// Valores a gravar ao salvar pelo formulário: as chaves internas guardadas continuam, salvo quando o pedido troca ou
    /// apaga um campo sensível (<paramref name="sensitiveChanged"/>).
    /// </summary>
    public static void Preserve(IReadOnlyDictionary<string, string> stored, IDictionary<string, string> result, bool sensitiveChanged)
    {
        if (sensitiveChanged)
            return;
        foreach (var (k, v) in stored)
            if (IsInternal(k) && !string.IsNullOrEmpty(v))
                result[k] = v;
    }

    /// <summary>Resumo não sensível da conexão para a tela (null = integração sem chaves internas, ex.: token colado antes da 0108).</summary>
    public static UserIntegrationConnectionResponse? ToConnection(IReadOnlyDictionary<string, string> values)
    {
        string? V(string k) => values.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;
        DateTimeOffset? D(string k) => DateTimeOffset.TryParse(V(k), System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : null;
        if (V(Method) is not { } method)
            return null;
        return new UserIntegrationConnectionResponse
        {
            Method = method,
            Account = V(Account),
            Status = V(Status) ?? "ok",
            ExpiresAt = D(ExpiresAt),
            Renewable = V(RefreshToken) is not null,
            Access = V(Access),
            AccessMessage = V(AccessMessage),
            Organization = V(Organization),
            CheckedAt = D(CheckedAt)
        };
    }
}

/// <summary>
/// "Minhas integrações": valores de cada usuário para os plugins de uso pessoal. Os campos vêm
/// do plugin global (modelo); segredos são gravados criptografados (contexto = plugin + usuário)
/// e nunca voltam na resposta. Cache por usuário com a versão global na chave (recarga de
/// plugin invalida todos) e remoção ao salvar.
/// </summary>
public class UserPluginConfigurationApplication : IUserPluginConfigurationApplication
{
    // Menor que os 24 h do cache global: com várias instâncias (Cloud Run), o que o usuário salva
    // numa instância só chega às outras quando o cache delas expira.
    private const int UserCacheMinutes = 30;

    private readonly DefaultContext _context;
    private readonly IPluginCacheManager _pluginCacheManager;
    private readonly ISecretProtector _secretProtector;
    private readonly ICacheService _cacheService;
    private readonly ILogger<UserPluginConfigurationApplication> _logger;

    public UserPluginConfigurationApplication(DefaultContext context, IPluginCacheManager pluginCacheManager,
        ISecretProtector secretProtector, ICacheService cacheService, ILogger<UserPluginConfigurationApplication> logger)
    {
        _context = context;
        _pluginCacheManager = pluginCacheManager;
        _secretProtector = secretProtector;
        _cacheService = cacheService;
        _logger = logger;
    }

    public async Task<IReadOnlyList<Plugin>> GetPersonalPluginsAsync(CancellationToken cancellationToken)
    {
        var plugins = _pluginCacheManager.GetCachedPlugins();
        if (plugins is null)
        {
            await _pluginCacheManager.RefreshPluginsAsync(cancellationToken);
            plugins = _pluginCacheManager.GetCachedPlugins() ?? Enumerable.Empty<Plugin>();
        }

        // O cache só tem plugins não excluídos; desmarcado como pessoal = não aparece (spec 8).
        return plugins.Where(p => p.IsPersonal && !p.IsDeleted).OrderBy(p => p.Description).ToList();
    }

    public async Task<IReadOnlyList<UserIntegrationResponse>> ListAsync(Guid userExternalId, CancellationToken cancellationToken)
    {
        var plugins = await GetPersonalPluginsAsync(cancellationToken);
        var values = await GetUserValuesAsync(userExternalId, cancellationToken);
        return plugins.Select(p => ToResponse(p, values)).ToList();
    }

    public async Task<UserIntegrationStatusResponse> GetStatusAsync(Guid userExternalId, CancellationToken cancellationToken)
    {
        var plugins = await GetPersonalPluginsAsync(cancellationToken);
        var values = await GetUserValuesAsync(userExternalId, cancellationToken);

        // Opcionais (ex.: Teams) não bloqueiam a tela: só o recurso deles fica indisponível.
        var pending = plugins
            .Where(p => !p.IsOptional && !IsConfigured(p, values.For(p.Id)))
            .Select(p => new UserIntegrationPendingResponse { PluginId = p.Id, Description = p.Description })
            .ToList();

        return new UserIntegrationStatusResponse { Ready = pending.Count == 0, Pending = pending };
    }

    public async Task<UserIntegrationResponse> SaveAsync(Guid userExternalId, int pluginId, SaveUserIntegrationRequest request, CancellationToken cancellationToken)
    {
        if (userExternalId == Guid.Empty)
            throw new DomainException("Usuário não identificado");

        var plugin = (await GetPersonalPluginsAsync(cancellationToken)).FirstOrDefault(p => p.Id == pluginId)
                     ?? throw new DomainException($"Plugin {pluginId} não é de uso pessoal ou não existe");

        var templateKeys = TemplateKeys(plugin);
        var incoming = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in request.Values ?? new())
            incoming[k.Trim()] = v; // chaves repetidas com caixa diferente: vale a última

        var unknown = incoming.Keys.Where(k => !templateKeys.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList();
        if (unknown.Count > 0)
            throw new DomainException($"Campos que não existem no plugin {plugin.Description}: {string.Join(", ", unknown)}");

        var fixedKeys = incoming.Keys.Where(k => !plugin.IsUserField(k)).ToList();
        if (fixedKeys.Count > 0)
            throw new DomainException($"Campos definidos pelo administrador não podem ser alterados: {string.Join(", ", fixedKeys)}");

        var entity = await _context.UserPluginConfigurations
            .FirstOrDefaultAsync(x => x.PluginId == pluginId && x.UserExternalId == userExternalId, cancellationToken);
        var stored = Deserialize(entity?.Options);
        var context = ProtectionContext(pluginId, userExternalId);

        // Recria só com as chaves do usuário no modelo atual (removidas do global ou que viraram
        // fixas somem daqui).
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in templateKeys.Where(plugin.IsUserField))
        {
            stored.TryGetValue(key, out var current);
            if (!incoming.TryGetValue(key, out var value) || value is null)
            {
                // Omitido/null = mantém o que estava salvo.
                if (!string.IsNullOrEmpty(current))
                    result[key] = current;
                continue;
            }

            if (value.Length == 0)
                continue; // "" = limpa

            result[key] = SensitiveFieldPolicy.IsSensitive(key)
                ? _secretProtector.Protect(value, context) // sem chave configurada lança (nunca grava em texto puro)
                : value;
        }

        // 0108: o que o servidor guardou sobre como o segredo foi obtido continua — a não ser que o segredo mude agora.
        var sensitiveChanged = incoming.Any(kv => kv.Value is not null && SensitiveFieldPolicy.IsSensitive(kv.Key));
        UserIntegrationInternalKeys.Preserve(stored, result, sensitiveChanged);

        var json = JsonConvert.SerializeObject(result);
        if (entity is null)
        {
            entity = new UserPluginConfiguration(pluginId, userExternalId, json);
            await _context.UserPluginConfigurations.AddAsync(entity, cancellationToken);
        }
        else
        {
            entity.SetOptions(json);
        }

        await _context.SaveChangesAsync(cancellationToken);
        _cacheService.Remove(CacheKey(userExternalId));

        var values = await GetUserValuesAsync(userExternalId, cancellationToken, bypassCache: true);
        return ToResponse(plugin, values);
    }

    public async Task<UserPluginValues> GetUserValuesAsync(Guid userExternalId, CancellationToken cancellationToken, bool bypassCache = false)
    {
        var key = CacheKey(userExternalId);
        if (!bypassCache && _cacheService.TryGetValue<UserPluginValues>(key, out var cached) && cached is not null)
            return cached;

        var rows = await _context.UserPluginConfigurations
            .AsNoTracking()
            .Where(x => x.UserExternalId == userExternalId)
            .ToListAsync(cancellationToken);

        var values = new UserPluginValues();
        foreach (var row in rows)
        {
            var context = ProtectionContext(row.PluginId, userExternalId);
            var plain = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in Deserialize(row.Options))
            {
                if (!_secretProtector.IsProtected(v))
                {
                    plain[k] = v;
                    continue;
                }

                try
                {
                    plain[k] = _secretProtector.Unprotect(v, context);
                }
                catch (Exception e) when (e is CryptographicException or InvalidOperationException or FormatException)
                {
                    // Chave trocada/ausente ou valor corrompido: trata como não preenchido (o usuário salva de novo).
                    _logger.LogWarning("Não foi possível ler o campo {Key} do plugin {PluginId} do usuário {User}: {Error}",
                        k, row.PluginId, userExternalId, e.Message);
                }
            }

            values.Values[row.PluginId] = plain;
            values.UpdatedAt[row.PluginId] = row.UpdatedAt ?? row.CreatedAt;
        }

        _cacheService.Set(key, values, UserCacheMinutes);
        return values;
    }

    public async Task SetSystemValuesAsync(Guid userExternalId, int pluginId, IReadOnlyDictionary<string, string?> values, bool replaceInternal,
        CancellationToken cancellationToken)
    {
        if (userExternalId == Guid.Empty)
            throw new DomainException("Usuário não identificado");
        var plugin = (await GetPersonalPluginsAsync(cancellationToken)).FirstOrDefault(p => p.Id == pluginId)
                     ?? throw new DomainException($"Plugin {pluginId} não é de uso pessoal ou não existe");
        var templateKeys = TemplateKeys(plugin);

        var entity = await _context.UserPluginConfigurations
            .FirstOrDefaultAsync(x => x.PluginId == pluginId && x.UserExternalId == userExternalId, cancellationToken);
        var stored = Deserialize(entity?.Options);
        if (replaceInternal)
            foreach (var key in stored.Keys.Where(UserIntegrationInternalKeys.IsInternal).ToList())
                stored.Remove(key);

        var context = ProtectionContext(pluginId, userExternalId);
        foreach (var (rawKey, value) in values)
        {
            var key = templateKeys.FirstOrDefault(k => string.Equals(k, rawKey, StringComparison.OrdinalIgnoreCase)) ?? rawKey;
            if (!UserIntegrationInternalKeys.IsInternal(key) && !(templateKeys.Contains(key) && plugin.IsUserField(key)))
                throw new DomainException($"Campo '{rawKey}' não é do usuário no plugin {plugin.Description}");
            if (string.IsNullOrEmpty(value))
                stored.Remove(key);
            else
                stored[key] = SensitiveFieldPolicy.IsSensitive(key) ? _secretProtector.Protect(value, context) : value;
        }

        var json = JsonConvert.SerializeObject(stored);
        if (entity is null)
            await _context.UserPluginConfigurations.AddAsync(new UserPluginConfiguration(pluginId, userExternalId, json), cancellationToken);
        else
            entity.SetOptions(json);
        await _context.SaveChangesAsync(cancellationToken);
        _cacheService.Remove(CacheKey(userExternalId));
    }

    public async Task<T> WithUserLockAsync<T>(Guid userExternalId, string scope, Func<Task<T>> action, CancellationToken cancellationToken)
    {
        // Chave numérica do advisory lock: 8 bytes do SHA-256 de "assunto:usuário" (colisão só serializa à toa).
        var key = BitConverter.ToInt64(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{scope}:{userExternalId:D}")), 0);
        var connection = _context.Database.GetDbConnection();
        var opened = connection.State != System.Data.ConnectionState.Open;
        if (opened)
            await _context.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            var deadline = DateTime.UtcNow + UserLockTimeout;
            while (!await TryAdvisoryLockAsync(connection, key, cancellationToken))
            {
                if (DateTime.UtcNow >= deadline)
                    throw new TimeoutException($"Outra operação '{scope}' deste usuário ainda está em andamento.");
                await Task.Delay(200, cancellationToken);
            }
            try
            {
                return await action();
            }
            finally
            {
                await using var unlock = connection.CreateCommand();
                unlock.CommandText = $"SELECT pg_advisory_unlock({key})";
                await unlock.ExecuteScalarAsync(CancellationToken.None);
            }
        }
        finally
        {
            if (opened)
                await _context.Database.CloseConnectionAsync();
        }
    }

    private static readonly TimeSpan UserLockTimeout = TimeSpan.FromSeconds(20);

    private static async Task<bool> TryAdvisoryLockAsync(System.Data.Common.DbConnection connection, long key, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT pg_try_advisory_lock({key})";
        return await command.ExecuteScalarAsync(cancellationToken) is true;
    }

    public bool IsConfigured(Plugin plugin, IReadOnlyDictionary<string, string> userValues) =>
        TemplateKeys(plugin).Where(k => plugin.IsUserField(k) && !plugin.IsOptionalField(k))
            .All(k => userValues.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v));

    public Dictionary<string, string> BuildEffectiveValues(Plugin plugin, IReadOnlyDictionary<string, string> userValues)
    {
        var template = plugin.Configurations?.GetAllConfigurations() ?? new Dictionary<string, string>();
        var effective = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, globalValue) in template)
        {
            if (!plugin.IsUserField(key))
                effective[key] = globalValue; // fixo: definido pelo administrador
            else if (userValues.TryGetValue(key, out var mine) && !string.IsNullOrEmpty(mine))
                effective[key] = mine;
            else if (plugin.UsesGlobalDefault(key))
                effective[key] = globalValue; // opcional com padrão (0011): sem valor do usuário, vale o global
        }
        return effective;
    }

    private UserIntegrationResponse ToResponse(Plugin plugin, UserPluginValues values)
    {
        var mine = values.For(plugin.Id);
        var template = plugin.Configurations?.GetAllConfigurations() ?? new Dictionary<string, string>();

        var fields = template.Select(t =>
        {
            var sensitive = SensitiveFieldPolicy.IsSensitive(t.Key);
            var label = plugin.GetFieldLabel(t.Key);

            if (!plugin.IsUserField(t.Key))
            {
                // Fixo: valor da configuração global, somente leitura (segredo nunca é exposto).
                return new UserIntegrationFieldResponse
                {
                    Key = t.Key,
                    Label = label,
                    Editable = false,
                    Hidden = plugin.IsHiddenField(t.Key),
                    Help = plugin.GetFieldHelp(t.Key),
                    Sensitive = sensitive,
                    HasValue = !string.IsNullOrEmpty(t.Value),
                    Value = sensitive || string.IsNullOrEmpty(t.Value) ? null : t.Value
                };
            }

            var hasValue = mine.TryGetValue(t.Key, out var userValue) && !string.IsNullOrEmpty(userValue);
            var optional = plugin.IsOptionalField(t.Key);
            var usesDefault = plugin.UsesGlobalDefault(t.Key);
            var help = plugin.GetFieldHelp(t.Key);

            if (sensitive)
                return new UserIntegrationFieldResponse
                {
                    Key = t.Key, Label = label, Optional = optional, Sensitive = true, HasValue = hasValue, Help = help
                };

            // Lista de escolha (0032): valor global + sugestões cadastradas pelo administrador.
            var suggestions = plugin.GetFieldSuggestions(t.Key, t.Value);

            // Não sensível sem valor salvo: sugere o valor global (D7) para não redigitar. Com
            // UsesGlobalDefault (0011) a sugestão é o valor que vale enquanto o usuário não salvar.
            return hasValue
                ? new UserIntegrationFieldResponse
                {
                    Key = t.Key, Label = label, Optional = optional, UsesGlobalDefault = usesDefault,
                    Value = userValue, HasValue = true, Suggestions = suggestions, Help = help
                }
                : new UserIntegrationFieldResponse
                {
                    Key = t.Key,
                    Label = label,
                    Optional = optional,
                    UsesGlobalDefault = usesDefault,
                    Value = string.IsNullOrEmpty(t.Value) ? null : t.Value,
                    Suggested = !string.IsNullOrEmpty(t.Value),
                    Suggestions = suggestions,
                    Help = help
                };
        }).ToList();

        return new UserIntegrationResponse
        {
            PluginId = plugin.Id,
            Description = plugin.Description,
            Configured = IsConfigured(plugin, mine),
            Optional = plugin.IsOptional,
            Fields = fields,
            UpdatedAt = values.UpdatedAt.TryGetValue(plugin.Id, out var updated) ? updated : null,
            Connection = UserIntegrationInternalKeys.ToConnection(mine)
        };
    }

    private static List<string> TemplateKeys(Plugin plugin) =>
        plugin.Configurations?.GetAllConfigurations()?.Keys.ToList() ?? new List<string>();

    private static Dictionary<string, string> Deserialize(string? options)
    {
        if (string.IsNullOrWhiteSpace(options))
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var parsed = JsonConvert.DeserializeObject<Dictionary<string, string>>(options);
            return parsed is null
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(parsed, StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private string CacheKey(Guid userExternalId) =>
        $"plugins:user:{_pluginCacheManager.GetConfigurationVersion()}:{userExternalId:D}";

    private static string ProtectionContext(int pluginId, Guid userExternalId) => $"{pluginId}:{userExternalId:D}";
}
