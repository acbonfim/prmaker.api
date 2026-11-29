using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;

namespace solvace.executionplans.application;

/// <summary>0111: sem executor de quem pediu que possa gerar agora — a tela oferece configurar uma chave ou ligar o executor.</summary>
public class AiExecutorUnavailableException(string message) : Exception(message)
{
    public const string Code = "AI_EXECUTOR_UNAVAILABLE";
}

/// <summary>0111: executores da pessoa para as ações de IA da tela.</summary>
public sealed record AiExecutorAvailability(bool HasExecutor, bool Online, string? WorkerName, string? Reason);

/// <summary>0111: estado de uma geração pelo executor (o status é o do pedido).</summary>
public sealed record AiGenerationState(Guid Id, string Key, Guid RequestId, string Status, string? Result, string? Error, string? WaitReason,
    string? WorkerName, string? Model, long? InputTokens, long? OutputTokens, decimal? CostUsd)
{
    public bool IsFinished => !ExecutionRequestStatus.IsActive(Status);
}

/// <summary>
/// 0111: ações de IA da tela pelo executor — o Claude Code da máquina de quem pediu gera o texto (descrição do PR, Root Cause,
/// resumos, assistente…) sem chave de API. Pista das perguntas da Base (alguém espera na tela), só executor ≥
/// <see cref="AiGenerateAgentVersion"/>, sempre na máquina de quem pediu (card 78723): o pedido é do dono = quem pediu e só os
/// executores dele o pegam. O texto volta no fim do pedido (<c>resultText</c>), sem MCP nem ferramentas.
/// </summary>
public partial class ExecutionQueueApplication
{
    /// <summary>"Fase" gravada no pedido (modelo e esforço vêm de AiExecutorModel/AiExecutorEffort).</summary>
    public const string AiGeneratePhase = "ai-generate";
    /// <summary>Executor que conhece o pedido: prompt pela entrada padrão, sem ferramentas, texto final no fim do pedido.</summary>
    public const string AiGenerateAgentVersion = "1.13.0";

    public static bool SupportsAiGenerate(ExecutionWorker worker) => !IsOlder(worker.AgentVersion, AiGenerateAgentVersion);

    public async Task<AiExecutorAvailability> GetAiExecutorAvailabilityAsync(Guid userId, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var workers = (await _queue.GetWorkersByOwnerAsync(userId, cancellationToken)).Where(w => !w.IsRevoked).ToList();
        if (workers.Count == 0)
            return new AiExecutorAvailability(false, false, null,
                "Você ainda não tem o executor do PRMake numa máquina — instale em \"Meus executores\" ou configure uma chave de IA em Minhas integrações.");
        var ready = workers.Where(w => w.IsOnline(now) && w.Status == ExecutionWorkerStatus.Active)
            .OrderByDescending(w => SupportsAiGenerate(w)).ThenByDescending(w => w.LastSeenAt).FirstOrDefault();
        if (ready is not null)
            return new AiExecutorAvailability(true, true, ready.Name, null);
        return new AiExecutorAvailability(true, false, workers[0].Name, workers.Count == 1
            ? $"O executor de {workers[0].Name} está {(workers[0].IsOnline(now) ? "pausado" : "offline")} — ligue a máquina/retome o executor ou configure uma chave de IA em Minhas integrações."
            : "Nenhum dos seus executores está online e ativo — ligue uma máquina ou configure uma chave de IA em Minhas integrações.");
    }

    public async Task<AiGenerationState> RequestAiGenerationAsync(ExecutionActor requester, string prompt, string? action, CancellationToken cancellationToken)
    {
        if (requester.UserId is not { } owner || owner == Guid.Empty)
            throw new ExecutionForbiddenException("Usuário não identificado.");
        var availability = await GetAiExecutorAvailabilityAsync(owner, cancellationToken);
        if (!availability.Online)
            throw new AiExecutorUnavailableException(availability.Reason ?? "Sem executor online.");
        _queue.ClearTracking();

        var now = DateTimeOffset.UtcNow;
        var generation = new AiGeneration(owner, requester.Name, action, prompt, now);
        // Card 78723: o dono do pedido é quem pediu — só os executores dele pegam (nunca a máquina de outra pessoa).
        var request = new ExecutionRequest(generation.Key, ExecutionRequestKind.AiGenerate, ExecutionRequestSource.Ai, owner, requester.Name,
            owner, requester.Name, null, null, null, Note(action), false, now);
        generation.AttachRequest(request.Id);
        _queue.AddAiGeneration(generation);
        var saved = await AddRequestAsync(request, cancellationToken) ?? request;
        return State(generation, saved);
    }

    public async Task<AiGenerationState> GetAiGenerationAsync(Guid generationId, Guid userId, CancellationToken cancellationToken)
    {
        // A tela espera na mesma requisição: cada consulta relê do banco (o fim chega por outra instância).
        _queue.ClearTracking();
        var generation = await _queue.GetAiGenerationAsync(generationId, cancellationToken);
        if (generation is null || generation.OwnerUserId != userId)
            throw new ExecutionPlanNotFoundException("Geração não encontrada.");
        var request = await RequireRequestAsync(generation.RequestId, cancellationToken);
        return State(generation, request);
    }

    public async Task CancelAiGenerationAsync(Guid generationId, ExecutionActor actor, string reason, CancellationToken cancellationToken)
    {
        _queue.ClearTracking();
        var generation = await _queue.GetAiGenerationAsync(generationId, cancellationToken);
        if (generation is null || actor.UserId is null || generation.OwnerUserId != actor.UserId)
            return;
        var r = await RequireRequestAsync(generation.RequestId, cancellationToken);
        if (!r.IsActive) return;
        var now = DateTimeOffset.UtcNow;
        try
        {
            r = await MutateRequestAsync(r.Id, x => x.Cancel(actor.Name, reason, now), cancellationToken);
            await NotifyAsync(r, cancellationToken);
            await AfterAiGenerateAsync(r, null, cancellationToken);
        }
        catch (ExecutionPlanConcurrencyException)
        {
            // terminou ao mesmo tempo: fica o que o executor gravou
            _queue.ClearTracking();
        }
    }

    /// <summary>Texto da ação de IA (prompt montado pela tela) — vai pela entrada padrão do Claude no executor.</summary>
    private async Task<string> AiGeneratePromptAsync(ExecutionRequest r, CancellationToken cancellationToken)
    {
        var generation = await _queue.GetAiGenerationByRequestAsync(r.Id, cancellationToken)
                         ?? throw new ExecutionPlanNotFoundException("A geração deste pedido não existe mais.");
        return generation.Prompt ?? throw new ExecutionPlanNotFoundException("A geração deste pedido já terminou.");
    }

    /// <summary>O pedido terminou: guarda o texto (só do executor que o pegou e com o pedido concluído) e solta o prompt.</summary>
    private async Task AfterAiGenerateAsync(ExecutionRequest r, string? resultText, CancellationToken cancellationToken)
    {
        try
        {
            if (await _queue.GetAiGenerationByRequestAsync(r.Id, cancellationToken) is not { } generation || generation.FinishedAt is not null)
                return;
            generation.Finish(r.Status == ExecutionRequestStatus.Done ? resultText : null, DateTimeOffset.UtcNow);
            await _queue.SaveChangesAsync(cancellationToken);
        }
        catch (ExecutionPlanConcurrencyException)
        {
            _queue.ClearTracking();
        }
    }

    private static string? Note(string? action) => string.IsNullOrWhiteSpace(action) ? "Ação de IA da tela" : $"Ação de IA da tela: {action.Trim()}";

    private static AiGenerationState State(AiGeneration g, ExecutionRequest r)
    {
        // Concluído sem texto = o Claude terminou sem responder (falha para a tela); concluído e o texto ainda sendo gravado
        // (o fim do pedido e o texto são duas gravações) = ainda rodando para quem espera.
        var status = r.Status == ExecutionRequestStatus.Done && !g.HasResult
            ? g.FinishedAt is null ? ExecutionRequestStatus.Running : ExecutionRequestStatus.Failed
            : r.Status;
        string? error = status switch
        {
            ExecutionRequestStatus.Failed when r.Status == ExecutionRequestStatus.Done => "O Claude Code terminou sem devolver o texto. Tente de novo.",
            ExecutionRequestStatus.Failed => r.LastError ?? "O executor não conseguiu gerar o texto.",
            ExecutionRequestStatus.Expired => "Nenhuma máquina pegou o pedido a tempo.",
            ExecutionRequestStatus.Cancelled => r.FinishedReason ?? "Pedido cancelado.",
            _ => null
        };
        return new AiGenerationState(g.Id, g.Key, r.Id, status, g.Result, error, r.WaitReason, r.WorkerName, r.Model, r.InputTokens, r.OutputTokens, r.CostUsd);
    }
}
