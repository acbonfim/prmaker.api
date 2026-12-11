using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Responses;
using solvace.prform.application.UserIntegrations;
using solvace.prform.Execution;
using solvace.prform.Infra.Contexts;

namespace solvace.prform.Mako;

/// <summary>
/// 0123: o que o Mako lê do host — papéis (schema auth) e o uso no PRMake (dados de uso da 0079, agregados por dia em Brasília;
/// sem conteúdo de mensagens). É daqui que o "Aprender com o meu dia" e a aba Rastreamento tiram o que a pessoa fez.
/// Também as integrações pessoais (sem segredo), para o bloco "Seus acessos".
/// </summary>
public sealed class MakoHostContext(DeskProfileService profiles, DefaultContext db, IUserPluginConfigurationApplication integrations) : IMakoHostContext
{
    public async Task<IReadOnlyList<string>?> RolesAsync(Guid userId, CancellationToken ct) => await profiles.RolesAsync(userId, ct);

    public async Task<IReadOnlyList<MakoIntegrationState>?> IntegrationsAsync(Guid userId, CancellationToken ct) =>
        (await integrations.ListAsync(userId, ct))
        .Select(i => new MakoIntegrationState(i.Description, i.Configured, i.Optional, i.Connection?.Account, i.Connection switch
        {
            { Status: "reconnect" } => "a conexão expirou — conecte de novo em Minhas integrações",
            { Access: "restricted" or "sso" or "none" } c => c.AccessMessage ?? $"sem acesso à organização {c.Organization}",
            _ => null
        }))
        .ToList();

    public async Task<string?> UsageMarkdownAsync(Guid userId, DateOnly day, CancellationToken ct)
    {
        var d = (await UsageDaysAsync(userId, day, 1, ct)).FirstOrDefault();
        if (d is null || (d.Screens.Count == 0 && d.Actions.Count == 0)) return null;
        var sb = new StringBuilder();
        sb.AppendLine($"Tempo ativo: ~{d.ActiveMinutes} min.");
        if (d.Screens.Count > 0) sb.AppendLine("Telas (min): " + string.Join(", ", d.Screens.Take(10).Select(s => $"{s.Name} {s.Count}")));
        if (d.Actions.Count > 0) sb.AppendLine("Ações: " + string.Join(", ", d.Actions.Take(15).Select(a => $"{a.Name} ×{a.Count}")));
        if (d.Cards.Count > 0) sb.AppendLine("Cards: " + string.Join(", ", d.Cards.Take(20).Select(c => "#" + c)));
        return sb.ToString();
    }

    /// <summary>Uso dos últimos <paramref name="days"/> dias até <paramref name="last"/> (Brasília), um bloco por dia, mais recente primeiro.</summary>
    public async Task<List<MakoUsageDay>> UsageDaysAsync(Guid userId, DateOnly last, int days, CancellationToken ct)
    {
        var tz = solvace.executionplans.domain.Responses.CardSituation.Brasilia;
        var first = last.AddDays(-(Math.Clamp(days, 1, 30) - 1));
        var from = new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue), tz.GetUtcOffset(first.ToDateTime(TimeOnly.MinValue))).ToUniversalTime();
        var to = new DateTimeOffset(last.AddDays(1).ToDateTime(TimeOnly.MinValue), tz.GetUtcOffset(last.ToDateTime(TimeOnly.MinValue))).ToUniversalTime();
        var events = await db.UsageEvents.AsNoTracking()
            .Where(e => e.UserExternalId == userId && e.At >= from && e.At < to && (e.Kind == "view" || e.Kind == "action" || e.Kind == "track"))
            .Select(e => new { e.At, e.Kind, e.Screen, e.Name, e.Card, e.DurationMs })
            .Take(20_000)
            .ToListAsync(ct);
        return events
            .GroupBy(e => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(e.At, tz).Date))
            .OrderByDescending(g => g.Key)
            .Select(g => new MakoUsageDay
            {
                Day = g.Key.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Screens = g.Where(e => e.Kind == "view" && !string.IsNullOrEmpty(e.Screen))
                    .GroupBy(e => e.Screen!)
                    .Select(s => new MakoUsageCount(s.Key, (int)Math.Round(s.Sum(x => (long)(x.DurationMs ?? 0)) / 60000.0)))
                    .Where(s => s.Count > 0).OrderByDescending(s => s.Count).ToList(),
                Actions = g.Where(e => e.Kind != "view" && !string.IsNullOrEmpty(e.Name))
                    .GroupBy(e => e.Name!)
                    .Select(a => new MakoUsageCount(a.Key, a.Count()))
                    .OrderByDescending(a => a.Count).Take(20).ToList(),
                Cards = g.Where(e => !string.IsNullOrEmpty(e.Card)).Select(e => e.Card!).Distinct().Take(30).ToList(),
                ActiveMinutes = (int)Math.Round(g.Where(e => e.Kind == "view").Sum(x => (long)(x.DurationMs ?? 0)) / 60000.0)
            }).ToList();
    }
}
