using System.Net;
using System.Net.Sockets;
using System.Text;
using Cime.ExecutionAgent;
using Xunit;

namespace Cime.ExecutionAgent.Tests;

/// <summary>
/// 0121: VPN pela barra do topo — o motor (OpenVPN falso na interface de gerenciamento), o perfil do OpenVPN Connect
/// virando a configuração do motor, a VPN ligada por fora e o laço que avisa o PRMake.
/// </summary>
public class Vpn0121Tests
{
    private const string Code = "123456";
    private const string Password = "s3nh\"a\\x";

    // ---------------------------------------------------------------- motor

    [Fact]
    public async Task Engine_waiting_on_hold_is_disconnected()
    {
        await using var vpn = FakeOpenVpn.Start();
        var status = await Engine(vpn).ProbeAsync(default);
        Assert.True(status.Reachable);
        Assert.Equal(VpnStates.Disconnected, status.State);
    }

    [Fact]
    public async Task Connect_answers_the_static_challenge_with_SCRV1()
    {
        await using var vpn = FakeOpenVpn.Start();
        var r = await Engine(vpn).ConnectAsync(Code, default);

        Assert.Equal(VpnStates.Connected, r.State);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(FakeOpenVpn.ConnectedAt), r.ConnectedSince);
        Assert.Contains("hold release", vpn.Commands);
        Assert.Contains("hold off", vpn.Commands);
        Assert.Contains("username \"Auth\" \"alex.carlos\"", vpn.Commands);
        var expected = $"SCRV1:{B64(Password)}:{B64(Code)}";
        Assert.Contains($"password \"Auth\" \"{expected}\"", vpn.Commands);

        var after = await Engine(vpn).ProbeAsync(default);
        Assert.Equal(VpnStates.Connected, after.State);
    }

    [Fact]
    public async Task Wrong_code_waits_for_a_new_one_and_the_next_code_connects()
    {
        await using var vpn = FakeOpenVpn.Start();
        var wrong = await Engine(vpn).ConnectAsync("654321", default);
        Assert.Equal(VpnStates.NeedsCode, wrong.State);
        Assert.Contains("recusou", wrong.Message);

        var probe = await Engine(vpn).ProbeAsync(default);
        Assert.Equal(VpnStates.NeedsCode, probe.State); // o motor ficou pedindo (auth-retry interact)

        var right = await Engine(vpn).ConnectAsync(Code, default);
        Assert.Equal(VpnStates.Connected, right.State);
        Assert.Equal(1, vpn.Commands.Count(c => c == "hold release")); // o segundo responde o pedido pendente
    }

    [Fact]
    public async Task Expired_session_asks_for_a_new_code()
    {
        await using var vpn = FakeOpenVpn.Start();
        vpn.ExpireSessionOnce = true;
        var r = await Engine(vpn).ConnectAsync(Code, default);
        Assert.Equal(VpnStates.NeedsCode, r.State);
        Assert.Contains("venceu", r.Message);
    }

    [Fact]
    public async Task Concatenated_challenge_format_glues_password_and_code()
    {
        await using var vpn = FakeOpenVpn.Start(scFlags: 3);
        vpn.ExpectedSecret = Password + Code;
        var r = await Engine(vpn).ConnectAsync(Code, default);
        Assert.Equal(VpnStates.Connected, r.State);
    }

    [Fact]
    public async Task Without_a_code_the_static_challenge_is_not_answered()
    {
        await using var vpn = FakeOpenVpn.Start();
        var r = await Engine(vpn).ConnectAsync(null, default);
        Assert.Equal(VpnStates.NeedsCode, r.State);
        Assert.DoesNotContain(vpn.Commands, c => c.StartsWith("password"));
    }

    [Fact]
    public async Task Disconnect_stops_the_engine_and_it_comes_back_on_hold()
    {
        await using var vpn = FakeOpenVpn.Start();
        await Engine(vpn).ConnectAsync(Code, default);
        var r = await Engine(vpn).DisconnectAsync(default);
        Assert.Equal(VpnStates.Disconnected, r.State);
        Assert.Contains("signal SIGTERM", vpn.Commands);
        Assert.Equal(VpnStates.Disconnected, (await Engine(vpn).ProbeAsync(default)).State);
    }

    [Fact]
    public async Task Wrong_management_password_or_no_engine_is_unreachable()
    {
        await using var vpn = FakeOpenVpn.Start();
        var settings = Settings(vpn.Port);
        settings.ManagementPassword = "outra";
        Assert.False((await new VpnEngine(settings, _ => { }).ProbeAsync(default)).Reachable);

        var nobody = Settings(FreePort());
        var down = await new VpnEngine(nobody, _ => { }).ProbeAsync(default);
        Assert.False(down.Reachable);
        Assert.Contains("não respondeu", down.Message);
    }

    [Fact]
    public void Dynamic_challenge_CRV1_is_answered_with_its_state_id()
    {
        var engine = new VpnEngine(Settings(1), _ => { });
        Assert.Null(engine.Parse(">PASSWORD:Verification Failed: 'Auth' ['CRV1:R,E:Om01u7Fh4LrGBS7uh0SWmzwabUiGiW6l:Y3Ix:Enter code']"));
        var need = engine.Parse(">PASSWORD:Need 'Auth' username/password");
        Assert.Equal(VpnEngine.PendingKind.Password, need!.Kind);
        Assert.Null(need.StaticChallenge);
        Assert.Equal("\"a\\\"b\\\\c\"", VpnEngine.Quote("a\"b\\c"));
        Assert.Equal("CONNECTED", VpnEngine.ParseState("1733339999,CONNECTED,SUCCESS,10.0.0.2,1.2.3.4,1194,,")!.State);
        Assert.Null(VpnEngine.ParseState("SUCCESS: real-time state notification set to ON"));
    }

    // ---------------------------------------------------------------- perfil → configuração do motor

    private const string Profile = """
        # Automatically generated OpenVPN client config file
        # OVPN_ACCESS_SERVER_USERNAME=alex.carlos
        # OVPN_ACCESS_SERVER_PROFILE=alex.carlos@securityaccess.solvacelabs.com
        client
        dev tun
        remote securityaccess.solvacelabs.com 1194 udp
        auth-user-pass /tmp/creds.txt
        static-challenge "Enter Authenticator Code" 1
        management 127.0.0.1 9999
        script-security 3
        up /tmp/evil.sh
        <ca>
        -----BEGIN CERTIFICATE-----
        MIIB
        -----END CERTIFICATE-----
        </ca>
        """;

    [Fact]
    public void Profile_metadata_comes_from_the_access_server_comments()
    {
        var meta = VpnSetup.ProfileMeta.Parse(Profile);
        Assert.Equal("alex.carlos", meta.Username);
        Assert.Equal("alex.carlos@securityaccess.solvacelabs.com", meta.Name);
        Assert.True(meta.NeedsPassword);
        Assert.True(meta.StaticChallenge);
        Assert.False(VpnSetup.ProfileMeta.Parse("client\nremote x 1194\n").NeedsPassword);
    }

    [Fact]
    public void Engine_config_keeps_the_profile_and_adds_the_prmake_block()
    {
        var config = VpnSetup.EngineConfig(Profile, 47616, @"C:\ProgramData\PRMake\vpn\management.pw", "/x/dns.sh", null);
        var lines = config.Split('\n');

        Assert.Contains("static-challenge \"Enter Authenticator Code\" 1", lines);
        Assert.Contains("auth-user-pass", lines); // sem o arquivo: a senha vem pela interface
        Assert.DoesNotContain("auth-user-pass /tmp/creds.txt", lines);
        Assert.DoesNotContain("management 127.0.0.1 9999", lines);
        Assert.DoesNotContain("up /tmp/evil.sh", lines);
        Assert.DoesNotContain("script-security 3", lines);
        Assert.Contains("MIIB", config);
        Assert.Contains("management 127.0.0.1 47616 \"C:/ProgramData/PRMake/vpn/management.pw\"", lines);
        Assert.Contains("management-hold", lines);
        Assert.Contains("management-query-passwords", lines);
        Assert.Contains("auth-retry interact", lines);
        Assert.Contains("up \"/x/dns.sh\"", lines);
        Assert.Contains("data-ciphers AES-256-GCM:AES-128-GCM:CHACHA20-POLY1305:AES-256-CBC", lines);

        // Rodar o setup de novo sobre a própria saída não duplica o bloco.
        var again = VpnSetup.EngineConfig(config, 47617, "/etc/prmake-vpn/management.pw", null, null);
        Assert.Single(again.Split('\n'), l => l.StartsWith("management 127.0.0.1"));
        Assert.Contains("management 127.0.0.1 47617 \"/etc/prmake-vpn/management.pw\"", again.Split('\n'));
        Assert.DoesNotContain("up \"/x/dns.sh\"", again.Split('\n'));
    }

    [Fact]
    public void Script_path_with_spaces_is_quoted_for_the_engine_command_line()
    {
        var config = VpnSetup.EngineConfig(Profile, 47616, "/Library/Application Support/PRMake/vpn/management.pw",
            "/Library/Application Support/PRMake/vpn/dns.sh", null);
        var lines = config.Split('\n');
        Assert.Contains("up \"'/Library/Application Support/PRMake/vpn/dns.sh'\"", lines);
        Assert.Contains("down \"'/Library/Application Support/PRMake/vpn/dns.sh'\"", lines);
        Assert.Contains("management 127.0.0.1 47616 \"/Library/Application Support/PRMake/vpn/management.pw\"", lines);
    }

    /// <summary>
    /// O motor de verdade (quando instalado nesta máquina) aceita a configuração gerada — com caminhos com espaço, como no
    /// macOS — e fica parado esperando o PRMake. Sem o motor instalado, o teste não tem o que conferir.
    /// </summary>
    [Fact]
    public async Task Real_engine_accepts_the_generated_config_and_waits_on_hold()
    {
        var openvpn = VpnSetup.FindOpenVpn();
        if (openvpn is null || OperatingSystem.IsWindows()) return;

        var dir = Directory.CreateTempSubdirectory("vpn 0121 ").FullName; // com espaço, como "Application Support"
        try
        {
            var port = FreePort();
            File.WriteAllText(Path.Combine(dir, "management.pw"), "pw-0121\n");
            File.WriteAllText(Path.Combine(dir, "dns.sh"), "#!/bin/sh\nexit 0\n");
            File.SetUnixFileMode(Path.Combine(dir, "dns.sh"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            const string profile = """
                client
                dev tun
                remote vpn.example.invalid 1194 udp
                auth-user-pass
                static-challenge "Enter Authenticator Code" 1
                <ca>
                x
                </ca>
                """;
            var config = Path.Combine(dir, "prmake-vpn.ovpn");
            File.WriteAllText(config, VpnSetup.EngineConfig(profile, port, Path.Combine(dir, "management.pw"), Path.Combine(dir, "dns.sh"), null));

            var psi = new System.Diagnostics.ProcessStartInfo(openvpn) { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "--config", config, "--cd", dir }) psi.ArgumentList.Add(a);
            using var process = System.Diagnostics.Process.Start(psi)!;
            var output = new StringBuilder();
            process.OutputDataReceived += (_, e) => { lock (output) output.AppendLine(e.Data); };
            process.ErrorDataReceived += (_, e) => { lock (output) output.AppendLine(e.Data); };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            try
            {
                var engine = new VpnEngine(new VpnSettings { ManagementPort = port, ManagementPassword = "pw-0121", Username = "u", Password = "p" }, _ => { });
                VpnEngineStatus? status = null;
                for (var i = 0; i < 50 && !process.HasExited; i++)
                {
                    status = await engine.ProbeAsync(default);
                    if (status.Reachable) break;
                    await Task.Delay(100);
                }
                Assert.True(status is { Reachable: true }, $"o motor não subiu: {output}");
                Assert.Equal(VpnStates.Disconnected, status!.State);
            }
            finally
            {
                if (!process.HasExited) process.Kill();
                await process.WaitForExitAsync();
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    // ---------------------------------------------------------------- VPN ligada por fora

    [Fact]
    public void Mac_scutil_lists_openvpn_connect_and_system_vpns()
    {
        const string disconnected = """
            Available network connection services in the current set (*=enabled):
            * (Disconnected)   D644A24F-8A10-4F53-8207-5E3BBD50EEF8 VPN (org.openvpn.client.app) "alex.carlos@securityaccess.solvacelabs.com [profile-69] [VPN:org.openvpn.client.app]
            """;
        Assert.Null(VpnDetector.ParseScutil(disconnected));

        var connect = VpnDetector.ParseScutil(disconnected.Replace("(Disconnected)", "(Connected)"));
        Assert.Equal(new ExternalVpn(VpnStates.ViaOpenVpnConnect, "OpenVPN Connect"), connect);

        var native = VpnDetector.ParseScutil("""* (Connected)      7A1B IPSec "Solvace IKEv2"  [IPSec]""");
        Assert.Equal(new ExternalVpn(VpnStates.ViaSystem, "Solvace IKEv2"), native);
    }

    [Fact]
    public void OpenVpn_connect_state_file()
    {
        var dir = Directory.CreateTempSubdirectory("vpn-0121-").FullName;
        try
        {
            var file = Path.Combine(dir, "service_state.json");
            File.WriteAllText(file, """{"last_connection_state":"Error","error_code":"SESSION_EXPIRED"}""");
            Assert.Null(VpnDetector.OpenVpnConnectState(file));
            File.WriteAllText(file, """{"last_connection_state":"Connected"}""");
            Assert.Equal(VpnStates.ViaOpenVpnConnect, VpnDetector.OpenVpnConnectState(file)!.Via);
            Assert.Null(VpnDetector.OpenVpnConnectState(Path.Combine(dir, "nada.json")));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Windows_and_linux_interfaces()
    {
        VpnDetector.NetInterface I(string name, string desc, bool up = true, bool addr = true, bool ppp = false) => new(name, desc, up, addr, ppp);

        Assert.Equal(new ExternalVpn(VpnStates.ViaOpenVpnConnect, "OpenVPN Connect"),
            VpnDetector.FromInterfaces([I("Ethernet", "Intel(R) Ethernet"), I("Local Area Connection", "OpenVPN Connect DCO Adapter")], windows: true));
        Assert.Equal(new ExternalVpn(VpnStates.ViaSystem, "Solvace"),
            VpnDetector.FromInterfaces([I("Solvace", "WAN Miniport (IKEv2)", ppp: true)], windows: true));
        Assert.Null(VpnDetector.FromInterfaces([I("OpenVPN Wintun", "Wintun Userspace Tunnel", up: false)], windows: true));
        Assert.Null(VpnDetector.FromInterfaces([I("Wi-Fi", "Intel(R) Wi-Fi 6")], windows: true));

        Assert.Equal(new ExternalVpn(VpnStates.ViaSystem, "tun0"), VpnDetector.FromInterfaces([I("eth0", "eth0"), I("tun0", "tun0")], windows: false));
        Assert.Equal("wg0", VpnDetector.FromInterfaces([I("wg0", "wg0")], windows: false)!.Name);
        Assert.Null(VpnDetector.FromInterfaces([I("docker0", "docker0"), I("tun0", "tun0", addr: false)], windows: false));
    }

    // ---------------------------------------------------------------- laço

    [Fact]
    public async Task Not_prepared_answers_the_screen_with_the_setup_step()
    {
        var api = new FakeApi { Claims = { new VpnClaim { Id = Guid.NewGuid(), Action = "connect", Code = Code } } };
        var runner = new VpnRunner(api, () => null, _ => throw new InvalidOperationException(), _ => Task.FromResult<ExternalVpn?>(null));
        await runner.TickAsync(true, default);

        var answer = Assert.Single(api.Reports, r => r.CommandId is not null);
        Assert.False(answer.Configured);
        Assert.Equal(VpnStates.Disconnected, answer.State);
        Assert.Contains("Preparar esta máquina", answer.Message);
        Assert.DoesNotContain("prmake-agent", answer.Message); // nada de terminal
    }

    [Fact]
    public async Task Connect_reports_connecting_then_the_result_for_that_request()
    {
        var engine = new FakeEngine();
        var id = Guid.NewGuid();
        var api = new FakeApi { Claims = { new VpnClaim { Id = id, Action = "connect", Code = Code } } };
        var runner = Runner(api, engine);
        await runner.TickAsync(true, default);

        Assert.Equal(Code, engine.LastCode);
        Assert.Equal(VpnStates.Connecting, api.Reports[0].State);
        Assert.Null(api.Reports[0].CommandId);
        var done = api.Reports[1];
        Assert.Equal((VpnStates.Connected, VpnStates.ViaPrmake, id), (done.State, done.Via, done.CommandId));
        Assert.Equal("alex.carlos@vpn", done.Profile);
        Assert.Equal(2, api.Reports.Count); // a conferência logo depois não repete o mesmo estado
    }

    [Fact]
    public async Task Outside_vpn_is_green_and_connect_does_not_start_a_second_one()
    {
        var engine = new FakeEngine();
        var outside = new ExternalVpn(VpnStates.ViaOpenVpnConnect, "OpenVPN Connect");
        var id = Guid.NewGuid();
        var api = new FakeApi { Claims = { new VpnClaim { Id = id, Action = "connect", Code = Code } } };
        var runner = Runner(api, engine, outside);
        await runner.TickAsync(true, default);

        Assert.Null(engine.LastCode);
        var answer = api.Reports[0];
        Assert.Equal((VpnStates.Connected, VpnStates.ViaOpenVpnConnect, id), (answer.State, answer.Via, answer.CommandId));
        Assert.Contains("já está conectada", answer.Message);
    }

    [Fact]
    public async Task Reports_only_on_change_or_every_five_minutes()
    {
        var now = DateTimeOffset.Parse("2026-12-04T20:00:00Z");
        var engine = new FakeEngine();
        var api = new FakeApi();
        var runner = Runner(api, engine, clock: () => now);

        await runner.TickAsync(false, default);
        await runner.TickAsync(false, default);
        Assert.Single(api.Reports);

        now = now.AddMinutes(5);
        await runner.TickAsync(false, default);
        Assert.Equal(2, api.Reports.Count);

        engine.State = VpnStates.NeedsCode; // sessão venceu no servidor da VPN
        await runner.TickAsync(false, default);
        Assert.Equal(VpnStates.NeedsCode, api.Reports[^1].State);
        Assert.Equal(0, api.NextCalls); // sem pedir à fila quando não acordado
    }

    [Fact]
    public async Task Refused_code_stays_on_screen_until_something_changes()
    {
        var engine = new FakeEngine { ConnectResult = new VpnEngineResult(VpnStates.NeedsCode, "O servidor da VPN recusou a senha ou o código.") };
        var api = new FakeApi { Claims = { new VpnClaim { Id = Guid.NewGuid(), Action = "connect", Code = "000000" } } };
        var runner = Runner(api, engine);
        engine.AfterConnect = VpnStates.NeedsCode;
        await runner.TickAsync(true, default);
        await runner.TickAsync(false, default);

        Assert.All(api.Reports.Skip(1), r => Assert.Contains("recusou", r.Message));
    }

    [Fact]
    public async Task Engine_restarting_after_disconnect_is_not_an_alarm()
    {
        var now = DateTimeOffset.Parse("2026-12-04T20:00:00Z");
        var engine = new FakeEngine { State = VpnStates.Connected };
        var api = new FakeApi { Claims = { new VpnClaim { Id = Guid.NewGuid(), Action = "disconnect" } } };
        var runner = Runner(api, engine, clock: () => now);
        engine.Reachable = false;
        await runner.TickAsync(true, default);
        Assert.All(api.Reports, r => Assert.Null(r.Message));

        now = now.AddMinutes(1);
        await runner.TickAsync(false, default);
        Assert.Contains("não respondeu", api.Reports[^1].Message);
    }

    // ---------------------------------------------------------------- dublês

    private static VpnRunner Runner(FakeApi api, FakeEngine engine, ExternalVpn? outside = null, Func<DateTimeOffset>? clock = null) =>
        new(api, () => Settings(1), _ => engine, _ => Task.FromResult(outside), clock);

    private static VpnEngine Engine(FakeOpenVpn vpn) => new(Settings(vpn.Port), _ => { });

    private static VpnSettings Settings(int port) => new()
    {
        Profile = "alex.carlos@vpn",
        Username = "alex.carlos",
        Password = Password,
        ManagementPort = port,
        ManagementPassword = FakeOpenVpn.ManagementPassword
    };

    private static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private sealed class FakeApi : IVpnApi
    {
        public List<VpnClaim> Claims { get; } = [];
        public List<VpnReport> Reports { get; } = [];
        public int NextCalls;

        public Task<VpnClaim?> NextVpnAsync(CancellationToken ct)
        {
            NextCalls++;
            if (Claims.Count == 0) return Task.FromResult<VpnClaim?>(null);
            var c = Claims[0];
            Claims.RemoveAt(0);
            return Task.FromResult<VpnClaim?>(c);
        }

        public Task ReportVpnAsync(VpnReport report, CancellationToken ct)
        {
            Reports.Add(report);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeEngine : IVpnEngine
    {
        public string State = VpnStates.Disconnected;
        public bool Reachable = true;
        public string? LastCode;
        public VpnEngineResult? ConnectResult;
        public string AfterConnect = VpnStates.Connected;

        public Task<VpnEngineStatus> ProbeAsync(CancellationToken ct) => Task.FromResult(Reachable
            ? new VpnEngineStatus(true, State, State == VpnStates.Connected ? DateTimeOffset.Parse("2026-12-04T19:00:00Z") : null, null)
            : VpnEngineStatus.Unreachable("O serviço da VPN do PRMake não respondeu nesta máquina."));

        public Task<VpnEngineResult> ConnectAsync(string? code, CancellationToken ct, TimeSpan? timeout = null)
        {
            LastCode = code;
            State = AfterConnect;
            return Task.FromResult(ConnectResult ?? new VpnEngineResult(VpnStates.Connected, null, DateTimeOffset.Parse("2026-12-04T19:00:00Z")));
        }

        public Task<VpnEngineResult> DisconnectAsync(CancellationToken ct)
        {
            State = VpnStates.Disconnected;
            return Task.FromResult(new VpnEngineResult(VpnStates.Disconnected, null));
        }
    }

    /// <summary>
    /// OpenVPN falso na interface de gerenciamento: senha, hold, pedido de senha com static-challenge, estado e SIGTERM
    /// (volta ao hold, como o serviço do sistema faz). Uma conexão por vez, como o OpenVPN.
    /// </summary>
    private sealed class FakeOpenVpn : IAsyncDisposable
    {
        public const string ManagementPassword = "pw-gerencia";
        public const long ConnectedAt = 1733339999;

        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly int _scFlags;
        private Task? _loop;
        private string _mode = "hold"; // hold | password | connected
        public List<string> Commands { get; } = [];
        public bool ExpireSessionOnce;
        public string? ExpectedSecret;
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        private FakeOpenVpn(int scFlags) => _scFlags = scFlags;

        public static FakeOpenVpn Start(int scFlags = 1)
        {
            var f = new FakeOpenVpn(scFlags);
            f._listener.Start();
            f._loop = f.RunAsync();
            return f;
        }

        private string Need => $">PASSWORD:Need 'Auth' username/password SC:{_scFlags},Enter Authenticator Code";

        private async Task RunAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
                catch (OperationCanceledException) { return; }
                using (client)
                {
                    try { await ServeAsync(client); }
                    catch (IOException) { }
                    catch (OperationCanceledException) { return; }
                }
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            var stream = client.GetStream();
            var reader = new StreamReader(stream, Encoding.UTF8);
            async Task Say(string s)
            {
                var b = Encoding.UTF8.GetBytes(s);
                await stream.WriteAsync(b, _stop.Token);
            }

            await Say("ENTER PASSWORD:");
            if (await reader.ReadLineAsync(_stop.Token) != ManagementPassword)
            {
                await Say("ERROR: bad password\n");
                return;
            }
            await Say("SUCCESS: password is correct\n>INFO:OpenVPN Management Interface Version 5 -- type 'help' for more info\n");
            if (_mode == "hold") await Say(">HOLD:Waiting for hold release:0\n");
            if (_mode == "password") await Say(Need + "\n");

            string? user = null;
            while (await reader.ReadLineAsync(_stop.Token) is { } line)
            {
                lock (Commands) Commands.Add(line);
                switch (line)
                {
                    case "state":
                        await Say(_mode == "connected" ? $"{ConnectedAt},CONNECTED,SUCCESS,10.8.0.6,1.2.3.4,1194,,\nEND\n"
                            : _mode == "password" ? $"{ConnectedAt - 5},AUTH,,,,,,\nEND\n" : "END\n");
                        break;
                    case "state on":
                    case "hold off":
                    case "hold on":
                        await Say("SUCCESS: ok\n");
                        break;
                    case "hold release":
                        await Say("SUCCESS: hold release succeeded\n");
                        _mode = "password";
                        await Say($">STATE:{ConnectedAt - 10},TCP_CONNECT,,,,,,\n{Need}\n");
                        break;
                    case "signal SIGTERM":
                        await Say("SUCCESS: signal SIGTERM thrown\n");
                        _mode = "hold";
                        return; // o processo sai; o serviço sobe de novo parado no hold
                    case "quit":
                        return;
                    default:
                        if (line.StartsWith("username \"Auth\" ", StringComparison.Ordinal))
                        {
                            user = line;
                            await Say("SUCCESS: 'Auth' username entered, but not yet verified\n");
                        }
                        else if (line.StartsWith("password \"Auth\" ", StringComparison.Ordinal))
                        {
                            await Say("SUCCESS: 'Auth' password entered, but not yet verified\n");
                            var expected = VpnEngine.Quote(ExpectedSecret ?? $"SCRV1:{B64(Password)}:{B64(Code)}");
                            if (ExpireSessionOnce)
                            {
                                ExpireSessionOnce = false;
                                await Say(">PASSWORD:Verification Failed: 'Auth' ['SESSION: Your session has expired, please reauthenticate']\n" + Need + "\n");
                            }
                            else if (user == "username \"Auth\" \"alex.carlos\"" && line == $"password \"Auth\" {expected}")
                            {
                                _mode = "connected";
                                await Say($">STATE:{ConnectedAt - 2},GET_CONFIG,,,,,,\n>STATE:{ConnectedAt},CONNECTED,SUCCESS,10.8.0.6,1.2.3.4,1194,,\n");
                            }
                            else
                            {
                                await Say(">PASSWORD:Verification Failed: 'Auth'\n" + Need + "\n");
                            }
                        }
                        else
                        {
                            await Say("ERROR: unknown command\n");
                        }
                        break;
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            _listener.Stop();
            if (_loop is not null) await Task.WhenAny(_loop, Task.Delay(2000));
        }
    }
}
