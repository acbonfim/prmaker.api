using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Cime.ExecutionAgent;

/// <summary>
/// 0109: "Meus acessos" — propósito <c>credentials</c> do <see cref="LocalChannel"/>. A tela do PRMake lista, cadastra,
/// edita, remove e testa os acessos aos bancos dos clientes e aos ambientes Solvace guardados NESTA máquina:
/// <list type="bullet">
/// <item>bancos: <c>~/.claude/sqlserver-credentials.json</c> (ou <c>SQLSERVER_CREDENTIALS</c>) —
/// <c>{port, servers: [{alias, hosts[], user, password}]}</c>, o mesmo de <c>prmake-skills.sh db-credentials</c>;</item>
/// <item>ambientes: <c>~/.claude/solvace-env-credentials.json</c> (ou <c>PRMAKE_ENV_CREDENTIALS</c>) —
/// <c>{environments: [{env, url, user, password, savedAt}]}</c>, o mesmo de <c>prmake-skills.sh env-credentials</c>.</item>
/// </list>
/// A senha só ENTRA (do navegador da própria pessoa para este executor, pelo canal local com token curto): nunca volta na
/// resposta, nunca vai para a API, nunca para o log. Editar com a senha vazia mantém a atual. Gravação atômica (arquivo
/// temporário na mesma pasta + rename) com permissão 600; JSON inválido no arquivo → recusa (como o terminal), para não
/// apagar o que a pessoa tem. Campos desconhecidos de cada entrada são preservados.
/// <para>Ações: <c>GET list</c>; <c>POST databases/save|remove|test</c>; <c>POST environments/save|remove|test</c>.
/// Testar = o mesmo caminho das skills: <c>sql-query.sh --ping</c> (conecta e roda SELECT 1) e <c>env.sh login-check</c>
/// (login num perfil limpo do navegador da validação; DEMO/produção seguem somente leitura).</para>
/// </summary>
public sealed partial class CredentialsLocal : ILocalFeature
{
    public delegate Task<(int Code, string Output)> ScriptRunner(string script, string[] args, IReadOnlyDictionary<string, string> env,
        TimeSpan timeout, CancellationToken ct);

    public const string PurposeName = "credentials";
    private static readonly TimeSpan DatabaseTestTimeout = TimeSpan.FromSeconds(60);
    /// <summary>Primeira vez pode instalar o Playwright no venv da skill (~40 MB) antes do login.</summary>
    private static readonly TimeSpan EnvironmentTestTimeout = TimeSpan.FromMinutes(4);
    private const int MaxPassword = 512;

    private static readonly JsonWriterOptions WriterOptions = new() { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly string _databasesFile;
    private readonly string _environmentsFile;
    private readonly string _skillsDir;
    private readonly ScriptRunner _run;
    private readonly Action<string> _log;
    private readonly Func<DateTimeOffset> _now;
    private readonly string? _apiBase;
    private readonly SemaphoreSlim _write = new(1, 1);

    /// <param name="databasesFile">Arquivo dos bancos (padrão: <see cref="DefaultDatabasesFile"/>).</param>
    /// <param name="environmentsFile">Arquivo dos ambientes (padrão: <see cref="DefaultEnvironmentsFile"/>).</param>
    /// <param name="skillsDir">Pasta das skills (padrão: <c>~/.claude/skills</c>).</param>
    /// <param name="runner">Roda os scripts de teste (testes de unidade trocam).</param>
    /// <param name="log">Log do executor (nunca recebe senha).</param>
    /// <param name="apiBase">API do PRMake para o env.sh achar os ambientes da configuração.</param>
    public CredentialsLocal(string? databasesFile = null, string? environmentsFile = null, string? skillsDir = null,
        ScriptRunner? runner = null, Action<string>? log = null, Func<DateTimeOffset>? now = null, string? apiBase = null)
    {
        _databasesFile = databasesFile ?? DefaultDatabasesFile;
        _environmentsFile = environmentsFile ?? DefaultEnvironmentsFile;
        _skillsDir = skillsDir ?? Path.Combine(Paths.ClaudeHome, "skills");
        _run = runner ?? DefaultRun;
        _log = log ?? Log.Info;
        _now = now ?? (() => DateTimeOffset.Now);
        _apiBase = apiBase;
    }

    /// <summary>O mesmo caminho dos scripts das skills (<c>$HOME/.claude</c>, não o CLAUDE_CONFIG_DIR).</summary>
    public static string DefaultDatabasesFile =>
        Environment.GetEnvironmentVariable("SQLSERVER_CREDENTIALS") is { Length: > 0 } f ? f : Path.Combine(Paths.Home, ".claude", "sqlserver-credentials.json");

    public static string DefaultEnvironmentsFile =>
        Environment.GetEnvironmentVariable("PRMAKE_ENV_CREDENTIALS") is { Length: > 0 } f ? f : Path.Combine(Paths.Home, ".claude", "solvace-env-credentials.json");

    public string Purpose => PurposeName;

    private string SqlQueryScript => Path.Combine(_skillsDir, "analisar-bug", "scripts", "sql-query.sh");
    private string EnvScript => Path.Combine(_skillsDir, "validar-ambiente", "scripts", "env.sh");

    public async Task<LocalResponse> HandleAsync(LocalRequest request, CancellationToken ct)
    {
        if ((request.Method, request.Action) is ("GET", "list"))
            return List();
        if (request.Method != "POST")
            return LocalResponse.Error(404, "ação desconhecida");
        JsonObject body;
        try
        {
            body = JsonNode.Parse(string.IsNullOrWhiteSpace(request.Body) ? "{}" : request.Body) as JsonObject
                   ?? throw new JsonException("corpo não é um objeto");
        }
        catch (JsonException)
        {
            return LocalResponse.Error(400, "corpo inválido (JSON)");
        }
        return request.Action switch
        {
            "databases/save" => await SaveDatabaseAsync(body, ct),
            "databases/remove" => await RemoveDatabaseAsync(body, ct),
            "databases/test" => await TestDatabaseAsync(body, ct),
            "environments/save" => await SaveEnvironmentAsync(body, ct),
            "environments/remove" => await RemoveEnvironmentAsync(body, ct),
            "environments/test" => await TestEnvironmentAsync(body, ct),
            _ => LocalResponse.Error(404, "ação desconhecida")
        };
    }

    // ── listar (sem senha) ───────────────────────────────────────────────────────────────────────────

    private LocalResponse List()
    {
        var databases = Load(_databasesFile);
        var environments = Load(_environmentsFile);
        return LocalResponse.Json(200, w =>
        {
            w.WriteString("machine", Paths.HostName);
            w.WriteStartObject("databases");
            WriteFileInfo(w, _databasesFile, databases);
            w.WriteStartArray("items");
            foreach (var s in Items(databases.Root, "servers"))
            {
                w.WriteStartObject();
                w.WriteString("alias", Str(s, "alias"));
                w.WriteStartArray("hosts");
                foreach (var h in Hosts(s)) w.WriteStringValue(h);
                w.WriteEndArray();
                w.WriteString("user", Str(s, "user"));
                w.WriteBoolean("hasPassword", !string.IsNullOrEmpty(Str(s, "password")));
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();

            w.WriteStartObject("environments");
            WriteFileInfo(w, _environmentsFile, environments);
            w.WriteStartArray("items");
            foreach (var e in Items(environments.Root, "environments"))
            {
                w.WriteStartObject();
                w.WriteString("env", Str(e, "env"));
                w.WriteString("url", Str(e, "url") ?? Str(e, "host"));
                w.WriteString("user", Str(e, "user"));
                w.WriteBoolean("hasPassword", !string.IsNullOrEmpty(Str(e, "password")));
                w.WriteString("savedAt", Str(e, "savedAt"));
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();

            w.WriteStartObject("tools");
            w.WriteBoolean("databaseTest", File.Exists(SqlQueryScript));
            w.WriteBoolean("environmentTest", File.Exists(EnvScript));
            w.WriteEndObject();
        });
    }

    private static void WriteFileInfo(Utf8JsonWriter w, string file, Loaded loaded)
    {
        w.WriteString("file", file);
        w.WriteBoolean("exists", loaded.Exists);
        w.WriteBoolean("valid", loaded.Error is null);
        if (loaded.Error is not null) w.WriteString("error", loaded.Error);
        if (ModeOf(file) is { } mode)
        {
            w.WriteString("mode", mode);
            w.WriteBoolean("restricted", mode == "600" || mode == "400");
        }
    }

    // ── bancos ───────────────────────────────────────────────────────────────────────────────────────

    private async Task<LocalResponse> SaveDatabaseAsync(JsonObject body, CancellationToken ct)
    {
        var alias = Str(body, "alias");
        var original = Str(body, "originalAlias");
        var hosts = HostsOf(body["hosts"]);
        var user = Str(body, "user");
        var password = Password(body);
        if (alias is null || !KeyRegex().IsMatch(alias))
            return LocalResponse.Error(400, "Nome curto (alias) inválido: letras, números, ponto, hífen ou sublinhado (ex.: prod, prod3).");
        if (hosts.Count == 0 || hosts.Any(h => !HostRegex().IsMatch(h)))
            return LocalResponse.Error(400, "Informe o host (hostname completo; mais de um separado por vírgula).");
        if (user is null || user.Length > 128 || user.Any(char.IsControl))
            return LocalResponse.Error(400, "Informe o usuário.");
        if (password is { Length: > MaxPassword })
            return LocalResponse.Error(400, "Senha longa demais.");

        return await WriteAsync(_databasesFile, () => new JsonObject { ["port"] = 1433, ["servers"] = new JsonArray() }, root =>
        {
            var servers = EnsureArray(root, "servers");
            // Editar = originalAlias (pode renomear); cadastrar com um alias que já existe é recusado (a tela edita o existente).
            var current = original is null ? null : Find(servers, s => Str(s, "alias") == original);
            if (original is not null && current is null)
                return (404, $"O acesso '{original}' não existe mais nesta máquina — recarregue a lista.");
            if (Find(servers, s => Str(s, "alias") == alias) is { } clash && clash != current)
                return (409, $"Já existe um acesso '{alias}' — edite o que está na lista.");
            var keep = current is null ? null : Str(current, "password");
            if (string.IsNullOrEmpty(password) && string.IsNullOrEmpty(keep))
                return (400, "Informe a senha (este acesso ainda não tem senha nesta máquina).");

            var entry = current?.DeepClone() as JsonObject ?? new JsonObject();
            entry["alias"] = alias;
            entry["hosts"] = new JsonArray(hosts.Select(h => (JsonNode?)JsonValue.Create(h)).ToArray());
            entry["user"] = user;
            entry["password"] = string.IsNullOrEmpty(password) ? keep : password;
            if (current is null) servers.Add(entry);
            else servers[servers.IndexOf(current)] = entry;
            root["port"] ??= 1433;
            return (200, null);
        }, $"acesso ao banco '{alias}' gravado{(string.IsNullOrEmpty(password) ? " (senha mantida)" : "")}", ct);
    }

    private async Task<LocalResponse> RemoveDatabaseAsync(JsonObject body, CancellationToken ct)
    {
        var alias = Str(body, "alias");
        if (alias is null) return LocalResponse.Error(400, "Informe o alias.");
        return await WriteAsync(_databasesFile, null, root =>
        {
            var servers = EnsureArray(root, "servers");
            if (Find(servers, s => Str(s, "alias") == alias) is not { } hit)
                return (404, $"O acesso '{alias}' não existe nesta máquina.");
            servers.Remove(hit);
            return (200, null);
        }, $"acesso ao banco '{alias}' removido", ct);
    }

    private async Task<LocalResponse> TestDatabaseAsync(JsonObject body, CancellationToken ct)
    {
        var alias = Str(body, "alias");
        if (alias is null) return LocalResponse.Error(400, "Informe o alias.");
        var loaded = Load(_databasesFile);
        if (loaded.Error is not null) return LocalResponse.Error(409, loaded.Error);
        var server = Find(Items(loaded.Root, "servers"), s => Str(s, "alias") == alias);
        if (server is null) return LocalResponse.Error(404, $"O acesso '{alias}' não existe nesta máquina.");
        if (!File.Exists(SqlQueryScript))
            return Result("unavailable", "A skill analisar-bug não está instalada nesta máquina — rode: bash ~/.claude/skills/.prmake/prmake-skills.sh update analisar-bug");
        var database = Str(body, "database") is { } d && DatabaseRegex().IsMatch(d) ? d : "master";
        var (code, output) = await _run(SqlQueryScript, ["--host", alias, "-d", database, "--ping"],
            new Dictionary<string, string> { ["SQLSERVER_CREDENTIALS"] = _databasesFile }, DatabaseTestTimeout, ct);
        var detail = Clean(output, Str(server, "password"));
        _log($"canal local: teste do banco '{alias}' → código {code}");
        return code switch
        {
            0 => Result("ok", $"Conectou em {alias} e rodou SELECT 1 — acesso de leitura funcionando."),
            2 => Result("network", $"Sem conexão com {FirstHost(server) ?? alias} — a VPN está ligada? (os bancos só respondem com a VPN)", detail),
            3 => Result("auth", "Login recusado pelo SQL Server — confira o usuário e a senha.", detail),
            4 => Result("missing", "As skills não acharam este acesso no arquivo — salve de novo.", detail),
            -2 => Result("network", $"O teste passou de {DatabaseTestTimeout.TotalSeconds:0} s sem resposta — a VPN está ligada?"),
            // 0134: componente de banco ausente → a tela mostra "Instalar o componente de banco".
            _ when output.Contains("db-driver-missing", StringComparison.Ordinal) || output.Contains("No module named 'pytds'", StringComparison.Ordinal)
                    || output.Contains("venv nao encontrado", StringComparison.OrdinalIgnoreCase) =>
                Result("unavailable", FixCodes.Tag(FixCodes.DbDriverMissing, "Falta o componente de banco desta máquina."), detail),
            _ => Result("error", "O teste não terminou bem.", detail)
        };
    }

    // ── ambientes ────────────────────────────────────────────────────────────────────────────────────

    private async Task<LocalResponse> SaveEnvironmentAsync(JsonObject body, CancellationToken ct)
    {
        var url = Str(body, "url");
        var env = Str(body, "env") ?? KeyFromUrl(url);
        var user = Str(body, "user")?.ToLowerInvariant();
        var originalEnv = Str(body, "originalEnv");
        var originalUser = Str(body, "originalUser")?.ToLowerInvariant();
        var password = Password(body);
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return LocalResponse.Error(400, "Informe a URL do ambiente (ex.: https://qa.solvacelabs.com/).");
        if (env is null || !KeyRegex().IsMatch(env))
            return LocalResponse.Error(400, "Ambiente inválido: use a chave (dev, qa, sandboxefeso…) ou a URL.");
        if (user is null || user.Length > 254 || user.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
            return LocalResponse.Error(400, "Informe o usuário (e-mail).");
        if (password is { Length: > MaxPassword })
            return LocalResponse.Error(400, "Senha longa demais.");
        var editing = originalEnv is not null && originalUser is not null;

        return await WriteAsync(_environmentsFile, () => new JsonObject { ["environments"] = new JsonArray() }, root =>
        {
            var items = EnsureArray(root, "environments");
            bool Is(JsonObject e, string k, string u) => Str(e, "env") == k && string.Equals(Str(e, "user"), u, StringComparison.OrdinalIgnoreCase);
            var current = editing ? Find(items, e => Is(e, originalEnv!, originalUser!)) : null;
            if (editing && current is null)
                return (404, $"A senha de {originalUser} em {originalEnv} não existe mais nesta máquina — recarregue a lista.");
            var clash = Find(items, e => Is(e, env, user));
            if (clash is not null && clash != current)
                return (409, $"Já existe {user} em {env} — edite o que está na lista.");
            var keep = current is null ? null : Str(current, "password");
            if (string.IsNullOrEmpty(password) && string.IsNullOrEmpty(keep))
                return (400, "Informe a senha (este acesso ainda não tem senha nesta máquina).");

            var entry = current?.DeepClone() as JsonObject ?? new JsonObject();
            entry["env"] = env;
            entry["url"] = url;
            entry["user"] = user;
            entry["password"] = string.IsNullOrEmpty(password) ? keep : password;
            if (!string.IsNullOrEmpty(password) || Str(entry, "savedAt") is null)
                entry["savedAt"] = _now().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            if (current is null) items.Add(entry);
            else items[items.IndexOf(current)] = entry;
            return (200, null);
        }, $"acesso ao ambiente '{env}' gravado{(string.IsNullOrEmpty(password) ? " (senha mantida)" : "")}", ct);
    }

    private async Task<LocalResponse> RemoveEnvironmentAsync(JsonObject body, CancellationToken ct)
    {
        var env = Str(body, "env");
        var user = Str(body, "user");
        if (env is null || user is null) return LocalResponse.Error(400, "Informe o ambiente e o usuário.");
        return await WriteAsync(_environmentsFile, null, root =>
        {
            var items = EnsureArray(root, "environments");
            var hits = items.OfType<JsonObject>()
                .Where(e => Str(e, "env") == env && string.Equals(Str(e, "user"), user, StringComparison.OrdinalIgnoreCase)).ToList();
            if (hits.Count == 0) return (404, $"Não há senha de {user} em {env} nesta máquina.");
            foreach (var h in hits) items.Remove(h);
            return (200, null);
        }, $"acesso ao ambiente '{env}' removido", ct);
    }

    private async Task<LocalResponse> TestEnvironmentAsync(JsonObject body, CancellationToken ct)
    {
        var env = Str(body, "env");
        var user = Str(body, "user");
        if (env is null || user is null) return LocalResponse.Error(400, "Informe o ambiente e o usuário.");
        var loaded = Load(_environmentsFile);
        if (loaded.Error is not null) return LocalResponse.Error(409, loaded.Error);
        var entry = Find(Items(loaded.Root, "environments"),
            e => Str(e, "env") == env && string.Equals(Str(e, "user"), user, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return LocalResponse.Error(404, $"Não há senha de {user} em {env} nesta máquina.");
        if (!File.Exists(EnvScript))
            return Result("unavailable", "A skill validar-ambiente não está instalada nesta máquina — rode: bash ~/.claude/skills/.prmake/prmake-skills.sh update validar-ambiente");
        var url = Str(entry, "url") ?? Str(entry, "host");
        var args = new List<string> { "login-check", env, user.ToLowerInvariant() };
        if (url is not null) args.AddRange(["--url", url]);
        var environment = new Dictionary<string, string> { ["PRMAKE_ENV_CREDENTIALS"] = _environmentsFile };
        if (_apiBase is { Length: > 0 }) environment["PRMAKE_API_BASE"] = _apiBase;
        var (code, output) = await _run(EnvScript, [.. args], environment, EnvironmentTestTimeout, ct);
        var detail = Clean(output, Str(entry, "password"));
        var host = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : env;
        _log($"canal local: teste do ambiente '{env}' → código {code}");
        return code switch
        {
            0 => Result("ok", $"Login ok em {host}."),
            3 => Result("auth", $"O ambiente recusou a senha de {user} — confira e grave de novo.", detail),
            4 => Result("missing", "O navegador da validação não achou esta senha no arquivo — salve de novo.", detail),
            6 => Result("network", $"Sem rede até {host} — a internet/VPN está ligada?", detail),
            7 => Result("down", $"{host} não respondeu como deveria (fora do ar ou em manutenção) — tente mais tarde.", detail),
            2 => Result("unavailable", "Sem navegador para o teste nesta máquina (Google Chrome ou Playwright) — instale o Google Chrome e rode: bash ~/.claude/skills/validar-ambiente/scripts/env.sh setup", detail),
            -2 => Result("down", $"O login em {host} passou de {EnvironmentTestTimeout.TotalMinutes:0} min sem terminar."),
            _ => Result("error", "O teste não terminou bem.", detail)
        };
    }

    // ── arquivo (leitura tolerante, gravação atômica com 600) ────────────────────────────────────────

    private sealed record Loaded(bool Exists, JsonObject? Root, string? Error);

    private static Loaded Load(string file)
    {
        if (!File.Exists(file)) return new Loaded(false, null, null);
        try
        {
            var text = File.ReadAllText(file);
            if (string.IsNullOrWhiteSpace(text)) return new Loaded(true, null, null);
            return JsonNode.Parse(text) is JsonObject root
                ? new Loaded(true, root, null)
                : new Loaded(true, null, $"{file} não é um JSON válido — corrija ou renomeie o arquivo no terminal (nada foi alterado).");
        }
        catch (JsonException)
        {
            return new Loaded(true, null, $"{file} não é um JSON válido — corrija ou renomeie o arquivo no terminal (nada foi alterado).");
        }
        catch (IOException e)
        {
            return new Loaded(true, null, $"não consegui ler {file}: {e.Message}");
        }
        catch (UnauthorizedAccessException)
        {
            return new Loaded(true, null, $"sem permissão para ler {file}.");
        }
    }

    /// <summary>Lê, aplica a mudança e grava (um de cada vez). <paramref name="create"/> null = arquivo inexistente é 404.</summary>
    private async Task<LocalResponse> WriteAsync(string file, Func<JsonObject>? create, Func<JsonObject, (int Status, string? Error)> change,
        string logLine, CancellationToken ct)
    {
        await _write.WaitAsync(ct);
        try
        {
            var loaded = Load(file);
            if (loaded.Error is not null) return LocalResponse.Error(409, loaded.Error);
            var root = loaded.Root ?? create?.Invoke();
            if (root is null) return LocalResponse.Error(404, "Nada cadastrado nesta máquina.");
            var (status, error) = change(root);
            if (error is not null) return LocalResponse.Error(status, error);
            Save(file, root);
            _log($"canal local: {logLine}");
            return LocalResponse.Json(200, w => w.WriteBoolean("ok", true));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return LocalResponse.Error(500, $"não consegui gravar {file}: {e.Message}");
        }
        finally
        {
            _write.Release();
        }
    }

    /// <summary>Temporário na mesma pasta (criado já com 600), depois rename por cima: quem lê nunca vê arquivo pela metade.</summary>
    public static void Save(string file, JsonObject root)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(file))!;
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, $".{Path.GetFileName(file)}.{Guid.NewGuid():N}.tmp");
        try
        {
            var options = new FileStreamOptions { Mode = System.IO.FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(tmp, options))
            {
                using (var w = new Utf8JsonWriter(stream, WriterOptions)) root.WriteTo(w);
                stream.Write("\n"u8);
                stream.Flush(flushToDisk: true);
            }
            File.Move(tmp, file, overwrite: true);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    private static string? ModeOf(string file)
    {
        if (OperatingSystem.IsWindows() || !File.Exists(file)) return null;
        var m = (int)File.GetUnixFileMode(file) & 0x1FF;
        return Convert.ToString(m, 8);
    }

    // ── ajudantes ────────────────────────────────────────────────────────────────────────────────────

    private static LocalResponse Result(string result, string message, string? detail = null) => LocalResponse.Json(200, w =>
    {
        w.WriteBoolean("ok", result == "ok");
        w.WriteString("result", result);
        w.WriteString("message", message);
        if (!string.IsNullOrWhiteSpace(detail)) w.WriteString("detail", detail);
    });

    /// <summary>Detalhe do script para a tela: últimas linhas úteis, curto e SEM a senha (mesmo que algum erro a ecoasse).</summary>
    public static string? Clean(string output, string? password)
    {
        if (string.IsNullOrWhiteSpace(output)) return null;
        var text = output;
        if (!string.IsNullOrEmpty(password)) text = text.Replace(password, "•••", StringComparison.Ordinal);
        text = PasswordAssignment().Replace(text, "$1•••");
        var lines = text.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Trim().Length > 0).ToList();
        var detail = string.Join("\n", lines.TakeLast(4));
        return detail.Length <= 600 ? detail : "…" + detail[^600..];
    }

    private static IEnumerable<JsonObject> Items(JsonObject? root, string name) =>
        root?[name] is JsonArray a ? a.OfType<JsonObject>() : [];

    private static JsonArray EnsureArray(JsonObject root, string name)
    {
        if (root[name] is JsonArray a) return a;
        var created = new JsonArray();
        root[name] = created;
        return created;
    }

    private static JsonObject? Find(IEnumerable<JsonNode?> items, Func<JsonObject, bool> match) =>
        items.OfType<JsonObject>().FirstOrDefault(match);

    private static string? Str(JsonObject obj, string name) =>
        obj[name] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    /// <summary>Senha como veio (sem trim: espaço pode fazer parte); ausente/vazia = manter a atual.</summary>
    private static string? Password(JsonObject body) =>
        body["password"] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;

    private static IEnumerable<string> Hosts(JsonObject server) => HostsOf(server["hosts"]);

    private static List<string> HostsOf(JsonNode? node) => node switch
    {
        JsonArray a => a.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s.Trim() : null)
            .Where(s => !string.IsNullOrEmpty(s)).Select(s => s!).ToList(),
        JsonValue v when v.TryGetValue<string>(out var s) => s.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList(),
        _ => []
    };

    private static string? FirstHost(JsonObject server) => Hosts(server).FirstOrDefault();

    /// <summary>Chave do ambiente pela URL, como o terminal: <c>https://qa.solvacelabs.com/</c> → <c>qa</c>.</summary>
    public static string? KeyFromUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host.Length > 0 ? u.Host.Split('.')[0].ToLowerInvariant() : null;

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$")]
    private static partial Regex KeyRegex();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._:\\-]{0,254}$")]
    private static partial Regex HostRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.-]{0,127}$")]
    private static partial Regex DatabaseRegex();

    [GeneratedRegex(@"((?:password|pwd|senha)\s*[=:]\s*)\S+", RegexOptions.IgnoreCase)]
    private static partial Regex PasswordAssignment();

    private static async Task<(int Code, string Output)> DefaultRun(string script, string[] args, IReadOnlyDictionary<string, string> env,
        TimeSpan timeout, CancellationToken ct)
    {
        if (Shell.Bash() is not { } bash) return (-1, "bash não encontrado (no Windows: Git Bash)");
        return await Shell.RunAsync(bash, [script, .. args], Paths.Home, timeout, ct, env);
    }
}
