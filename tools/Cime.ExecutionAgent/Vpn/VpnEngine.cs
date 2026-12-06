using System.Net.Sockets;
using System.Text;

namespace Cime.ExecutionAgent;

/// <summary>O que o motor da VPN está fazendo agora (leitura da interface de gerenciamento).</summary>
public sealed record VpnEngineStatus(bool Reachable, string State, DateTimeOffset? ConnectedSince, string? Message)
{
    public static VpnEngineStatus Unreachable(string message) => new(false, VpnStates.Disconnected, null, message);
}

/// <summary>Resultado de conectar/desligar.</summary>
public sealed record VpnEngineResult(string State, string? Message, DateTimeOffset? ConnectedSince = null);

/// <summary>
/// 0121: o motor da VPN do PRMake — OpenVPN 2.6 rodando como serviço do sistema (preparado por <c>prmake-agent vpn
/// setup</c>) com a interface de gerenciamento em 127.0.0.1 (senha) e <c>management-hold</c>: parado até o executor
/// liberar. Cada operação abre uma conexão curta (o OpenVPN repete, para quem conecta, o aviso pendente: <c>&gt;HOLD</c>
/// ou <c>&gt;PASSWORD:Need</c>), então o terminal pode olhar ao mesmo tempo que o executor.
/// <list type="bullet">
/// <item>Conectar: <c>hold release</c> (+ <c>hold off</c>, para quedas de rede não pararem no hold) e responder ao pedido
/// de senha. Com <c>static-challenge</c>: <c>SCRV1:&lt;senha base64&gt;:&lt;código base64&gt;</c> (ou senha+código colados,
/// quando o perfil pede); desafio dinâmico <c>CRV1</c> e <c>CR_TEXT</c> também.</item>
/// <item>Desligar: <c>signal SIGTERM</c> — o serviço do sistema sobe o motor de novo, parado no hold.</item>
/// <item>Senha/código recusados: com <c>auth-retry interact</c> o motor pede de novo e espera (estado "pede o código").</item>
/// </list>
/// Nunca escreve senha nem código no log.
/// </summary>
public sealed class VpnEngine(VpnSettings settings, Action<string>? log = null) : IVpnEngine
{
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(75);
    private static readonly TimeSpan IoTimeout = TimeSpan.FromSeconds(5);

    private readonly Action<string> _log = log ?? Log.Info;
    /// <summary>Último desafio dinâmico (CRV1) recebido — a próxima resposta vai nele.</summary>
    private Challenge? _dynamic;

    private sealed record Challenge(string StateId, string Username, string Text, bool Echo);

    /// <summary>Estado agora (sem mudar nada).</summary>
    public async Task<VpnEngineStatus> ProbeAsync(CancellationToken ct)
    {
        await using var session = await OpenAsync(ct);
        if (session is null)
            return VpnEngineStatus.Unreachable("O serviço da VPN do PRMake não respondeu nesta máquina.");
        var line = await session.CommandAsync("state", ct);
        return Status(session.Pending, line, session.LastFailure);
    }

    /// <summary>Conecta com o código do autenticador e espera conectar (ou recusar) até <see cref="ConnectTimeout"/>.</summary>
    public async Task<VpnEngineResult> ConnectAsync(string? code, CancellationToken ct, TimeSpan? timeout = null)
    {
        await using var session = await OpenAsync(ct);
        if (session is null)
            return new VpnEngineResult(VpnStates.Error, "O serviço da VPN do PRMake não respondeu nesta máquina. Abra o PRMake neste computador, clique no ícone da VPN e em Preparar de novo.");

        var current = Status(session.Pending, await session.CommandAsync("state", ct), session.LastFailure);
        if (current.State == VpnStates.Connected)
            return new VpnEngineResult(VpnStates.Connected, null, current.ConnectedSince);

        await session.SendAsync("state on", ct);
        var answered = false;
        if (session.Pending is { Kind: PendingKind.Hold })
        {
            await session.SendAsync("hold release", ct);
            await session.SendAsync("hold off", ct);
        }
        else if (session.Pending is { Kind: PendingKind.Password } pending)
        {
            if (!await AnswerAsync(session, pending, code, ct))
                return NeedsCode(null);
            answered = true;
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout ?? ConnectTimeout);
        try
        {
            while (true)
            {
                var evt = await session.NextEventAsync(limit.Token);
                if (evt is null)
                    return new VpnEngineResult(VpnStates.Error, "O serviço da VPN fechou a conexão no meio. Tente de novo.");
                switch (evt)
                {
                    case { Kind: PendingKind.Password } p:
                        if (answered || code is null)
                            return NeedsCode(session.LastFailure ?? "O servidor da VPN recusou a senha ou o código. Confira e mande um código novo.");
                        if (!await AnswerAsync(session, p, code, ct))
                            return NeedsCode(null);
                        answered = true;
                        break;
                    case { Kind: PendingKind.Text } t when code is not null:
                        // CR_TEXT (desafio do servidor depois da senha): responde com o código.
                        await session.SendAsync($"cr-response {B64(code)}", ct);
                        answered = true;
                        _log($"VPN: desafio do servidor respondido ({t.Text})");
                        break;
                    case { Kind: PendingKind.State, State: "CONNECTED" } s:
                        _log("VPN conectada pelo PRMake");
                        return new VpnEngineResult(VpnStates.Connected, null, s.At);
                    case { Kind: PendingKind.State, State: "EXITING" }:
                        return new VpnEngineResult(VpnStates.Error, session.LastFailure ?? "O motor da VPN parou ao conectar. Veja o log da VPN do PRMake.");
                    case { Kind: PendingKind.Fatal } f:
                        return new VpnEngineResult(VpnStates.Error, f.Text);
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new VpnEngineResult(VpnStates.Error, "A VPN não conectou em 75 s. Confira a internet desta máquina e tente de novo.");
        }
    }

    /// <summary>Desliga (o serviço do sistema sobe o motor de novo, parado esperando).</summary>
    public async Task<VpnEngineResult> DisconnectAsync(CancellationToken ct)
    {
        await using var session = await OpenAsync(ct);
        if (session is null)
            return new VpnEngineResult(VpnStates.Disconnected, null);
        await session.CommandAsync("state", ct);
        if (session.Pending is { Kind: PendingKind.Hold })
            return new VpnEngineResult(VpnStates.Disconnected, null);
        await session.CommandAsync("hold on", ct);
        await session.CommandAsync("signal SIGTERM", ct);
        _log("VPN desligada pelo PRMake");
        return new VpnEngineResult(VpnStates.Disconnected, null);
    }

    // ── Pedido de senha ──────────────────────────────────────────────────────────────────────────

    private async Task<bool> AnswerAsync(ManagementSession session, Pending pending, string? code, CancellationToken ct)
    {
        var user = settings.Username ?? string.Empty;
        var password = settings.Password ?? string.Empty;
        string secret;
        if (pending.StaticChallenge is { } flags)
        {
            if (string.IsNullOrEmpty(code)) return false;
            // bit 2 = formato concatenado; senão SCRV1 com base64.
            secret = (flags & 2) != 0 ? password + code : $"SCRV1:{B64(password)}:{B64(code)}";
        }
        else if (_dynamic is { } challenge)
        {
            if (string.IsNullOrEmpty(code)) return false;
            user = challenge.Username;
            secret = $"CRV1::{challenge.StateId}::{code}";
            _dynamic = null;
        }
        else
        {
            secret = password;
        }
        await session.SendAsync($"username \"Auth\" {Quote(user)}", ct);
        await session.SendAsync($"password \"Auth\" {Quote(secret)}", ct);
        return true;
    }

    private VpnEngineResult NeedsCode(string? message) =>
        new(VpnStates.NeedsCode, message ?? "A VPN está pedindo o código do autenticador.");

    private VpnEngineStatus Status(Pending? pending, string? stateLine, string? failure)
    {
        if (pending is { Kind: PendingKind.Hold })
            return new VpnEngineStatus(true, VpnStates.Disconnected, null, null);
        if (pending is { Kind: PendingKind.Password or PendingKind.Text })
            return new VpnEngineStatus(true, VpnStates.NeedsCode, null, failure ?? "A VPN está pedindo o código do autenticador.");
        if (ParseState(stateLine) is { } s)
        {
            return s.State switch
            {
                "CONNECTED" => new VpnEngineStatus(true, VpnStates.Connected, s.At, null),
                "EXITING" => new VpnEngineStatus(true, VpnStates.Disconnected, null, null),
                _ => new VpnEngineStatus(true, VpnStates.Connecting, null, null)
            };
        }
        return new VpnEngineStatus(true, VpnStates.Disconnected, null, null);
    }

    // ── Protocolo ────────────────────────────────────────────────────────────────────────────────

    public enum PendingKind { Hold, Password, Text, State, Fatal }

    /// <summary>Aviso do motor: hold, pedido de senha (<see cref="StaticChallenge"/> = flags do static-challenge), CR_TEXT, mudança de estado.</summary>
    public sealed record Pending(PendingKind Kind, int? StaticChallenge = null, string? Text = null, string? State = null, DateTimeOffset? At = null);

    /// <summary>Uma linha da interface → aviso (null = resposta de comando ou informação).</summary>
    public Pending? Parse(string line, Action<string>? failure = null)
    {
        if (line.StartsWith(">HOLD:", StringComparison.Ordinal))
            return new Pending(PendingKind.Hold);
        if (line.StartsWith(">PASSWORD:Need 'Auth'", StringComparison.Ordinal))
        {
            var sc = line.IndexOf(" SC:", StringComparison.Ordinal);
            if (sc < 0) return new Pending(PendingKind.Password);
            var rest = line[(sc + 4)..];
            var comma = rest.IndexOf(',');
            var flags = int.TryParse(comma < 0 ? rest : rest[..comma], out var f) ? f : 1;
            return new Pending(PendingKind.Password, flags, comma < 0 ? null : rest[(comma + 1)..]);
        }
        if (line.StartsWith(">PASSWORD:Verification Failed", StringComparison.Ordinal))
        {
            var crv1 = line.IndexOf("CRV1:", StringComparison.Ordinal);
            if (crv1 >= 0)
            {
                // CRV1:<flags>:<state_id>:<username_base64>:<texto>
                var body = line[(crv1 + 5)..].TrimEnd(']', '\'', ' ');
                var parts = body.Split(':', 4);
                if (parts.Length == 4)
                {
                    var username = Unb64(parts[2]) ?? settings.Username ?? string.Empty;
                    _dynamic = new Challenge(parts[1], username, parts[3], parts[0].Contains('E'));
                    return null; // o "Need 'Auth'" seguinte pede a resposta
                }
            }
            var reason = ServerReason(line);
            failure?.Invoke(reason);
            return null;
        }
        if (line.StartsWith(">INFOMSG:CR_TEXT:", StringComparison.Ordinal))
        {
            var body = line[">INFOMSG:CR_TEXT:".Length..];
            var colon = body.IndexOf(':');
            return new Pending(PendingKind.Text, Text: colon < 0 ? body : body[(colon + 1)..]);
        }
        if (line.StartsWith(">STATE:", StringComparison.Ordinal))
            return ParseState(line[">STATE:".Length..]);
        if (line.StartsWith(">FATAL:", StringComparison.Ordinal))
            return new Pending(PendingKind.Fatal, Text: "O motor da VPN parou: " + line[">FATAL:".Length..].Trim());
        return null;
    }

    /// <summary><c>1733339999,CONNECTED,SUCCESS,10.0.0.2,...</c> → estado e a hora.</summary>
    public static Pending? ParseState(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        var parts = line.Split(',');
        if (parts.Length < 2 || !long.TryParse(parts[0], out var unix) || parts[1].Length == 0 || !parts[1].All(c => char.IsAsciiLetterUpper(c) || c == '_'))
            return null;
        return new Pending(PendingKind.State, State: parts[1], At: DateTimeOffset.FromUnixTimeSeconds(unix));
    }

    private static string ServerReason(string line)
    {
        // >PASSWORD:Verification Failed: 'Auth' ['SESSION: Your session has expired, please reauthenticate']
        var open = line.IndexOf("['", StringComparison.Ordinal);
        var detail = open >= 0 ? line[(open + 2)..].TrimEnd(']', '\'') : null;
        if (detail is not null && detail.Contains("expired", StringComparison.OrdinalIgnoreCase))
            return "A sessão da VPN venceu no servidor — mande um código novo do autenticador.";
        return "O servidor da VPN recusou a senha ou o código. Confira e mande um código novo.";
    }

    public static string Quote(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    private static string B64(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));

    private static string? Unb64(string value)
    {
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(value)); }
        catch (FormatException) { return null; }
    }

    private async Task<ManagementSession?> OpenAsync(CancellationToken ct)
    {
        var session = new ManagementSession(this);
        if (await session.OpenAsync(settings.ManagementHost, settings.ManagementPort, settings.ManagementPassword, ct))
            return session;
        await session.DisposeAsync();
        return null;
    }

    /// <summary>Uma conexão com a interface de gerenciamento (uma linha por vez; a senha vem antes, sem quebra de linha).</summary>
    private sealed class ManagementSession(VpnEngine engine) : IAsyncDisposable
    {
        private readonly TcpClient _tcp = new();
        private NetworkStream? _stream;
        private readonly StringBuilder _buffer = new();
        private readonly byte[] _bytes = new byte[4096];
        private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
        private readonly Queue<Pending> _events = new();

        /// <summary>Hold ou pedido de senha que o motor repetiu ao conectar (o que está esperando agora).</summary>
        public Pending? Pending { get; private set; }
        public string? LastFailure { get; private set; }

        public async Task<bool> OpenAsync(string host, int port, string? password, CancellationToken ct)
        {
            try
            {
                using var connect = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connect.CancelAfter(IoTimeout);
                await _tcp.ConnectAsync(host, port, connect.Token);
                _stream = _tcp.GetStream();
                // "ENTER PASSWORD:" (sem quebra de linha) quando há senha; depois ">INFO:OpenVPN Management Interface ..."
                var first = await ReadAsync(ct, promptOk: true);
                if (first == "ENTER PASSWORD:")
                {
                    await SendAsync(password ?? string.Empty, ct);
                    var answer = await ReadAsync(ct);
                    if (answer is null || answer.StartsWith("ERROR", StringComparison.Ordinal))
                    {
                        engine._log("VPN: a senha da interface do motor não confere — prepare de novo pelo painel da VPN");
                        return false;
                    }
                }
                return true;
            }
            catch (Exception e) when (e is SocketException or IOException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                return false;
            }
        }

        public async Task SendAsync(string command, CancellationToken ct)
        {
            var bytes = Encoding.UTF8.GetBytes(command + "\n");
            await _stream!.WriteAsync(bytes, ct);
        }

        /// <summary>Manda o comando e devolve a primeira linha de estado (para <c>state</c>), guardando os avisos que chegarem antes.</summary>
        public async Task<string?> CommandAsync(string command, CancellationToken ct)
        {
            await SendAsync(command, ct);
            string? result = null;
            while (await ReadAsync(ct) is { } line)
            {
                if (line == "END" || line.StartsWith("SUCCESS:", StringComparison.Ordinal)) break;
                if (line.StartsWith("ERROR:", StringComparison.Ordinal)) break;
                if (line.StartsWith('>'))
                {
                    Remember(line);
                    continue;
                }
                result ??= line;
            }
            return result;
        }

        /// <summary>Próximo aviso do motor (estado, pedido de senha...); null = conexão fechada.</summary>
        public async Task<Pending?> NextEventAsync(CancellationToken ct)
        {
            if (_events.Count > 0) return _events.Dequeue();
            while (await ReadAsync(ct, idle: true) is { } line)
            {
                if (!line.StartsWith('>')) continue;
                if (engine.Parse(line, f => LastFailure = f) is { } p) return p;
            }
            return null;
        }

        private void Remember(string line)
        {
            if (engine.Parse(line, f => LastFailure = f) is not { } p) return;
            if (p.Kind is PendingKind.Hold or PendingKind.Password or PendingKind.Text) Pending = p;
        }

        /// <summary>Uma linha (sem \r\n). <paramref name="idle"/>: espera o tempo que o chamador quiser (avisos).</summary>
        private async Task<string?> ReadAsync(CancellationToken ct, bool promptOk = false, bool idle = false)
        {
            while (true)
            {
                var text = _buffer.ToString();
                var nl = text.IndexOf('\n');
                if (nl >= 0)
                {
                    _buffer.Remove(0, nl + 1);
                    return text[..nl].TrimEnd('\r');
                }
                if (promptOk && text.StartsWith("ENTER PASSWORD:", StringComparison.Ordinal))
                {
                    _buffer.Remove(0, "ENTER PASSWORD:".Length);
                    return "ENTER PASSWORD:";
                }

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                if (!idle) timeout.CancelAfter(IoTimeout);
                int n;
                try
                {
                    n = await _stream!.ReadAsync(_bytes, timeout.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    return null; // sem resposta: trata como conexão perdida
                }
                catch (IOException)
                {
                    return null;
                }
                if (n == 0) return null;
                var chars = new char[_decoder.GetCharCount(_bytes, 0, n)];
                _decoder.GetChars(_bytes, 0, n, chars, 0);
                _buffer.Append(chars);
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (_stream is not null)
                {
                    using var quit = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    await _stream.WriteAsync("quit\n"u8.ToArray(), quit.Token);
                }
            }
            catch
            {
                // já fechou
            }
            _tcp.Dispose();
        }
    }
}
