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

        var profiles = Profiles();
        Profile? profile;
        if (profileArg is not null)
            profile = File.Exists(profileArg) ? ProfileFrom(profileArg) : throw new InvalidOperationException($"perfil não encontrado: {profileArg}");
        else if (profiles.Count <= 1)
            profile = profiles.FirstOrDefault();
        else
        {
            Console.WriteLine("perfis do OpenVPN Connect:");
            for (var i = 0; i < profiles.Count; i++) Console.WriteLine($"  {i + 1}. {profiles[i].Name}");
            var answer = Ask("qual (número): ");
            profile = int.TryParse(answer, out var n) && n >= 1 && n <= profiles.Count ? profiles[n - 1] : null;
        }
        if (profile is null)
        {
            Console.WriteLine(OperatingSystem.IsLinux()
                ? "Informe o perfil: prmake-agent vpn setup --profile /caminho/perfil.ovpn (o mesmo arquivo usado no openvpn3 ou baixado do portal da VPN)."
                : "Não achei perfil no OpenVPN Connect desta máquina. Importe o perfil nele (ou informe: --profile /caminho/perfil.ovpn).");
            return 2;
        }
        Console.WriteLine($"perfil: {profile.Name} ({profile.Path})");

        string? username = null, password = null;
        if (profile.NeedsPassword)
        {
            var previous = VpnSettings.Load();
            username = userArg ?? profile.Username ?? Ask("usuário da VPN: ");
            password = passwordFromStdin ? Console.In.ReadLine() : AskSecret($"senha da VPN de {username} (fica só nesta máquina; Enter = manter a atual): ");
            if (string.IsNullOrEmpty(password) && previous?.Username == username) password = previous?.Password;
        }

        var result = await PrepareAsync(new SetupRequest(profile.Path, username, password), Elevation.Terminal, Console.WriteLine, CancellationToken.None);
        if (!result.Ok)
        {
            Console.WriteLine(result.Error);
            return 1;
        }
        Console.WriteLine("""

            Pronto. Conecte pelo ícone da VPN na barra do PRMake (de qualquer lugar, com o código do autenticador)
            ou aqui: prmake-agent vpn connect
            O OpenVPN Connect pode continuar instalado: o PRMake não liga uma VPN por cima de outra já conectada.
            """);
        return 0;
    }

    // ── preparo (terminal e tela) ────────────────────────────────────────────────────────────────

    /// <summary>Como pedir administrador: no terminal (sudo) ou pela janela do sistema (macOS, polkit, UAC) — a tela usa esta.</summary>
    public enum Elevation { Terminal, Window }

    public sealed record SetupRequest(string ProfilePath, string? Username, string? Password);

    public sealed record SetupResult(bool Ok, string? Error);

    /// <summary>Perfil disponível nesta máquina (<see cref="Id"/> = nome do arquivo).</summary>
    public sealed record Profile(string Id, string Path, string Name, string? Username, bool NeedsPassword);

    /// <summary>Perfis do OpenVPN Connect desta máquina — o mais recente primeiro, iguais uma vez só.</summary>
    public static List<Profile> Profiles(string? dir = null)
    {
        dir ??= Paths.IsMac ? Path.Combine(Paths.Home, "Library", "Application Support", "OpenVPN Connect", "profiles")
            : Paths.IsWindows ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenVPN Connect", "profiles")
            : null;
        if (dir is null || !Directory.Exists(dir)) return [];
        return Directory.GetFiles(dir, "*.ovpn")
            .Select(f => new FileInfo(f))
            .OrderBy(f => f.Name.Equals("bundled.ovpn", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(f => f.LastWriteTimeUtc)
            .GroupBy(f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f.FullName))))
            .Select(g => ProfileFrom(g.First().FullName))
            // O OpenVPN Connect guarda o perfil importado e uma cópia "bundled" quase igual: o mesmo nome conta uma vez.
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();
    }

    private static Profile ProfileFrom(string path)
    {
        var meta = ProfileMeta.Parse(File.ReadAllText(path));
        return new Profile(Path.GetFileName(path), path, meta.Name ?? Path.GetFileNameWithoutExtension(path), meta.Username, meta.NeedsPassword);
    }

    /// <summary>
    /// Prepara a máquina: instala o motor se faltar (brew / winget / apt), monta a configuração a partir do perfil, instala o
    /// serviço do sistema pedindo administrador UMA vez (<paramref name="how"/>), guarda a senha da VPN só aqui e confere
    /// que o serviço responde. <paramref name="step"/> recebe o andamento em texto para a pessoa (nunca senha).
    /// </summary>
    public static async Task<SetupResult> PrepareAsync(SetupRequest request, Elevation how, Action<string> step, CancellationToken ct)
    {
        var profileText = await File.ReadAllTextAsync(request.ProfilePath, ct);
        var meta = ProfileMeta.Parse(profileText);
        var previous = VpnSettings.Load();
        var password = string.IsNullOrEmpty(request.Password) && previous?.Username == request.Username ? previous?.Password : request.Password;
        if (meta.NeedsPassword && (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrEmpty(password)))
            return new SetupResult(false, "Informe o usuário e a senha da VPN.");

        var openvpn = FindOpenVpn();
        if (openvpn is null)
        {
            step("Instalando o programa da VPN (OpenVPN) — pode levar alguns minutos…");
            var installError = await InstallEngineAsync(how, ct);
            openvpn = FindOpenVpn();
            if (openvpn is null) return new SetupResult(false, installError ?? InstallHint());
        }
        var version = await OpenVpnVersionAsync(openvpn);
        step($"Programa da VPN: OpenVPN {version ?? "(versão desconhecida)"}");

        var settings = new VpnSettings
        {
            Profile = meta.Name ?? Path.GetFileNameWithoutExtension(request.ProfilePath),
            ProfileSource = request.ProfilePath,
            Username = meta.NeedsPassword ? request.Username!.Trim() : null,
            Password = meta.NeedsPassword ? password : null,
            NeedsPassword = meta.NeedsPassword,
            ManagementPort = FreePort(previous?.ManagementPort),
            ManagementPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant(),
            InstalledAt = DateTimeOffset.UtcNow
        };

        var (stage, script) = StageInstall(openvpn, profileText, settings);
        try
        {
            step(how == Elevation.Window
                ? "Confirme a senha de administrador do computador na janela que abriu…"
                : "Instalando o serviço da VPN (pede a senha de administrador do computador):");
            var (ok, detail) = await RunElevatedAsync(script, how, ct);
            if (!ok)
                return new SetupResult(false, detail ?? "A instalação do serviço da VPN não terminou (senha de administrador cancelada ou recusada).");
        }
        finally
        {
            try { Directory.Delete(stage, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        settings.Save();

        step("Esperando o serviço da VPN responder…");
        var engine = new VpnEngine(settings, _ => { });
        for (var i = 0; i < 25; i++)
        {
            if ((await engine.ProbeAsync(ct)).Reachable) return new SetupResult(true, null);
            await Task.Delay(1000, ct);
        }
        return new SetupResult(false, $"O serviço da VPN foi instalado mas não respondeu. Veja o log: {EngineLogPath()}");
    }

    /// <summary>Motor que falta: macOS pelo Homebrew (sem administrador), Windows pelo winget (o instalador pede), Linux apt/dnf.</summary>
    private static async Task<string?> InstallEngineAsync(Elevation how, CancellationToken ct)
    {
        var timeout = TimeSpan.FromMinutes(20);
        if (Paths.IsMac)
        {
            var brew = new[] { "/opt/homebrew/bin/brew", "/usr/local/bin/brew" }.FirstOrDefault(File.Exists) ?? Shell.Which("brew");
            if (brew is null)
                return "Este Mac não tem o Homebrew, que instala o programa da VPN. Instale o Homebrew (https://brew.sh) e tente de novo.";
            var (code, output) = await Shell.RunAsync(brew, ["install", "openvpn"], timeout: timeout, ct: ct,
                env: new Dictionary<string, string> { ["HOMEBREW_NO_AUTO_UPDATE"] = "1", ["NONINTERACTIVE"] = "1", ["HOMEBREW_NO_ENV_HINTS"] = "1" });
            return code == 0 ? null : $"O Homebrew não conseguiu instalar o OpenVPN: {Last(output)}";
        }
        if (Paths.IsWindows)
        {
            var winget = Shell.Which("winget");
            if (winget is null)
                return "Este Windows não tem o winget. Instale o OpenVPN (https://openvpn.net/community-downloads/) e tente de novo.";
            var (code, output) = await Shell.RunAsync(winget, ["install", "-e", "--id", "OpenVPNTechnologies.OpenVPN", "--silent",
                "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"], timeout: timeout, ct: ct);
            return code == 0 ? null : $"O winget não conseguiu instalar o OpenVPN: {Last(output)}";
        }
        var script = Path.Combine(Directory.CreateTempSubdirectory("prmake-vpn-pkg-").FullName, "install.sh");
        await File.WriteAllTextAsync(script, """
            #!/bin/sh
            if command -v apt-get >/dev/null 2>&1; then
              DEBIAN_FRONTEND=noninteractive apt-get install -y openvpn && (apt-get install -y openvpn-systemd-resolved || true)
            elif command -v dnf >/dev/null 2>&1; then dnf install -y openvpn
            elif command -v pacman >/dev/null 2>&1; then pacman -S --noconfirm openvpn
            else exit 3; fi
            """, ct);
        try
        {
            var (ok, detail) = await RunElevatedAsync(script, how, ct);
            return ok ? null : detail ?? "Não consegui instalar o OpenVPN (apt/dnf/pacman).";
        }
        finally
        {
            File.Delete(script);
        }
    }

    private static string Last(string output) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim() is { Length: > 0 } l ? (l.Length > 300 ? l[..300] : l) : "sem detalhe";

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
            sb.Append($"up {ScriptCommand(dnsUp)}\n");
            sb.Append($"down {ScriptCommand(dnsDown ?? dnsUp)}\n");
            sb.Append("down-pre\n");
        }
        return sb.ToString();
    }

    /// <summary>
    /// <c>up</c>/<c>down</c> são uma linha de comando (o OpenVPN separa nos espaços depois de tirar as aspas do arquivo):
    /// caminho com espaço ("/Library/Application Support/…") vai entre aspas simples dentro das duplas, senão o motor
    /// recusa a configuração e nem começa.
    /// </summary>
    private static string ScriptCommand(string path)
    {
        path = path.Replace('\\', '/');
        return path.Any(char.IsWhiteSpace) ? $"\"'{path}'\"" : $"\"{path}\"";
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

    /// <summary>
    /// Arquivos do serviço numa pasta temporária só do usuário + o script que o administrador roda (copia para a pasta
    /// protegida do sistema e liga o serviço). A pasta é apagada logo depois (tem a chave do perfil e as senhas).
    /// </summary>
    public static (string Stage, string Script) StageInstall(string openvpn, string profile, VpnSettings settings)
    {
        var stage = Directory.CreateTempSubdirectory("prmake-vpn-").FullName;
        if (!Paths.IsWindows)
            File.SetUnixFileMode(stage, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        void Put(string name, string content) => File.WriteAllText(Path.Combine(stage, name), Paths.IsWindows ? content : content.Replace("\r\n", "\n"));
        string In(string name) => Path.Combine(stage, name);
        Put(PasswordFileName, settings.ManagementPassword + "\n");

        if (Paths.IsMac)
        {
            Put(ConfigName, EngineConfig(profile, settings.ManagementPort, $"{MacDir}/{PasswordFileName}", $"{MacDir}/dns.sh", null));
            Put("dns.sh", MacDnsScript + "\n");
            Put("daemon.plist", $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
                <plist version="1.0"><dict>
                  <key>Label</key><string>{MacLabel}</string>
                  <key>ProgramArguments</key><array>
                    <string>{Xml(openvpn)}</string><string>--config</string><string>{Xml($"{MacDir}/{ConfigName}")}</string>
                    <string>--cd</string><string>{Xml(MacDir)}</string>
                    <string>--log-append</string><string>/Library/Logs/prmake-vpn.log</string>
                  </array>
                  <key>StandardErrorPath</key><string>/Library/Logs/prmake-vpn.log</string>
                  <key>StandardOutPath</key><string>/Library/Logs/prmake-vpn.log</string>
                  <key>RunAtLoad</key><true/>
                  <key>KeepAlive</key><true/>
                  <key>ThrottleInterval</key><integer>3</integer>
                </dict></plist>
                """);
            Put("install.sh", $"""
                #!/bin/sh
                set -e
                mkdir -p {Sh(MacDir)}
                chmod 700 {Sh(MacDir)}
                install -m 600 -o root -g wheel {Sh(In(ConfigName))} {Sh($"{MacDir}/{ConfigName}")}
                install -m 600 -o root -g wheel {Sh(In(PasswordFileName))} {Sh($"{MacDir}/{PasswordFileName}")}
                install -m 755 -o root -g wheel {Sh(In("dns.sh"))} {Sh($"{MacDir}/dns.sh")}
                launchctl bootout system/{MacLabel} 2>/dev/null || true
                install -m 644 -o root -g wheel {Sh(In("daemon.plist"))} {Sh(MacPlist)}
                launchctl bootstrap system {Sh(MacPlist)}
                """);
            return (stage, In("install.sh"));
        }

        if (!Paths.IsWindows)
        {
            var dns = new[] { "/etc/openvpn/update-systemd-resolved", "/etc/openvpn/scripts/update-systemd-resolved", "/etc/openvpn/update-resolv-conf" }
                .FirstOrDefault(File.Exists);
            Put(ConfigName, EngineConfig(profile, settings.ManagementPort, $"{LinuxDir}/{PasswordFileName}", dns, null));
            Put("unit", $"""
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
                """);
            Put("install.sh", $"""
                #!/bin/sh
                set -e
                mkdir -p {Sh(LinuxDir)}
                chmod 700 {Sh(LinuxDir)}
                install -m 600 -o root -g root {Sh(In(ConfigName))} {Sh($"{LinuxDir}/{ConfigName}")}
                install -m 600 -o root -g root {Sh(In(PasswordFileName))} {Sh($"{LinuxDir}/{PasswordFileName}")}
                install -m 644 -o root -g root {Sh(In("unit"))} {Sh(LinuxUnitPath)}
                systemctl daemon-reload
                systemctl enable {LinuxUnit}
                systemctl restart {LinuxUnit}
                """);
            return (stage, In("install.sh"));
        }

        // Windows: tarefa do SYSTEM ao ligar o computador que roda o motor e o sobe de novo quando ele sai (desligar = o
        // motor sai e volta parado esperando). Pasta só para SYSTEM e Administradores (o perfil tem a chave).
        var dir = WindowsDir;
        var config = Path.Combine(dir, ConfigName);
        Put(ConfigName, EngineConfig(profile, settings.ManagementPort, Path.Combine(dir, PasswordFileName), null, null));
        Put("run.ps1", $$"""
            # PRMake (vpn setup): mantém o motor da VPN rodando, parado até o PRMake conectar.
            while ($true) {
              & {{Ps(openvpn)}} --config {{Ps(config)}} --cd {{Ps(dir)}} --log-append {{Ps(Path.Combine(dir, "prmake-vpn.log"))}}
              Start-Sleep -Seconds 3
            }
            """);
        var action = $"powershell.exe -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File \"{Path.Combine(dir, "run.ps1")}\"";
        Put("install.ps1", $$"""
            $ErrorActionPreference = 'Stop'
            $dir = {{Ps(dir)}}
            New-Item -ItemType Directory -Force -Path $dir | Out-Null
            & icacls $dir /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' | Out-Null
            if ($LASTEXITCODE -ne 0) { exit 2 }
            foreach ($f in {{Ps(ConfigName)}}, {{Ps(PasswordFileName)}}, 'run.ps1') { Copy-Item -Force (Join-Path {{Ps(stage)}} $f) $dir }
            & schtasks /End /TN {{Ps(WindowsTask)}} 2>$null | Out-Null
            & schtasks /Create /F /TN {{Ps(WindowsTask)}} /SC ONSTART /RU SYSTEM /RL HIGHEST /TR {{Ps(action)}} | Out-Null
            if ($LASTEXITCODE -ne 0) { exit 3 }
            & schtasks /Run /TN {{Ps(WindowsTask)}} | Out-Null
            exit $LASTEXITCODE
            """);
        return (stage, In("install.ps1"));
    }

    /// <summary>
    /// Roda o script como administrador. Terminal: sudo (macOS/Linux). Janela: a do sistema — macOS "do shell script ...
    /// with administrator privileges", Linux pkexec (polkit). Windows nos dois casos: o aviso do UAC (PowerShell elevado).
    /// </summary>
    public static async Task<(bool Ok, string? Detail)> RunElevatedAsync(string script, Elevation how, CancellationToken ct)
    {
        if (Paths.IsWindows)
        {
            var command = "$p = Start-Process -FilePath powershell.exe -Verb RunAs -Wait -PassThru -WindowStyle Hidden " +
                          $"-ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-File',{Ps("\"" + script + "\"")}; exit $p.ExitCode";
            var (code, output) = await Shell.RunAsync("powershell.exe", ["-NoProfile", "-Command", command], timeout: TimeSpan.FromMinutes(10), ct: ct);
            return (code == 0, code == 0 ? null : output.Contains("canceled", StringComparison.OrdinalIgnoreCase) || output.Contains("cancelad", StringComparison.OrdinalIgnoreCase)
                ? "A permissão de administrador foi cancelada." : null);
        }
        if (how == Elevation.Terminal)
        {
            var psi = new ProcessStartInfo("sudo") { UseShellExecute = false };
            psi.ArgumentList.Add("/bin/sh");
            psi.ArgumentList.Add(script);
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("não consegui rodar o sudo");
            await p.WaitForExitAsync(ct);
            return (p.ExitCode == 0, null);
        }
        if (Paths.IsMac)
        {
            var apple = $"do shell script \"/bin/sh \" & quoted form of \"{script.Replace("\\", "\\\\").Replace("\"", "\\\"")}\" " +
                        "with prompt \"O PRMake vai instalar o serviço da VPN neste Mac.\" with administrator privileges";
            var (code, output) = await Shell.RunAsync("/usr/bin/osascript", ["-e", apple], timeout: TimeSpan.FromMinutes(10), ct: ct);
            return (code == 0, code == 0 ? null : output.Contains("-128") ? "A senha de administrador foi cancelada." : null);
        }
        var (c, o) = await Shell.RunAsync("pkexec", ["/bin/sh", script], timeout: TimeSpan.FromMinutes(10), ct: ct);
        return (c == 0, c == 0 ? null : c == 126 ? "A senha de administrador foi cancelada." : null);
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
        var dir = Directory.CreateTempSubdirectory("prmake-vpn-rm-").FullName;
        var script = Path.Combine(dir, Paths.IsWindows ? "remove.ps1" : "remove.sh");
        await File.WriteAllTextAsync(script, Paths.IsMac ? $"""
                launchctl bootout system/{MacLabel} 2>/dev/null || true
                rm -f {Sh(MacPlist)}
                rm -rf {Sh(MacDir)}
                """
            : Paths.IsWindows ? $"""
                & schtasks /End /TN {Ps(WindowsTask)} 2>$null | Out-Null
                & schtasks /Delete /F /TN {Ps(WindowsTask)} | Out-Null
                Remove-Item -Recurse -Force {Ps(WindowsDir)} -ErrorAction SilentlyContinue
                exit 0
                """
            : $"""
                systemctl disable --now {LinuxUnit} 2>/dev/null || true
                rm -f {Sh(LinuxUnitPath)}
                systemctl daemon-reload
                rm -rf {Sh(LinuxDir)}
                """);
        bool ok;
        try { (ok, _) = await RunElevatedAsync(script, Elevation.Terminal, CancellationToken.None); }
        finally { Directory.Delete(dir, true); }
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
        ? "Falta o motor do OpenVPN nesta máquina. Instale com: brew install openvpn (Homebrew: https://brew.sh) e clique de novo em Preparar esta máquina, no painel da VPN do PRMake."
        : Paths.IsWindows
            ? "Falta o motor do OpenVPN nesta máquina. Instale com: winget install OpenVPNTechnologies.OpenVPN (ou https://openvpn.net/community-downloads/) e clique de novo em Preparar esta máquina, no painel da VPN do PRMake."
            : "Falta o motor do OpenVPN nesta máquina. Instale com: sudo apt install openvpn openvpn-systemd-resolved (Debian/Ubuntu) ou sudo dnf install openvpn (Fedora) e clique de novo em Preparar esta máquina, no painel da VPN do PRMake.";

    private static async Task<string?> OpenVpnVersionAsync(string openvpn)
    {
        var (_, output) = await Shell.RunAsync(openvpn, ["--version"], timeout: TimeSpan.FromSeconds(10));
        return Regex.Match(output, @"OpenVPN (\d+\.\d+(\.\d+)?)") is { Success: true } m ? m.Groups[1].Value : null;
    }

    private static string EngineLogPath() =>
        Paths.IsMac ? "/Library/Logs/prmake-vpn.log" : Paths.IsWindows ? Path.Combine(WindowsDir, "prmake-vpn.log") : $"journalctl -u {LinuxUnit}";

    /// <summary>A porta já usada pelo serviço (preparar de novo), a padrão se estiver livre, senão uma livre qualquer.</summary>
    private static int FreePort(int? previous = null)
    {
        if (previous is > 0) return previous.Value;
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
    private static string Ps(string value) => "'" + value.Replace("'", "''") + "'";
    private static string Xml(string value) => System.Security.SecurityElement.Escape(value) ?? value;
}
