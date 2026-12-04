using System.Text.Json;
using Cime.ExecutionAgent;
using Xunit;

namespace Cime.ExecutionAgent.Tests;

/// <summary>
/// 0121: "Preparar esta máquina" pelo painel da VPN (canal local) — perfis do OpenVPN Connect, a senha só entra (nunca
/// volta), preparo em segundo plano com andamento, um por vez; e os arquivos que o administrador instala.
/// </summary>
[Collection("env")]
public class VpnLocal0121Tests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("agent-0121-").FullName;
    private readonly string _profiles;
    private static readonly Guid Worker = Guid.Parse("3f461aa9-5bed-4df0-aef2-a160c77a882d");

    private const string Profile = """
        # OVPN_ACCESS_SERVER_USERNAME=alex.carlos
        # OVPN_ACCESS_SERVER_PROFILE=alex.carlos@securityaccess.solvacelabs.com
        client
        remote securityaccess.solvacelabs.com 1194 udp
        auth-user-pass
        static-challenge "Enter Authenticator Code" 1
        """;

    public VpnLocal0121Tests()
    {
        Environment.SetEnvironmentVariable("PRMAKE_AGENT_HOME", _home);
        _profiles = Directory.CreateDirectory(Path.Combine(_home, "profiles")).FullName;
        File.WriteAllText(Path.Combine(_profiles, "1767623618291.ovpn"), Profile);
        File.WriteAllText(Path.Combine(_profiles, "bundled.ovpn"), Profile + "\n# cópia do OpenVPN Connect\n"); // mesmo perfil: conta uma vez
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PRMAKE_AGENT_HOME", null);
        try { Directory.Delete(_home, true); } catch (IOException) { }
    }

    private VpnLocal Local(VpnLocal.Preparer prepare) => new(Worker, prepare, () => VpnSetup.Profiles(_profiles));

    private static async Task<(int Status, JsonElement Body, string Raw)> Call(VpnLocal local, string method, string action, string? body = null)
    {
        var r = await local.HandleAsync(new LocalRequest(method, action, "", body ?? "", "t"), default);
        var raw = System.Text.Encoding.UTF8.GetString(r.Body);
        return (r.Status, JsonDocument.Parse(raw).RootElement.Clone(), raw);
    }

    [Fact]
    public async Task Info_lists_the_openvpn_connect_profile_once_with_its_user()
    {
        var (status, body, _) = await Call(Local((_, _, _) => throw new InvalidOperationException()), "GET", "info");
        Assert.Equal(200, status);
        Assert.Equal(Worker.ToString(), body.GetProperty("workerId").GetString());
        Assert.False(body.GetProperty("configured").GetBoolean());
        var p = Assert.Single(body.GetProperty("profiles").EnumerateArray());
        Assert.Equal("1767623618291.ovpn", p.GetProperty("id").GetString());
        Assert.Equal("alex.carlos@securityaccess.solvacelabs.com", p.GetProperty("name").GetString());
        Assert.Equal("alex.carlos", p.GetProperty("username").GetString());
        Assert.True(p.GetProperty("needsPassword").GetBoolean());
    }

    [Fact]
    public async Task Setup_runs_in_background_with_progress_and_never_returns_the_password()
    {
        var release = new TaskCompletionSource();
        VpnSetup.SetupRequest? got = null;
        var local = Local(async (req, step, ct) =>
        {
            got = req;
            step("Confirme a senha de administrador do computador na janela que abriu…");
            await release.Task;
            return new VpnSetup.SetupResult(true, null);
        });

        var (status, _, _) = await Call(local, "POST", "setup", "{\"profileId\":\"1767623618291.ovpn\",\"username\":\"alex.carlos\",\"password\":\"s3nha-secreta\"}");
        Assert.Equal(200, status);
        await Task.Delay(50);
        var (_, running, raw) = await Call(local, "GET", "setup");
        Assert.True(running.GetProperty("running").GetBoolean());
        Assert.Contains("administrador", running.GetProperty("step").GetString());
        Assert.DoesNotContain("s3nha", raw);

        var (busy, _, _) = await Call(local, "POST", "setup", "{\"username\":\"alex.carlos\",\"password\":\"x\"}");
        Assert.Equal(409, busy); // um por vez

        release.SetResult();
        await local.Current!;
        var (_, done, info) = await Call(local, "GET", "info");
        Assert.True(done.GetProperty("job").GetProperty("ok").GetBoolean());
        Assert.False(done.GetProperty("job").GetProperty("running").GetBoolean());
        Assert.DoesNotContain("s3nha", info);
        Assert.Equal("alex.carlos", got!.Username);
        Assert.Equal("s3nha-secreta", got.Password);
        Assert.EndsWith("1767623618291.ovpn", got.ProfilePath);
    }

    [Fact]
    public async Task Setup_asks_for_the_password_and_reports_failure()
    {
        var local = Local((_, _, _) => Task.FromResult(new VpnSetup.SetupResult(false, "A senha de administrador foi cancelada.")));
        var (missing, body, _) = await Call(local, "POST", "setup", "{\"username\":\"alex.carlos\"}");
        Assert.Equal(400, missing);
        Assert.Contains("senha da VPN", body.GetProperty("error").GetString());

        await Call(local, "POST", "setup", "{\"username\":\"alex.carlos\",\"password\":\"x\"}");
        await local.Current!;
        var (_, job, _) = await Call(local, "GET", "setup");
        Assert.False(job.GetProperty("ok").GetBoolean());
        Assert.Equal("A senha de administrador foi cancelada.", job.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Preparing_again_keeps_the_saved_password_when_left_blank()
    {
        new VpnSettings { Username = "alex.carlos", Password = "guardada", ManagementPassword = "m", ManagementPort = 1 }.Save();
        VpnSetup.SetupRequest? got = null;
        var local = Local((req, _, _) => { got = req; return Task.FromResult(new VpnSetup.SetupResult(true, null)); });
        var (status, _, _) = await Call(local, "POST", "setup", "{\"username\":\"alex.carlos\",\"password\":\"\"}");
        Assert.Equal(200, status);
        await local.Current!;
        Assert.Equal("", got!.Password); // o preparo usa a guardada (PrepareAsync) — a tela não precisa reenviar
        var (_, info, _) = await Call(local, "GET", "info");
        Assert.True(info.GetProperty("configured").GetBoolean());
    }

    [Fact]
    public void Install_script_copies_the_staged_files_and_starts_the_service()
    {
        var settings = new VpnSettings { Username = "alex.carlos", Password = "p", ManagementPort = 47616, ManagementPassword = "mgmt-pw" };
        var (stage, script) = VpnSetup.StageInstall("/opt/homebrew/sbin/openvpn", Profile, settings);
        try
        {
            var text = File.ReadAllText(script);
            var config = File.ReadAllText(Path.Combine(stage, VpnSetup.ConfigName));
            Assert.Contains("management 127.0.0.1 47616", config);
            Assert.Contains("management-hold", config);
            Assert.Equal("mgmt-pw\n", File.ReadAllText(Path.Combine(stage, VpnSetup.PasswordFileName)).Replace("\r\n", "\n"));
            Assert.Contains(stage, text);
            if (OperatingSystem.IsMacOS())
            {
                Assert.Contains("launchctl bootstrap system", text);
                Assert.Contains("install -m 600 -o root -g wheel", text);
                Assert.Contains(VpnSetup.MacDir + "/dns.sh", config);
                Assert.Contains("<string>--config</string>", File.ReadAllText(Path.Combine(stage, "daemon.plist")));
            }
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(stage));
        }
        finally
        {
            Directory.Delete(stage, true);
        }
    }
}
