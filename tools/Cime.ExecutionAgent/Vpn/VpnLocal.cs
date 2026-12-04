using System.Text.Json;

namespace Cime.ExecutionAgent;

/// <summary>
/// 0121: "Preparar esta máquina" no painel da VPN — propósito <c>vpn</c> do <see cref="LocalChannel"/> (só a tela aberta
/// NESTA máquina, com o token local da própria pessoa). A senha da VPN vem do navegador direto para cá: nunca vai ao
/// PRMake nem ao log.
/// <list type="bullet">
/// <item><c>GET info</c> → <c>{workerId, configured, profile, engineInstalled, profiles[{id,name,username,needsPassword}], job}</c></item>
/// <item><c>POST setup {profileId, username, password}</c> → começa o preparo em segundo plano (instala o programa da VPN
/// se faltar e pede a senha de administrador pela janela do sistema); 409 se já houver um andando.</item>
/// <item><c>GET setup</c> → andamento: <c>{running, step, ok, error}</c>.</item>
/// </list>
/// </summary>
public sealed class VpnLocal(Guid? workerId, VpnLocal.Preparer? prepare = null, Func<List<VpnSetup.Profile>>? profiles = null) : ILocalFeature
{
    public delegate Task<VpnSetup.SetupResult> Preparer(VpnSetup.SetupRequest request, Action<string> step, CancellationToken ct);

    public const string PurposeName = "vpn";
    private const int MaxPassword = 512;

    private readonly Preparer _prepare = prepare ?? ((r, s, ct) => VpnSetup.PrepareAsync(r, VpnSetup.Elevation.Window, s, ct));
    private readonly Func<List<VpnSetup.Profile>> _profiles = profiles ?? (() => VpnSetup.Profiles());
    private readonly object _gate = new();
    private Job? _job;

    private sealed class Job
    {
        public bool Running = true;
        public string Step = "Começando…";
        public bool Ok;
        public string? Error;
        public Task? Task;
    }

    public string Purpose => PurposeName;

    /// <summary>O preparo em andamento (testes esperam por ele).</summary>
    public Task? Current { get { lock (_gate) return _job?.Task; } }

    public async Task<LocalResponse> HandleAsync(LocalRequest request, CancellationToken ct) => (request.Method, request.Action) switch
    {
        ("GET", "info") => Info(),
        ("GET", "setup") => LocalResponse.Json(200, WriteJob),
        ("POST", "setup") => await StartAsync(request.Body),
        _ => LocalResponse.Error(404, "ação desconhecida")
    };

    private LocalResponse Info()
    {
        var settings = VpnSettings.Load();
        var list = _profiles();
        var engine = VpnSetup.FindOpenVpn() is not null;
        return LocalResponse.Json(200, w =>
        {
            if (workerId is { } id) w.WriteString("workerId", id);
            w.WriteBoolean("configured", settings is { IsComplete: true });
            if (settings?.Profile is { } p) w.WriteString("profile", p);
            if (settings?.Username is { } u) w.WriteString("username", u);
            w.WriteBoolean("engineInstalled", engine);
            w.WriteStartArray("profiles");
            foreach (var x in list)
            {
                w.WriteStartObject();
                w.WriteString("id", x.Id);
                w.WriteString("name", x.Name);
                if (x.Username is { } user) w.WriteString("username", user);
                w.WriteBoolean("needsPassword", x.NeedsPassword);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WritePropertyName("job");
            w.WriteStartObject();
            WriteJob(w);
            w.WriteEndObject();
        });
    }

    private void WriteJob(Utf8JsonWriter w)
    {
        lock (_gate)
        {
            w.WriteBoolean("running", _job?.Running == true);
            if (_job is null) return;
            w.WriteString("step", _job.Step);
            w.WriteBoolean("ok", _job.Ok);
            if (_job.Error is { } e) w.WriteString("error", e);
        }
    }

    private Task<LocalResponse> StartAsync(string body)
    {
        string? profileId, username, password;
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            var root = doc.RootElement;
            profileId = Str(root, "profileId");
            username = Str(root, "username")?.Trim();
            password = Str(root, "password");
        }
        catch (JsonException)
        {
            return Task.FromResult(LocalResponse.Error(400, "pedido inválido"));
        }
        if (password is { Length: > MaxPassword })
            return Task.FromResult(LocalResponse.Error(400, "senha longa demais"));

        var list = _profiles();
        var profile = profileId is null ? list.FirstOrDefault() : list.FirstOrDefault(p => p.Id == profileId);
        if (profile is null)
            return Task.FromResult(LocalResponse.Error(400, list.Count == 0
                ? "Não achei perfil do OpenVPN Connect neste computador. Importe o perfil no OpenVPN Connect e tente de novo."
                : "Perfil não encontrado neste computador."));
        if (profile.NeedsPassword && string.IsNullOrWhiteSpace(username ?? profile.Username))
            return Task.FromResult(LocalResponse.Error(400, "Informe o usuário da VPN."));
        var previous = VpnSettings.Load();
        var keeps = string.IsNullOrEmpty(password) && previous?.Username == (username ?? profile.Username) && !string.IsNullOrEmpty(previous?.Password);
        if (profile.NeedsPassword && string.IsNullOrEmpty(password) && !keeps)
            return Task.FromResult(LocalResponse.Error(400, "Informe a senha da VPN."));

        lock (_gate)
        {
            if (_job is { Running: true })
                return Task.FromResult(LocalResponse.Error(409, "O preparo já está andando."));
            var job = new Job();
            _job = job;
            var req = new VpnSetup.SetupRequest(profile.Path, username ?? profile.Username, password);
            job.Task = Task.Run(async () =>
            {
                try
                {
                    var result = await _prepare(req, step => { lock (_gate) job.Step = step; }, CancellationToken.None);
                    lock (_gate)
                    {
                        job.Ok = result.Ok;
                        job.Error = result.Error;
                        job.Step = result.Ok ? "Pronto: a VPN do PRMake está preparada neste computador." : "Não terminou.";
                    }
                    Log.Info(result.Ok ? "VPN preparada pela tela" : $"preparo da VPN pela tela não terminou: {result.Error}");
                }
                catch (Exception e)
                {
                    lock (_gate)
                    {
                        job.Error = $"O preparo falhou: {e.Message}";
                        job.Step = "Não terminou.";
                    }
                    Log.Warn($"preparo da VPN pela tela: {e.Message}");
                }
                finally
                {
                    lock (_gate) job.Running = false;
                }
            });
        }
        return Task.FromResult(LocalResponse.Json(200, w => w.WriteBoolean("started", true)));
    }

    private static string? Str(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
