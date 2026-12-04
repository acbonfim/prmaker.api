using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cime.ExecutionAgent;

/// <summary>
/// 0121: VPN preparada nesta máquina (<c>prmake-agent vpn setup</c>) — <c>~/.prmake-agent/vpn.json</c>, permissão 600.
/// A senha da VPN fica só aqui: nunca vai para o PRMake nem para o log.
/// </summary>
public sealed class VpnSettings
{
    public const int DefaultManagementPort = 47616;

    /// <summary>Nome do perfil (ex.: <c>alex.carlos@securityaccess.solvacelabs.com</c>).</summary>
    public string? Profile { get; set; }
    /// <summary>Arquivo do perfil que foi copiado (OpenVPN Connect ou o informado).</summary>
    public string? ProfileSource { get; set; }
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string ManagementHost { get; set; } = "127.0.0.1";
    public int ManagementPort { get; set; } = DefaultManagementPort;
    /// <summary>Senha da interface de gerenciamento do motor (só 127.0.0.1).</summary>
    public string? ManagementPassword { get; set; }
    /// <summary>Configuração do motor instalada (pasta protegida do sistema).</summary>
    public string? EngineConfig { get; set; }
    public DateTimeOffset? InstalledAt { get; set; }

    public static string FilePath => Path.Combine(Paths.Root, "vpn.json");

    /// <summary>O perfil pede usuário e senha (<c>auth-user-pass</c>); perfil só com certificado não pede.</summary>
    public bool NeedsPassword { get; set; } = true;

    public bool IsComplete =>
        !string.IsNullOrEmpty(ManagementPassword) && ManagementPort > 0
        && (!NeedsPassword || (!string.IsNullOrEmpty(Username) && !string.IsNullOrEmpty(Password)));

    public static VpnSettings? Load(string? path = null)
    {
        var file = path ?? FilePath;
        if (!File.Exists(file)) return null;
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(file), VpnJson.Default.VpnSettings);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void Save(string? path = null)
    {
        var file = path ?? FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, VpnJson.Default.VpnSettings));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(temp, file, overwrite: true);
    }
}

/// <summary>Pedido da tela que o executor pegou: <c>connect</c> (com o código) ou <c>disconnect</c>.</summary>
public sealed class VpnClaim
{
    public Guid Id { get; set; }
    public string Action { get; set; } = string.Empty;
    public string? Code { get; set; }
}

/// <summary>Estado da VPN nesta máquina (o mesmo contrato de <c>POST VpnExecutor/status</c>).</summary>
public sealed record VpnReport
{
    public bool Configured { get; init; }
    public string State { get; init; } = VpnStates.Disconnected;
    public string? Via { get; init; }
    public string? ViaName { get; init; }
    public string? Profile { get; init; }
    public string? Message { get; init; }
    public DateTimeOffset? ConnectedSince { get; init; }
    public Guid? CommandId { get; init; }

    /// <summary>Mesmo estado para a tela (sem o pedido) — só avisa o PRMake quando muda.</summary>
    public bool SameAs(VpnReport? other) =>
        other is not null && Configured == other.Configured && State == other.State && Via == other.Via && ViaName == other.ViaName
        && Profile == other.Profile && Message == other.Message;
}

/// <summary>Os mesmos valores de <c>WorkerVpnState</c>/<c>WorkerVpnVia</c> no servidor.</summary>
public static class VpnStates
{
    public const string Disconnected = "disconnected";
    public const string Connecting = "connecting";
    public const string NeedsCode = "needs_code";
    public const string Connected = "connected";
    public const string Error = "error";

    public const string ViaPrmake = "prmake";
    public const string ViaOpenVpnConnect = "openvpn-connect";
    public const string ViaSystem = "system";

    public const string ConnectAction = "connect";
    public const string DisconnectAction = "disconnect";
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(VpnSettings))]
[JsonSerializable(typeof(VpnClaim))]
[JsonSerializable(typeof(VpnReport))]
public partial class VpnJson : JsonSerializerContext;
