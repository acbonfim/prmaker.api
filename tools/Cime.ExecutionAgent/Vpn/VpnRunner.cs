namespace Cime.ExecutionAgent;

/// <summary>O que o laço da VPN usa do PRMake (testes trocam).</summary>
public interface IVpnApi
{
    Task<VpnClaim?> NextVpnAsync(CancellationToken ct);
    Task ReportVpnAsync(VpnReport report, CancellationToken ct);
}

/// <summary>O motor da VPN (testes trocam).</summary>
public interface IVpnEngine
{
    Task<VpnEngineStatus> ProbeAsync(CancellationToken ct);
    Task<VpnEngineResult> ConnectAsync(string? code, CancellationToken ct, TimeSpan? timeout = null);
    Task<VpnEngineResult> DisconnectAsync(CancellationToken ct);
}

/// <summary>
/// 0121: laço da VPN do executor — pega o pedido da tela (conectar com o código / desligar) quando o relay acorda, confere
/// a VPN a cada <see cref="CheckEvery"/> (só local: scutil/interfaces) (motor do PRMake primeiro; desconectado, a VPN ligada por fora) e só avisa o
/// PRMake quando o estado muda ou a cada <see cref="ReportEvery"/>.
/// </summary>
public sealed class VpnRunner(IVpnApi api, Func<VpnSettings?> loadSettings, Func<VpnSettings, IVpnEngine> engineFor,
    Func<CancellationToken, Task<ExternalVpn?>> detect, Func<DateTimeOffset>? now = null)
{
    public static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(5);
    /// <summary>Sem o relay (que acorda na hora), pergunta pelo pedido da tela neste ritmo — a conferência local é mais frequente.</summary>
    public static readonly TimeSpan CommandPollEvery = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan ReportEvery = TimeSpan.FromMinutes(5);
    /// <summary>O motor reinicia em segundos depois de desligar: só diz "não respondeu" se continuar assim.</summary>
    public static readonly TimeSpan UnreachableGrace = TimeSpan.FromSeconds(45);

    public const string NotConfiguredMessage =
        "A VPN ainda não foi preparada nesta máquina. Abra o PRMake no computador do executor, clique no ícone da VPN e em Preparar esta máquina.";

    private readonly Func<DateTimeOffset> _now = now ?? (() => DateTimeOffset.UtcNow);
    private VpnReport? _sent;
    private DateTimeOffset _sentAt = DateTimeOffset.MinValue;
    private DateTimeOffset? _unreachableSince;
    /// <summary>Resultado do último pedido que a conferência sozinha não sabe dizer (recusa, tempo esgotado).</summary>
    private (string State, string Message)? _sticky;
    private (VpnSettings Settings, IVpnEngine Engine)? _engine;

    /// <summary>Uma volta: pedido (quando <paramref name="checkCommands"/>) e conferência. True = fez alguma coisa.</summary>
    public async Task<bool> TickAsync(bool checkCommands, CancellationToken ct)
    {
        var handled = false;
        if (checkCommands && await api.NextVpnAsync(ct) is { } claim)
        {
            await HandleAsync(claim, ct);
            handled = true;
        }
        var current = await CurrentAsync(ct);
        if (!current.SameAs(_sent) || _now() - _sentAt >= ReportEvery)
            await SendAsync(current, ct);
        return handled;
    }

    public async Task HandleAsync(VpnClaim claim, CancellationToken ct)
    {
        var settings = loadSettings();
        if (settings is not { IsComplete: true })
        {
            var outside = await detect(ct);
            await SendAsync(Outside(outside, configured: false, profile: null) with { Message = NotConfiguredMessage, CommandId = claim.Id }, ct);
            return;
        }
        var engine = Engine(settings);
        _sticky = null;

        if (claim.Action == VpnStates.ConnectAction)
        {
            var mine = await engine.ProbeAsync(ct);
            if (mine.State != VpnStates.Connected && await detect(ct) is { } outside)
            {
                await SendAsync(Outside(outside, true, settings.Profile) with
                {
                    Message = $"A VPN já está conectada pelo {outside.Name} — não liguei outra.", CommandId = claim.Id
                }, ct);
                return;
            }
            // Mostra "conectando…" enquanto o motor trabalha (até 75 s).
            await SendAsync(Report(settings, VpnStates.Connecting, null, null) with { CommandId = null }, ct);
            var result = await engine.ConnectAsync(claim.Code, ct);
            if (result.State is VpnStates.Error or VpnStates.NeedsCode && result.Message is { } m)
                _sticky = (result.State, m);
            await SendAsync(Report(settings, result.State, result.Message, result.ConnectedSince) with { CommandId = claim.Id }, ct);
            return;
        }

        var off = await engine.DisconnectAsync(ct);
        _unreachableSince = _now(); // o motor está reiniciando: sem aviso de "não respondeu" agora
        await SendAsync(Report(settings, off.State, off.Message, null) with { CommandId = claim.Id }, ct);
    }

    /// <summary>Estado agora: motor do PRMake; desconectado → VPN ligada por fora.</summary>
    public async Task<VpnReport> CurrentAsync(CancellationToken ct)
    {
        var settings = loadSettings();
        if (settings is not { IsComplete: true })
            return Outside(await detect(ct), configured: false, profile: null);

        var status = await Engine(settings).ProbeAsync(ct);
        string? message = null;
        if (status.Reachable)
        {
            _unreachableSince = null;
        }
        else
        {
            _unreachableSince ??= _now();
            if (_now() - _unreachableSince >= UnreachableGrace) message = status.Message;
        }

        if (status.State is VpnStates.Connected)
        {
            _sticky = null;
            return Report(settings, VpnStates.Connected, null, status.ConnectedSince);
        }
        if (status.State is VpnStates.Connecting)
            return Report(settings, VpnStates.Connecting, null, null);
        if (status.State is VpnStates.NeedsCode)
            return Report(settings, VpnStates.NeedsCode, _sticky?.Message ?? status.Message, null);

        if (await detect(ct) is { } outside)
        {
            _sticky = null;
            return Outside(outside, true, settings.Profile);
        }
        if (_sticky is { State: VpnStates.Error } sticky)
            return Report(settings, VpnStates.Error, sticky.Message, null);
        return Report(settings, VpnStates.Disconnected, message, null);
    }

    private async Task SendAsync(VpnReport report, CancellationToken ct)
    {
        await api.ReportVpnAsync(report, ct);
        _sent = report with { CommandId = null };
        _sentAt = _now();
    }

    private IVpnEngine Engine(VpnSettings settings)
    {
        if (_engine is { } e && SameEngine(e.Settings, settings)) return e.Engine;
        var engine = engineFor(settings);
        _engine = (settings, engine);
        return engine;
    }

    private static bool SameEngine(VpnSettings a, VpnSettings b) =>
        a.ManagementHost == b.ManagementHost && a.ManagementPort == b.ManagementPort && a.ManagementPassword == b.ManagementPassword
        && a.Username == b.Username && a.Password == b.Password;

    private static VpnReport Report(VpnSettings settings, string state, string? message, DateTimeOffset? since) => new()
    {
        Configured = true,
        State = state,
        Via = state == VpnStates.Connected ? VpnStates.ViaPrmake : null,
        Profile = settings.Profile,
        Message = message,
        ConnectedSince = since
    };

    private static VpnReport Outside(ExternalVpn? outside, bool configured, string? profile) => outside is null
        ? new VpnReport { Configured = configured, State = VpnStates.Disconnected, Profile = profile }
        : new VpnReport { Configured = configured, State = VpnStates.Connected, Via = outside.Via, ViaName = outside.Name, Profile = profile };
}
