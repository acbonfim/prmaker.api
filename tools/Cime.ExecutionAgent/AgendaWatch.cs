using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Cime.ExecutionAgent;

/// <summary>
/// 0126: agenda ao vivo do Mako — sem IA. A cada 5 min (com o Calendário ligado em Mako → Conectores), lê a agenda dos próximos 7
/// dias pelo script da skill (<c>agenda.sh 7</c>, sem pedir permissão: <c>AGENDA_NOWAIT=1</c>) e manda ao PRMake só quando mudou
/// (ou a cada 30 min, para o servidor saber que segue em dia). O servidor compara com a foto anterior e avisa no feed: reunião
/// nova, cancelada, mudou de horário — e 1 h antes de cada uma.
/// </summary>
public sealed class AgendaWatch(PrmakeClient client)
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Resend = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan ErrorResend = TimeSpan.FromHours(6);

    private string? _lastHash;
    private DateTimeOffset _lastSent = DateTimeOffset.MinValue;
    private string? _lastError;
    private DateTimeOffset _lastErrorAt = DateTimeOffset.MinValue;
    private DateTimeOffset _skillChecked = DateTimeOffset.MinValue;

    public async Task TickAsync(CancellationToken ct)
    {
        if (!Paths.IsMac && !Paths.IsWindows) return;
        MakoMachineConfig config;
        try { config = await client.MakoConfigAsync(ct); }
        catch (PrmakeException e) when (e.Status == System.Net.HttpStatusCode.NotFound) { return; } // API sem a 0126
        if (!config.Calendar)
        {
            _lastHash = null;
            return;
        }
        var script = Path.Combine(Paths.ClaudeHome, "skills", "mako", "scripts", "agenda.sh");
        if ((!File.Exists(script) || DateTimeOffset.UtcNow - _skillChecked > TimeSpan.FromHours(6)) && !ct.IsCancellationRequested)
        {
            _skillChecked = DateTimeOffset.UtcNow;
            await SystemSkill.EnsureAsync("mako", ct);
        }
        if (!File.Exists(script) || Shell.Bash() is not { } bash) return;
        var (code, output) = await Shell.RunAsync(bash, [script, "7"], timeout: TimeSpan.FromSeconds(150), ct: ct,
            env: new Dictionary<string, string> { ["AGENDA_NOWAIT"] = "1" });
        var json = ExtractJson(output);
        var now = DateTimeOffset.UtcNow;
        if (json is null)
        {
            await SendErrorAsync("unavailable", code == -2 ? "A leitura da agenda passou do tempo nesta máquina." : "Não consegui ler a agenda nesta máquina.", now, ct);
            return;
        }
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            var error = doc.RootElement.TryGetProperty("error", out var e) ? e.GetString() ?? "unavailable" : "unavailable";
            var message = doc.RootElement.TryGetProperty("message", out var m) ? m.GetString() : null;
            await SendErrorAsync(error, message, now, ct);
            return;
        }
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        if (hash == _lastHash && now - _lastSent < Resend) return;
        var events = doc.RootElement.EnumerateArray().Select(x => x.Clone()).ToList();
        await client.MakoAgendaAsync(new MakoAgendaSync { Host = Environment.MachineName, Events = events }, ct);
        _lastHash = hash;
        _lastSent = now;
        _lastError = null;
    }

    private async Task SendErrorAsync(string error, string? message, DateTimeOffset now, CancellationToken ct)
    {
        if (error == _lastError && now - _lastErrorAt < ErrorResend) return;
        await client.MakoAgendaAsync(new MakoAgendaSync { Host = Environment.MachineName, Error = error, Message = message }, ct);
        _lastError = error;
        _lastErrorAt = now;
        _lastHash = null;
    }

    /// <summary>O JSON da saída do script (ignora avisos antes dele).</summary>
    public static string? ExtractJson(string output)
    {
        var text = output ?? string.Empty;
        var i = text.IndexOfAny(['[', '{']);
        if (i < 0) return null;
        var candidate = text[i..].Trim();
        try
        {
            using var _ = JsonDocument.Parse(candidate);
            return candidate;
        }
        catch (JsonException)
        {
            // stderr misturado depois do JSON: tenta a primeira linha que é JSON.
            foreach (var line in text.Split('\n'))
            {
                var l = line.Trim();
                if (l.Length == 0 || (l[0] != '[' && l[0] != '{')) continue;
                try { using var __ = JsonDocument.Parse(l); return l; }
                catch (JsonException) { }
            }
            return null;
        }
    }
}
