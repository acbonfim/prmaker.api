using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Cime.ExecutionAgent;

/// <summary>
/// 0121: <c>prmake-agent vpn setup|status|connect|disconnect|remove</c> — prepara UMA VEZ a VPN do PRMake nesta máquina:
/// <list type="number">
/// <item>pega o perfil do OpenVPN Connect (ou <c>--profile arquivo.ovpn</c>) e o usuário que está nele;</item>
/// <item>pede a senha da VPN (fica só em <c>~/.prmake-agent/vpn.json</c>, permissão 600);</item>
/// <item>instala o motor (OpenVPN 2.6 já instalado pela pessoa: brew/apt/winget) como serviço do sistema, parado
/// esperando o PRMake (<c>management-hold</c>), com a interface de gerenciamento em 127.0.0.1 e senha — pede
/// administrador só nesse passo (sudo no macOS/Linux; PowerShell como administrador no Windows);</item>
/// <item>macOS: script que aplica o DNS que a VPN manda (o OpenVPN puro não faz isso no macOS); Linux: o script da
/// distribuição (<c>update-systemd-resolved</c>/<c>update-resolv-conf</c>) quando existe.</item>
/// </list>
/// Depois disso o executor liga e desliga sem administrador. O código do autenticador vem pela tela do PRMake (ou por
/// <c>vpn connect</c> aqui no terminal).
/// </summary>
public static partial class VpnSetup
{
    public const string MacLabel = "br.app.softhouse.prmake-vpn";
    public const string LinuxUnit = "prmake-vpn.service";
    public const string WindowsTask = "PRMake VPN";
    public const string ConfigName = "prmake-vpn.ovpn";
    public const string PasswordFileName = "management.pw";

    public static string MacDir => "/Library/Application Support/PRMake/vpn";
    public static string MacPlist => $"/Library/LaunchDaemons/{MacLabel}.plist";
    public static string LinuxDir => "/etc/prmake-vpn";
    public static string LinuxUnitPath => $"/etc/systemd/system/{LinuxUnit}";
    public static string WindowsDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PRMake", "vpn");

    private const string Marker = "# --- PRMake: VPN pela barra do topo (prmake-agent vpn setup) ---";

    public static async Task<int> CliAsync(string[] args)
    {
        var sub = args.Length > 1 ? args[1].ToLowerInvariant() : "help";
        string? Option(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        switch (sub)
        {
            case "setup":
                return await SetupAsync(Option("--profile"), Option("--user"), args.Contains("--password-stdin"));
            case "status":
                return await StatusAsync();
            case "connect":
                return await ConnectAsync(args.Length > 2 && !args[2].StartsWith("--") ? args[2] : null);
            case "disconnect":
            {
                var settings = RequireSettings();
                var r = await new VpnEngine(settings, Console.WriteLine).DisconnectAsync(CancellationToken.None);
                Console.WriteLine(r.State == VpnStates.Disconnected ? "VPN desligada." : r.Message);
                return 0;
            }
            case "remove":
                return await RemoveAsync();
            default:
                Console.WriteLine("""
                    prmake-agent vpn — VPN pela barra do topo do PRMake

                      setup [--profile arquivo.ovpn] [--user nome] [--password-stdin]
                                    prepara esta máquina (uma vez; pede administrador só para instalar o serviço)
                      status        mostra o estado da VPN do PRMake e de VPNs ligadas por fora
                      connect [código]  conecta aqui pelo terminal (o código do autenticador)
                      disconnect    desliga a VPN que o PRMake ligou
                      remove        tira o serviço da VPN do PRMake e a senha guardada
                    """);
                return sub == "help" ? 0 : 1;
        }
    }

    // ── setup ────────────────────────────────────────────────────────────────────────────────────

    private static async Task<int> SetupAsync(string? profileArg, string? userArg, bool passwordFromStdin)
    {
        if (!Paths.IsWindows && Environment.UserName == "root")
            throw new InvalidOperationException("rode sem sudo: o setup pede a senha de administrador só no passo que precisa (e guarda a senha da VPN na SUA pasta).");
        if (Paths.IsWindows && !await IsWindowsAdminAsync())
            throw new InvalidOperationException("no Windows, abra o PowerShell como administrador (botão direito → Executar como administrador) e rode de novo: prmake-agent vpn setup");

        // 1. perfil
        var profilePath = profileArg ?? PickProfile();
        if (profilePath is null)
        {
            Console.WriteLine(OperatingSystem.IsLinux()
                ? "Informe o perfil: prmake-agent vpn setup --profile /caminho/perfil.ovpn (o mesmo arquivo usado no openvpn3 ou baixado do portal da VPN)."
                : "Não achei perfil no OpenVPN Connect desta máquina. Importe o perfil nele (ou informe: --profile /caminho/perfil.ovpn).");
            return 2;
        }
        var profileText = await File.ReadAllTextAsync(profilePath);
        var meta = ProfileMeta.Parse(profileText);
        Console.WriteLine($"perfil: {meta.Name ?? Path.GetFileName(profilePath)} ({profilePath})");

        // 2. motor
        var openvpn = FindOpenVpn();
        if (openvpn is null)
        {
            Console.WriteLine(InstallHint());
            return 2;
        }
        var version = await OpenVpnVersionAsync(openvpn);
        Console.WriteLine($"motor: {openvpn} ({version ?? "versão desconhecida"})");
        if (version is { } v && Version.TryParse(v, out var parsed) && parsed < new Version(2, 5))
            Console.WriteLine("aviso: o perfil da Solvace precisa do OpenVPN 2.5 ou mais novo — atualize o motor se a conexão falhar.");

        // 3. usuário e senha
        var previous = VpnSettings.Load();
        string? username = null, password = null;
        if (meta.NeedsPassword)
        {
            username = userArg ?? meta.Username ?? Ask("usuário da VPN: ");
            password = passwordFromStdin ? Console.In.ReadLine() : AskSecret($"senha da VPN de {username} (fica só nesta máquina; Enter = manter a atual): ");
            if (string.IsNullOrEmpty(password) && previous?.Username == username) password = previous?.Password;
            if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password))
                throw new InvalidOperationException("usuário e senha da VPN são obrigatórios para este perfil.");
        }

        // 4. serviço do sistema
        var settings = new VpnSettings
        {
            Profile = meta.Name ?? Path.GetFileNameWithoutExtension(profilePath),
            ProfileSource = profilePath,
            Username = username,
            Password = password,
            NeedsPassword = meta.NeedsPassword,
            ManagementPort = previous?.ManagementPort is > 0 and var p && p == VpnSettings.DefaultManagementPort ? p : FreePort(),
            ManagementPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant(),
            InstalledAt = DateTimeOffset.UtcNow
        };
        var installed = Paths.IsMac ? await InstallMacAsync(openvpn, profileText, settings)
            : Paths.IsWindows ? await InstallWindowsAsync(openvpn, profileText, settings)
            : await InstallLinuxAsync(openvpn, profileText, settings);
        if (!installed) return 1;
        settings.Save();

        // 5. conferência
        Console.Write("esperando o serviço da VPN responder");
        var engine = new VpnEngine(settings, _ => { });
        for (var i = 0; i < 20; i++)
        {
            var status = await engine.ProbeAsync(CancellationToken.None);
            if (status.Reachable)
            {
                Console.WriteLine(" ok");
                Console.WriteLine("""

                    Pronto. Conecte pelo ícone da VPN na barra do PRMake (de qualquer lugar, com o código do autenticador)
                    ou aqui: prmake-agent vpn connect
                    O OpenVPN Connect pode continuar instalado: o PRMake não liga uma VPN por cima de outra já conectada.
                    """);
                return 0;
            }
            Console.Write('.');
            await Task.Delay(1000);
        }
        Console.WriteLine();
        Console.WriteLine($"o serviço não respondeu na porta {settings.ManagementPort}. Veja o log: {EngineLogPath()}");
        return 1;
    }

    /// <summary>Perfis do OpenVPN Connect desta máquina (o mais recente; iguais contam uma vez; vários diferentes → pergunta).</summary>
    private static string? PickProfile()
    {
        var dir = Paths.IsMac ? Path.Combine(Paths.Home, "Library", "Application Support", "OpenVPN Connect", "profiles")
            : Paths.IsWindows ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenVPN Connect", "profiles")
            : null;
        if (dir is null || !Directory.Exists(dir)) return null;
        var files = Directory.GetFiles(dir, "*.ovpn")
            .Select(f => new FileInfo(f))
            .OrderBy(f => f.Name.Equals("bundled.ovpn", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(f => f.LastWriteTimeUtc)
            .GroupBy(f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f.FullName))))
            .Select(g => g.First())
            .ToList();
        if (files.Count <= 1) return files.FirstOrDefault()?.FullName;
        Console.WriteLine("perfis do OpenVPN Connect:");
        for (var i = 0; i < files.Count; i++)
            Console.WriteLine($"  {i + 1}. {ProfileMeta.Parse(File.ReadAllText(files[i].FullName)).Name ?? files[i].Name}");
        var answer = Ask("qual (número): ");
        return int.TryParse(answer, out var n) && n >= 1 && n <= files.Count ? files[n - 1].FullName : null;
    }

    // ── configuração do motor ────────────────────────────────────────────────────────────────────

    /// <summary>Dados do perfil (comentários do Access Server e se pede senha).</summary>
    public sealed record ProfileMeta(string? Name, string? Username, bool NeedsPassword, bool StaticChallenge)
    {
        public static ProfileMeta Parse(string text)
        {
            string? Comment(string key) =>
                Regex.Match(text, $@"^#\s*{key}=(.+)$", RegexOptions.Multiline) is { Success: true } m ? m.Groups[1].Value.Trim() : null;
            var lines = text.Split('\n').Select(l => l.Trim()).ToList();
            return new ProfileMeta(
                Comment("OVPN_ACCESS_SERVER_PROFILE"),
                Comment("OVPN_ACCESS_SERVER_USERNAME"),
                lines.Any(l => l == "auth-user-pass" || l.StartsWith("auth-user-pass ", StringComparison.Ordinal)),
                lines.Any(l => l.StartsWith("static-challenge ", StringComparison.Ordinal)));
        }
    }

    /// <summary>
    /// Perfil + o bloco do PRMake: gerenciamento em 127.0.0.1 com senha, parado esperando (<c>management-hold</c>),
    /// senha pela interface, pedir de novo se recusar (<c>auth-retry interact</c>) e o DNS. Tira do perfil o que conflita.
    /// Caminhos com "/" (o OpenVPN no Windows aceita e a barra invertida é escape no arquivo).
    /// </summary>
    public static string EngineConfig(string profile, int port, string passwordFile, string? dnsUp, string? dnsDown)
    {
        var kept = new List<string>();
        var inMarker = false;
        foreach (var raw in profile.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line == Marker) { inMarker = true; continue; }
            if (inMarker) continue;
            if (Overridden().IsMatch(line)) continue;
            // auth-user-pass com arquivo: a senha vem pela interface.
            if (line.StartsWith("auth-user-pass ", StringComparison.Ordinal)) { kept.Add("auth-user-pass"); continue; }
            kept.Add(raw.TrimEnd('\r'));
        }
        while (kept.Count > 0 && kept[^1].Length == 0) kept.RemoveAt(kept.Count - 1);

        var sb = new StringBuilder(string.Join('\n', kept));
        sb.Append("\n\n").Append(Marker).Append('\n');
        sb.Append($"management 127.0.0.1 {port} \"{passwordFile.Replace('\\', '/')}\"\n");
        sb.Append("management-hold\n");
        sb.Append("management-query-passwords\n");
        sb.Append("auth-retry interact\n");
        if (!profile.Contains("\ndata-ciphers ", StringComparison.Ordinal))
            sb.Append("data-ciphers AES-256-GCM:AES-128-GCM:CHACHA20-POLY1305:AES-256-CBC\n");
        if (dnsUp is not null)
        {
            sb.Append("script-security 2\n");
            sb.Append($"up \"{dnsUp.Replace('\\', '/')}\"\n");
            sb.Append($"down \"{(dnsDown ?? dnsUp).Replace('\\', '/')}\"\n");
            sb.Append("down-pre\n");
        }
        return sb.ToString();
    }

    [GeneratedRegex(@"^(management(-[a-z-]+)?|auth-retry|script-security|up|down|down-pre|daemon|log|log-append|data-ciphers-fallback)(\s|$)")]
    private static partial Regex Overridden();

    /// <summary>
    /// macOS: o OpenVPN puro não aplica o DNS que a VPN manda. Com domínio (<c>dhcp-option DOMAIN</c>) → resolvedor só
    /// para esses domínios; sem domínio → DNS da VPN no serviço de rede principal (guardado e devolvido ao desligar).
    /// </summary>
    public const string MacDnsScript = """
        #!/bin/sh
        # PRMake (prmake-agent vpn setup): aplica o DNS que a VPN manda (dhcp-option DNS/DOMAIN) no macOS.
        KEY="State:/Network/Service/br.app.softhouse.prmake-vpn/DNS"
        SAVED="/Library/Application Support/PRMake/vpn/primary-dns.saved"
        flush() { /usr/bin/dscacheutil -flushcache 2>/dev/null; /usr/bin/killall -HUP mDNSResponder 2>/dev/null; }
        case "$script_type" in
          up)
            servers=""; domains=""; i=1
            while :; do
              eval opt="\$foreign_option_$i"
              [ -z "$opt" ] && break
              case "$opt" in
                "dhcp-option DNS "*) servers="$servers ${opt#dhcp-option DNS }" ;;
                "dhcp-option DOMAIN "*|"dhcp-option DOMAIN-SEARCH "*|"dhcp-option ADAPTER_DOMAIN_SUFFIX "*) domains="$domains ${opt##* }" ;;
              esac
              i=$((i+1))
            done
            [ -z "$servers" ] && exit 0
            if [ -n "$domains" ]; then
              # Só os domínios da VPN vão para o DNS dela (o resto segue o DNS da rede).
              printf 'd.init\nd.add ServerAddresses *%s\nd.add SupplementalMatchDomains *%s\nd.add SearchDomains *%s\nset %s\n' \
                "$servers" "$domains" "$domains" "$KEY" | /usr/sbin/scutil
            else
              # Sem domínio: o DNS da VPN vale para tudo; guarda o da rede para devolver ao desligar.
              primary=$(printf 'show State:/Network/Global/IPv4\n' | /usr/sbin/scutil | awk '/PrimaryService/ {print $3}')
              [ -z "$primary" ] && exit 0
              original=$(printf 'show State:/Network/Service/%s/DNS\n' "$primary" | /usr/sbin/scutil \
                | awk '/ServerAddresses/ {on=1; next} on && /}/ {on=0} on && /: / {print $3}' | tr '\n' ' ')
              printf '%s\n%s\n' "$primary" "$original" > "$SAVED"
              printf 'd.init\nd.add ServerAddresses *%s\nset State:/Network/Service/%s/DNS\n' "$servers" "$primary" | /usr/sbin/scutil
            fi
            flush
            ;;
          down)
            printf 'remove %s\n' "$KEY" | /usr/sbin/scutil
            if [ -f "$SAVED" ]; then
              primary=$(sed -n 1p "$SAVED"); original=$(sed -n 2p "$SAVED")
              if [ -n "$original" ]; then
                printf 'd.init\nd.add ServerAddresses *%s\nset State:/Network/Service/%s/DNS\n' "$original" "$primary" | /usr/sbin/scutil
              fi
              rm -f "$SAVED"
            fi
            flush
            ;;
        esac
        exit 0
        """;

    // ── instalação por sistema ───────────────────────────────────────────────────────────────────

    private static async Task<bool> InstallMacAsync(string openvpn, string profile, VpnSettings settings)
    {
        var config = EngineConfig(profile, settings.ManagementPort, $"{MacDir}/{PasswordFileName}", $"{MacDir}/dns.sh", null);
        var plist = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0"><dict>
              <key>Label</key><string>{MacLabel}</string>
              <key>ProgramArguments</key><array>
                <string>{Xml(openvpn)}</string><string>--config</string><string>{Xml($"{MacDir}/{ConfigName}")}</string>
                <string>--cd</string><string>{Xml(MacDir)}</string>
                <string>--log-append</string><string>/Library/Logs/prmake-vpn.log</string>
              </array>
              <key>RunAtLoad</key><true/>
              <key>KeepAlive</key><true/>
              <key>ThrottleInterval</key><integer>3</integer>
            </dict></plist>
            """;
        var stage = Stage(new Dictionary<string, string>
        {
            [ConfigName] = config,
            [PasswordFileName] = settings.ManagementPassword + "\n",
            ["dns.sh"] = MacDnsScript.Replace("\r\n", "\n") + "\n",
            ["daemon.plist"] = plist
        });
        try
        {
            var script = $"""
                set -e
                mkdir -p {Sh(MacDir)}
                chmod 700 {Sh(MacDir)}
                install -m 600 -o root -g wheel {Sh(Path.Combine(stage, ConfigName))} {Sh($"{MacDir}/{ConfigName}")}
                install -m 600 -o root -g wheel {Sh(Path.Combine(stage, PasswordFileName))} {Sh($"{MacDir}/{PasswordFileName}")}
                install -m 755 -o root -g wheel {Sh(Path.Combine(stage, "dns.sh"))} {Sh($"{MacDir}/dns.sh")}
                launchctl bootout system/{MacLabel} 2>/dev/null || true
                install -m 644 -o root -g wheel {Sh(Path.Combine(stage, "daemon.plist"))} {Sh(MacPlist)}
                launchctl bootstrap system {Sh(MacPlist)}
                """;
            Console.WriteLine("instalando o serviço da VPN (pede a senha de administrador do Mac):");
            return await SudoAsync(script);
        }
        finally
        {
            Directory.Delete(stage, true);
        }
    }

    private static async Task<bool> InstallLinuxAsync(string openvpn, string profile, VpnSettings settings)
    {
        var dns = new[] { "/etc/openvpn/update-systemd-resolved", "/etc/openvpn/scripts/update-systemd-resolved", "/etc/openvpn/update-resolv-conf" }
            .FirstOrDefault(File.Exists);
        if (dns is null)
            Console.WriteLine("aviso: não achei o script de DNS do OpenVPN (pacote openvpn-systemd-resolved) — nomes internos podem não resolver pela VPN.");
        var config = EngineConfig(profile, settings.ManagementPort, $"{LinuxDir}/{PasswordFileName}", dns, null);
        var unit = $"""
            [Unit]
            Description=VPN do PRMake (OpenVPN parado até o PRMake conectar)
            After=network-online.target
            Wants=network-online.target

            [Service]
            ExecStart={openvpn} --config {LinuxDir}/{ConfigName} --cd {LinuxDir}
            Restart=always
            RestartSec=2

            [Install]
            WantedBy=multi-user.target
            """;
        var stage = Stage(new Dictionary<string, string>
        {
            [ConfigName] = config,
            [PasswordFileName] = settings.ManagementPassword + "\n",
            ["unit"] = unit
        });
        try
        {
            var script = $"""
                set -e
                mkdir -p {Sh(LinuxDir)}
                chmod 700 {Sh(LinuxDir)}
                install -m 600 -o root -g root {Sh(Path.Combine(stage, ConfigName))} {Sh($"{LinuxDir}/{ConfigName}")}
                install -m 600 -o root -g root {Sh(Path.Combine(stage, PasswordFileName))} {Sh($"{LinuxDir}/{PasswordFileName}")}
                install -m 644 -o root -g root {Sh(Path.Combine(stage, "unit"))} {Sh(LinuxUnitPath)}
                systemctl daemon-reload
                systemctl enable {LinuxUnit}
                systemctl restart {LinuxUnit}
                """;
            Console.WriteLine("instalando o serviço da VPN (pede a senha de administrador):");
            return await SudoAsync(script);
        }
        finally
        {
            Directory.Delete(stage, true);
        }
    }

    /// <summary>
    /// Windows: tarefa agendada do SYSTEM ao ligar o computador, que roda o motor e o sobe de novo quando ele sai
    /// (desligar = o motor sai e volta parado esperando). Pasta só para SYSTEM e Administradores (o perfil tem a chave).
    /// </summary>
    private static async Task<bool> InstallWindowsAsync(string openvpn, string profile, VpnSettings settings)
    {
        var dir = WindowsDir;
        Directory.CreateDirectory(dir);
        var (aclCode, aclOut) = await Shell.RunAsync("icacls", [dir, "/inheritance:r", "/grant:r", "*S-1-5-18:(OI)(CI)F", "*S-1-5-32-544:(OI)(CI)F"]);
        if (aclCode != 0)
        {
            Console.WriteLine($"não consegui proteger a pasta {dir}: {aclOut}");
            return false;
        }
        var config = Path.Combine(dir, ConfigName);
        await File.WriteAllTextAsync(config, EngineConfig(profile, settings.ManagementPort, Path.Combine(dir, PasswordFileName), null, null));
        await File.WriteAllTextAsync(Path.Combine(dir, PasswordFileName), settings.ManagementPassword + "\n");
        var run = Path.Combine(dir, "run.ps1");
        await File.WriteAllTextAsync(run, $$"""
            # PRMake (prmake-agent vpn setup): mantém o motor da VPN rodando, parado até o PRMake conectar.
            while ($true) {
              & '{{openvpn.Replace("'", "''")}}' --config '{{config.Replace("'", "''")}}' --cd '{{dir.Replace("'", "''")}}' --log-append '{{Path.Combine(dir, "prmake-vpn.log").Replace("'", "''")}}'
              Start-Sleep -Seconds 3
            }
            """);
        await Shell.RunAsync("schtasks", ["/End", "/TN", WindowsTask]);
        var action = $"powershell.exe -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File \"{run}\"";
        var (code, output) = await Shell.RunAsync("schtasks", ["/Create", "/F", "/TN", WindowsTask, "/SC", "ONSTART", "/RU", "SYSTEM", "/RL", "HIGHEST", "/TR", action]);
        if (code != 0)
        {
            Console.WriteLine($"não consegui criar a tarefa '{WindowsTask}': {output}");
            return false;
        }
        (code, output) = await Shell.RunAsync("schtasks", ["/Run", "/TN", WindowsTask]);
        if (code != 0) Console.WriteLine($"a tarefa foi criada mas não começou: {output}");
        return code == 0;
    }

    // ── status / connect / remove ────────────────────────────────────────────────────────────────

    private static async Task<int> StatusAsync()
    {
        var settings = VpnSettings.Load();
        var outside = await VpnDetector.DetectAsync(CancellationToken.None);
        if (settings is not { IsComplete: true })
        {
            Console.WriteLine("VPN do PRMake: não preparada nesta máquina (prmake-agent vpn setup)");
        }
        else
        {
            var status = await new VpnEngine(settings, _ => { }).ProbeAsync(CancellationToken.None);
            Console.WriteLine($"VPN do PRMake ({settings.Profile}): {Label(status.State)}" +
                              (status.ConnectedSince is { } s ? $" desde {s.ToLocalTime():dd/MM HH:mm}" : "") +
                              (status.Message is { } m ? $" — {m}" : ""));
        }
        Console.WriteLine(outside is null ? "VPN ligada por fora: nenhuma" : $"VPN ligada por fora: {outside.Name}");
        return 0;
    }

    private static async Task<int> ConnectAsync(string? code)
    {
        var settings = RequireSettings();
        if (await VpnDetector.DetectAsync(CancellationToken.None) is { } outside)
        {
            Console.WriteLine($"A VPN já está conectada pelo {outside.Name}.");
            return 0;
        }
        code ??= Ask("código do autenticador: ");
        Console.WriteLine("conectando…");
        var r = await new VpnEngine(settings, _ => { }).ConnectAsync(code?.Replace(" ", ""), CancellationToken.None);
        Console.WriteLine(r.State == VpnStates.Connected ? "VPN conectada." : $"{Label(r.State)}: {r.Message}");
        return r.State == VpnStates.Connected ? 0 : 1;
    }

    private static async Task<int> RemoveAsync()
    {
        var settings = VpnSettings.Load();
        if (settings is not null)
            await new VpnEngine(settings, _ => { }).DisconnectAsync(CancellationToken.None);
        bool ok;
        if (Paths.IsMac)
            ok = await SudoAsync($"""
                launchctl bootout system/{MacLabel} 2>/dev/null || true
                rm -f {Sh(MacPlist)}
                rm -rf {Sh(MacDir)}
                """);
        else if (OperatingSystem.IsLinux())
            ok = await SudoAsync($"""
                systemctl disable --now {LinuxUnit} 2>/dev/null || true
                rm -f {Sh(LinuxUnitPath)}
                systemctl daemon-reload
                rm -rf {Sh(LinuxDir)}
                """);
        else
        {
            if (!await IsWindowsAdminAsync())
                throw new InvalidOperationException("abra o PowerShell como administrador e rode de novo: prmake-agent vpn remove");
            await Shell.RunAsync("schtasks", ["/End", "/TN", WindowsTask]);
            var (code, _) = await Shell.RunAsync("schtasks", ["/Delete", "/F", "/TN", WindowsTask]);
            try { Directory.Delete(WindowsDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            ok = code == 0;
        }
        File.Delete(VpnSettings.FilePath);
        Console.WriteLine(ok ? "VPN do PRMake removida desta máquina (a senha guardada também)." : "removi a senha guardada; o serviço pode ter ficado — veja a mensagem acima.");
        return ok ? 0 : 1;
    }

    // ── apoio ────────────────────────────────────────────────────────────────────────────────────

    public static string? FindOpenVpn()
    {
        var candidates = Paths.IsMac
            ? new[] { "/opt/homebrew/sbin/openvpn", "/opt/homebrew/opt/openvpn/sbin/openvpn", "/usr/local/sbin/openvpn", "/usr/local/opt/openvpn/sbin/openvpn" }
            : Paths.IsWindows
                ? new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OpenVPN", "bin", "openvpn.exe") }
                : new[] { "/usr/sbin/openvpn", "/usr/local/sbin/openvpn" };
        return candidates.FirstOrDefault(File.Exists) ?? Shell.Which("openvpn");
    }

    private static string InstallHint() => Paths.IsMac
        ? "Falta o motor do OpenVPN nesta máquina. Instale com: brew install openvpn (Homebrew: https://brew.sh) e rode de novo: prmake-agent vpn setup"
        : Paths.IsWindows
            ? "Falta o motor do OpenVPN nesta máquina. Instale com: winget install OpenVPNTechnologies.OpenVPN (ou https://openvpn.net/community-downloads/) e rode de novo: prmake-agent vpn setup"
            : "Falta o motor do OpenVPN nesta máquina. Instale com: sudo apt install openvpn openvpn-systemd-resolved (Debian/Ubuntu) ou sudo dnf install openvpn (Fedora) e rode de novo: prmake-agent vpn setup";

    private static async Task<string?> OpenVpnVersionAsync(string openvpn)
    {
        var (_, output) = await Shell.RunAsync(openvpn, ["--version"], timeout: TimeSpan.FromSeconds(10));
        return Regex.Match(output, @"OpenVPN (\d+\.\d+(\.\d+)?)") is { Success: true } m ? m.Groups[1].Value : null;
    }

    private static string EngineLogPath() =>
        Paths.IsMac ? "/Library/Logs/prmake-vpn.log" : Paths.IsWindows ? Path.Combine(WindowsDir, "prmake-vpn.log") : $"journalctl -u {LinuxUnit}";

    /// <summary>A porta padrão se estiver livre; senão uma livre qualquer.</summary>
    private static int FreePort()
    {
        foreach (var port in new[] { VpnSettings.DefaultManagementPort, 0 })
        {
            try
            {
                var l = new TcpListener(IPAddress.Loopback, port);
                l.Start();
                var chosen = ((IPEndPoint)l.LocalEndpoint).Port;
                l.Stop();
                return chosen;
            }
            catch (SocketException)
            {
                // ocupada
            }
        }
        return VpnSettings.DefaultManagementPort;
    }

    private static VpnSettings RequireSettings() =>
        VpnSettings.Load() is { IsComplete: true } s ? s : throw new InvalidOperationException("VPN não preparada nesta máquina — rode: prmake-agent vpn setup");

    /// <summary>Pasta temporária só do usuário com os arquivos (apagada logo depois de instalar).</summary>
    private static string Stage(Dictionary<string, string> files)
    {
        var dir = Directory.CreateTempSubdirectory("prmake-vpn-").FullName;
        if (!Paths.IsWindows)
            File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        foreach (var (name, content) in files)
            File.WriteAllText(Path.Combine(dir, name), content.Replace("\r\n", "\n"));
        return dir;
    }

    /// <summary>Roda o script com sudo no terminal da pessoa (a senha é pedida pelo próprio sudo).</summary>
    private static async Task<bool> SudoAsync(string script)
    {
        var psi = new ProcessStartInfo("sudo") { UseShellExecute = false };
        foreach (var a in new[] { "/bin/sh", "-c", script.Replace("\r\n", "\n") }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("não consegui rodar o sudo");
        await p.WaitForExitAsync();
        return p.ExitCode == 0;
    }

    private static async Task<bool> IsWindowsAdminAsync() => (await Shell.RunAsync("net", ["session"])).Code == 0;

    private static string Ask(string prompt)
    {
        Console.Write(prompt);
        return Console.ReadLine()?.Trim() ?? string.Empty;
    }

    private static string AskSecret(string prompt)
    {
        Console.Write(prompt);
        if (Console.IsInputRedirected) return Console.ReadLine() ?? string.Empty;
        var sb = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; continue; }
            if (!char.IsControl(key.KeyChar)) sb.Append(key.KeyChar);
        }
        Console.WriteLine();
        return sb.ToString();
    }

    private static string Label(string state) => state switch
    {
        VpnStates.Connected => "conectada",
        VpnStates.Connecting => "conectando",
        VpnStates.NeedsCode => "pedindo o código",
        VpnStates.Error => "erro",
        _ => "desconectada"
    };

    private static string Sh(string value) => "'" + value.Replace("'", "'\\''") + "'";
    private static string Xml(string value) => System.Security.SecurityElement.Escape(value) ?? value;
}
