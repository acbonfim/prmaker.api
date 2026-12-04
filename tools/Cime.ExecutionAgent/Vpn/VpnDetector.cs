using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cime.ExecutionAgent;

/// <summary>VPN ligada fora do PRMake: por onde (<see cref="VpnStates.ViaOpenVpnConnect"/> ou <see cref="VpnStates.ViaSystem"/>) e o nome.</summary>
public sealed record ExternalVpn(string Via, string Name);

/// <summary>
/// 0121: reconhece VPN já conectada por fora do PRMake (regra 5), sem administrador:
/// <list type="bullet">
/// <item>macOS: <c>scutil --nc list</c> — o OpenVPN Connect 3.x (extensão de rede) e as VPNs do sistema aparecem como
/// serviço "(Connected)"; e o estado que o OpenVPN Connect grava (<c>service_state.json</c>), para versões sem a extensão.
/// As <c>utun</c> do macOS não servem: o sistema mantém várias ligadas o tempo todo (iCloud, Continuidade).</item>
/// <item>Windows e Linux: interfaces de rede ativas com endereço — adaptadores do OpenVPN/TAP/Wintun/WireGuard, conexões
/// PPP (VPN nativa do Windows: IKEv2/SSTP/L2TP) e <c>tun*/tap*/wg*/ppp*</c> no Linux.</item>
/// </list>
/// Só é consultado com o motor do PRMake desconectado (a interface dele, então, já caiu).
/// </summary>
public static partial class VpnDetector
{
    public static async Task<ExternalVpn?> DetectAsync(CancellationToken ct)
    {
        // Teste local (e2e) numa máquina com VPN de verdade ligada: PRMAKE_VPN_DETECT=none ignora a VPN de fora.
        if (Environment.GetEnvironmentVariable("PRMAKE_VPN_DETECT") == "none") return null;
        if (Paths.IsMac)
        {
            var (code, output) = await Shell.RunAsync("/usr/sbin/scutil", ["--nc", "list"], timeout: TimeSpan.FromSeconds(10), ct: ct);
            if (code == 0 && ParseScutil(output) is { } service) return service;
            return OpenVpnConnectState(Path.Combine(Paths.Home, "Library", "Application Support", "OpenVPN Connect", "service_state.json"));
        }
        if (Paths.IsWindows)
        {
            if (FromInterfaces(Interfaces(), windows: true) is { } adapter) return adapter;
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return OpenVpnConnectState(Path.Combine(appData, "OpenVPN Connect", "service_state.json"));
        }
        return FromInterfaces(Interfaces(), windows: false);
    }

    /// <summary>Linhas como <c>* (Connected)   UUID VPN (org.openvpn.client.app) "nome" [VPN:...]</c>.</summary>
    public static ExternalVpn? ParseScutil(string output)
    {
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.Contains("(Connected)", StringComparison.Ordinal)) continue;
            var name = ScutilName().Match(line) is { Success: true } m ? m.Groups[1].Value : "VPN do sistema";
            var openVpn = line.Contains("org.openvpn", StringComparison.OrdinalIgnoreCase);
            return new ExternalVpn(openVpn ? VpnStates.ViaOpenVpnConnect : VpnStates.ViaSystem, openVpn ? "OpenVPN Connect" : name);
        }
        return null;
    }

    /// <summary>Estado gravado pelo OpenVPN Connect (<c>last_connection_state</c>).</summary>
    public static ExternalVpn? OpenVpnConnectState(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var state = doc.RootElement.TryGetProperty("last_connection_state", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
            return string.Equals(state, "Connected", StringComparison.OrdinalIgnoreCase)
                ? new ExternalVpn(VpnStates.ViaOpenVpnConnect, "OpenVPN Connect")
                : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Interface de rede vista pelo detector (testável sem rede).</summary>
    public sealed record NetInterface(string Name, string Description, bool Up, bool HasAddress, bool Ppp);

    public static ExternalVpn? FromInterfaces(IEnumerable<NetInterface> interfaces, bool windows)
    {
        foreach (var i in interfaces)
        {
            if (!i.Up || !i.HasAddress) continue;
            if (windows)
            {
                if (i.Description.Contains("OpenVPN Connect", StringComparison.OrdinalIgnoreCase))
                    return new ExternalVpn(VpnStates.ViaOpenVpnConnect, "OpenVPN Connect");
                if (i.Ppp || WindowsVpnAdapter().IsMatch(i.Description))
                    return new ExternalVpn(VpnStates.ViaSystem, i.Name);
            }
            else if (LinuxVpnInterface().IsMatch(i.Name))
            {
                return new ExternalVpn(VpnStates.ViaSystem, i.Name);
            }
        }
        return null;
    }

    private static IEnumerable<NetInterface> Interfaces()
    {
        NetworkInterface[] all;
        try { all = NetworkInterface.GetAllNetworkInterfaces(); }
        catch (NetworkInformationException) { yield break; }
        foreach (var n in all)
        {
            bool hasAddress;
            try
            {
                hasAddress = n.GetIPProperties().UnicastAddresses.Any(a =>
                    a.Address.AddressFamily == AddressFamily.InterNetwork && !a.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal));
            }
            catch (NetworkInformationException)
            {
                hasAddress = false;
            }
            yield return new NetInterface(n.Name, n.Description, n.OperationalStatus == OperationalStatus.Up, hasAddress,
                n.NetworkInterfaceType == NetworkInterfaceType.Ppp);
        }
    }

    [GeneratedRegex("\"([^\"]+)\"")]
    private static partial Regex ScutilName();

    [GeneratedRegex("OpenVPN|TAP-Windows|Wintun|WireGuard|Data Channel Offload|VPN", RegexOptions.IgnoreCase)]
    private static partial Regex WindowsVpnAdapter();

    [GeneratedRegex("^(tun|tap|wg|ppp|vpn)[0-9a-z_-]*$", RegexOptions.IgnoreCase)]
    private static partial Regex LinuxVpnInterface();
}
