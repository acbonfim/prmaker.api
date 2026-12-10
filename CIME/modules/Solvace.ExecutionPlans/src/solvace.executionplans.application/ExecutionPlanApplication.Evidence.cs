using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.RealTime;
using solvace.executionplans.domain.Responses;

namespace solvace.executionplans.application;

/// <summary>
/// 0076: evidências do card no DevOps (arquivos anexados, imagens coladas na descrição e na discussion) importadas para
/// os arquivos do plano — o "tratamento" guarda tudo e a análise só conclui depois de abrir cada evidência legível.
/// </summary>
public partial class ExecutionPlanApplication
{
    private static readonly TimeZoneInfo EvidenceZone = CardSituation.Brasilia;

    public async Task<CardEvidenceResponse> ImportEvidenceAsync(Guid planId, ExecutionActor actor, CancellationToken cancellationToken)
    {
        var plan = await LoadAsync(planId, cancellationToken);
        var card = plan.CardNumber;
        if (_evidence is null)
            throw new DomainException("Leitura das evidências do DevOps indisponível nesta instalação.");

        IReadOnlyList<CardEvidence> evidences;
        try
        {
            evidences = await _evidence.ListAsync(card, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException and not DomainException)
        {
            var error = $"Não deu para ler o card no DevOps: {e.Message}";
            await MutateAsync(planId, p => p.RecordEvidenceCheck(error, DateTimeOffset.UtcNow), cancellationToken, actor);
            var failed = await ListEvidenceAsync(card, cancellationToken);
            failed.Error = error;
            return failed;
        }

        var stored = (await _repository.GetCardArtifactsAsync(card, cancellationToken))
            .Where(a => a.ExternalKey is not null)
            .ToDictionary(a => a.ExternalKey!, StringComparer.OrdinalIgnoreCase);
        var nextNumber = stored.Count + 1;
        var problems = new Dictionary<string, (string Status, string Error)>();
        var importedIds = new HashSet<Guid>();

        foreach (var evidence in evidences)
        {
            var key = $"devops:{evidence.Key}";
            if (stored.ContainsKey(key))
                continue;
            // 0128: maior que o limite (pelo tamanho que o DevOps informa ou no download) = fica só no DevOps: o PRMake
            // registra a evidência (número, origem, tamanho) sem o conteúdo, e o leitor de evidências a transforma em texto.
            CardEvidenceFile? file = null;
            if (evidence.Size is not > ExecutionArtifact.MaxFileBytes)
            {
                try
                {
                    file = await _evidence.DownloadAsync(evidence, ExecutionArtifact.MaxFileBytes, cancellationToken);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    problems[evidence.Key] = ("error", e.Message);
                    continue;
                }
                if (file is { TooLarge: false, Data.Length: 0 })
                {
                    problems[evidence.Key] = ("error", "arquivo vazio");
                    continue;
                }
            }

            var name = EvidenceName(nextNumber, evidence);
            ExecutionArtifact? saved = null;
            try
            {
                await MutateAsync(planId, async p =>
                {
                    var now = DateTimeOffset.UtcNow;
                    var artifact = new ExecutionArtifact(p.Id, name, null, actor.Name, now,
                        await _repository.GetMaxArtifactNumberAsync(p.CardNumber, cancellationToken) + 1);
                    artifact.SetExternalKey(key);
                    var others = file is { TooLarge: false } ? await _repository.GetArtifactsSizeAsync(p.Id, null, cancellationToken) : 0;
                    if (file is { TooLarge: false } && others + file.Data.LongLength <= ExecutionArtifact.MaxPlanBytes)
                        artifact.SetContent(file.Data, ContentTypeFor(name, file.ContentType), null, EvidenceDescription(evidence), now, true);
                    else
                        artifact.MarkRemote(file is { TooLarge: false } ? file.Data.LongLength : file?.Size ?? evidence.Size,
                            ContentTypeFor(name, file?.ContentType ?? ""), RemoteDescription(evidence), now);
                    _repository.AddArtifact(artifact);
                    p.Touch(now, fromExecutor: actor.IsExecutor);
                    saved = artifact;
                }, cancellationToken, actor);
            }
            catch (DomainException e)
            {
                problems[evidence.Key] = ("error", e.Message);
                continue;
            }
            stored[key] = saved!;
            nextNumber++;
            importedIds.Add(saved!.Id);
        }

        var after = await MutateAsync(planId, p => p.RecordEvidenceCheck(null, DateTimeOffset.UtcNow), cancellationToken, actor);
        if (importedIds.Count > 0)
            await NotifyAsync(after, ExecutionPlanRealTimeEvents.Actions.Artifact, null, cancellationToken);

        var response = await ListEvidenceAsync(card, cancellationToken);
        foreach (var item in response.Items.Where(i => i.ArtifactId is { } id && importedIds.Contains(id)))
            item.Status = "imported";
        // Evidências que não entraram ficam na lista com o motivo (a análise diz que não conseguiu ler).
        foreach (var e in evidences.Where(e => problems.ContainsKey(e.Key)))
            response.Items.Add(new CardEvidenceItem
            {
                Name = e.FileName, Source = e.Source, SourceDetail = e.SourceDetail, At = e.At, Size = e.Size,
                Status = problems[e.Key].Status, Error = problems[e.Key].Error,
                Readable = EvidenceFormats.IsReadable(e.FileName, null)
            });
        return response;
    }

    /// <summary>Evidências já guardadas no card (sem ir ao DevOps) e o estado da importação no plano atual.</summary>
    public async Task<CardEvidenceResponse> ListEvidenceAsync(string cardNumber, CancellationToken cancellationToken)
    {
        var card = cardNumber.Trim();
        var response = new CardEvidenceResponse { CardNumber = card };
        if (await _repository.GetCurrentPlanIdAsync(card, cancellationToken) is { } planId)
        {
            var plan = await LoadAsync(planId, cancellationToken);
            response.CheckedAt = plan.EvidenceCheckedAt;
            response.Error = plan.EvidenceError;
            response.SkipReason = plan.EvidenceSkipReason;
            // Correção: a importação foi feita na análise (o plano pai) — vale para o card.
            if (plan.EvidenceCheckedAt is null && plan.ParentPlanId is { } parentId
                && await _repository.GetPlanWithStepsAsync(parentId, cancellationToken) is { } parent)
            {
                response.CheckedAt = parent.EvidenceCheckedAt;
                response.Error ??= parent.EvidenceError;
                response.SkipReason ??= parent.EvidenceSkipReason;
            }
        }
        var artifacts = await _repository.GetCardArtifactsAsync(card, cancellationToken);
        // 0128: leitura mais recente de cada evidência (texto do leitor de evidências).
        var readings = artifacts.Where(a => a.ReadingOfId is not null)
            .GroupBy(a => a.ReadingOfId!.Value)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.UpdatedAt ?? a.CreatedAt).First());
        response.Items = artifacts
            .Where(a => a.ExternalKey is not null)
            .OrderBy(a => a.Number)
            .Select(a =>
            {
                var reading = readings.GetValueOrDefault(a.Id);
                return new CardEvidenceItem
                {
                    Number = a.Number, ArtifactId = a.Id, PlanId = a.PlanId, Name = a.Name, ContentType = a.ContentType,
                    Size = a.RemoteSize ?? a.Size, Source = SourceOf(a.Name), SourceDetail = a.Description, At = a.CreatedAt,
                    Status = a.IsRemote ? "remote" : "stored", Remote = a.IsRemote,
                    Readable = !a.IsRemote && EvidenceFormats.IsReadable(a.Name, a.ContentType),
                    NeedsReading = NeedsReading(a), ReadAt = a.ReadAt,
                    ReadingNumber = reading?.Number, ReadingArtifactId = reading?.Id, ReadingSize = reading?.Size
                };
            })
            .ToList();
        return response;
    }

    public async Task<CardEvidenceResponse> SkipEvidenceAsync(Guid planId, string reason, ExecutionActor actor, CancellationToken cancellationToken)
    {
        var plan = await MutateAsync(planId, p => p.SkipEvidence(reason, actor.Name, DateTimeOffset.UtcNow), cancellationToken, actor);
        await WriteTimelineAsync(plan, $"⚠️ **Análise segue sem as evidências do DevOps** — {plan.EvidenceSkipReason}", actor, cancellationToken);
        return await ListEvidenceAsync(plan.CardNumber, cancellationToken);
    }

    /// <summary>
    /// Portão da análise: sem importação feita (nem motivo do usuário para seguir sem) ou com evidência legível ainda não
    /// aberta pela skill → texto da recusa; null = pode concluir.
    /// </summary>
    public async Task<string?> CheckEvidenceAsync(Guid planId, CancellationToken cancellationToken)
    {
        var plan = await LoadAsync(planId, cancellationToken);
        var evidence = await ListEvidenceAsync(plan.CardNumber, cancellationToken);
        if (evidence.SkipReason is not null)
            return null;
        if (evidence.CheckedAt is null)
            return "0076: as evidências do card no DevOps (anexos, imagens da descrição e da discussion) ainda não foram importadas" +
                   (evidence.Error is null ? "" : $" — último erro: {evidence.Error}") +
                   $". Rode `prmake_evidence(card: \"{plan.CardNumber}\")` (script: `prmake-plan.sh evidencias {plan.CardNumber}`) e abra cada uma. " +
                   "Sem acesso ao DevOps, pergunte ao usuário e, com o ok dele, siga sem: `prmake_evidence(card, skip: \"motivo\")`.";
        var unread = evidence.Items.Where(i => i.Readable && !i.NeedsReading && i.Number is not null && i.ReadAt is null && i.ReadingNumber is null).ToList();
        var awaiting = evidence.Items.Where(i => i.NeedsReading && i.Number is not null && i.ReadingNumber is null).ToList();
        if (unread.Count == 0 && awaiting.Count == 0)
            return null;
        static string List(List<CardEvidenceItem> items) =>
            string.Join(", ", items.Take(10).Select(i => $"#{i.Number} {i.Name}")) + (items.Count > 10 ? $" (e mais {items.Count - 10})" : "");
        var parts = new List<string>();
        if (unread.Count > 0)
            parts.Add($"0076: a análise ainda não abriu {unread.Count} evidência(s) do card: {List(unread)}. Abra cada uma com " +
                      "`prmake_attachment(card, \"#n\")` (imagem volta como imagem; PDF/Office: `prmake-plan.sh attachment` + Read " +
                      "ou `evidence-text.py`) e diga na análise o que cada uma mostrou.");
        if (awaiting.Count > 0)
            parts.Add($"0128: {awaiting.Count} evidência(s) só abrem com o leitor de evidências (vídeo, áudio, compactado ou grande demais, " +
                      $"guardada só no DevOps): {List(awaiting)}. Levante o subagente `leitor-de-evidencias` (um por evidência) — ele baixa " +
                      "o original, extrai tudo e grava a leitura com `prmake_evidence_reading` — e traga na análise o que cada leitura achou.");
        return string.Join(" ", parts);
    }

    /// <summary>0128: vídeo, áudio, compactado ou guardada só no DevOps — a análise precisa da leitura (texto).</summary>
    internal static bool NeedsReading(ExecutionArtifact a) =>
        a.IsRemote || EvidenceFormats.NeedsReader(a.Name, a.ContentType) || !EvidenceFormats.IsReadable(a.Name, a.ContentType);

    /// <summary>
    /// 0128: grava a leitura de uma evidência (texto do leitor de evidências) como arquivo do plano
    /// (<c>&lt;evidência&gt;.leitura.md</c>, ligado à evidência). Reenviar substitui. A evidência passa a contar como aberta.
    /// </summary>
    public async Task<CardEvidenceItem> SaveEvidenceReadingAsync(Guid planId, int number, string text, ExecutionActor actor, CancellationToken cancellationToken)
    {
        var body = (text ?? "").Trim();
        if (body.Length < 40)
            throw new DomainException("Leitura vazia ou curta demais — mande o texto completo do leitor de evidências.");
        var plan = await LoadAsync(planId, cancellationToken);
        var evidence = (await _repository.GetCardArtifactsAsync(plan.CardNumber, cancellationToken))
                           .FirstOrDefault(a => a.Number == number && a.ExternalKey is not null)
                       ?? throw new ExecutionPlanNotFoundException($"Evidência #{number} não encontrada no card {plan.CardNumber} (rode prmake_evidence).");
        var name = ExecutionArtifact.ReadingName(evidence.Name);
        var data = Encoding.UTF8.GetBytes(body + "\n");
        var description = $"Leitura da evidência #{evidence.Number} ({evidence.Name}) pelo leitor de evidências";
        var after = await MutateAsync(planId, async p =>
        {
            var now = DateTimeOffset.UtcNow;
            var existing = (await _repository.GetArtifactsAsync(p.Id, cancellationToken))
                .FirstOrDefault(a => a.ReadingOfId == evidence.Id || a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                var tracked = await _repository.FindArtifactWithContentAsync(p.Id, existing.Id, cancellationToken)
                              ?? throw new ExecutionPlanNotFoundException("Leitura não encontrada.");
                tracked.SetReadingOf(evidence.Id);
                tracked.SetContent(data, "text/markdown; charset=utf-8", null, description, now, false);
            }
            else
            {
                var artifact = new ExecutionArtifact(p.Id, name, ExecutionArtifactKind.Analysis, actor.Name, now,
                    await _repository.GetMaxArtifactNumberAsync(p.CardNumber, cancellationToken) + 1);
                artifact.SetReadingOf(evidence.Id);
                artifact.SetContent(data, "text/markdown; charset=utf-8", null, description, now, true);
                _repository.AddArtifact(artifact);
            }
            p.Touch(now, fromExecutor: actor.IsExecutor);
        }, cancellationToken, actor);
        await _repository.MarkArtifactReadAsync(evidence.Id, DateTimeOffset.UtcNow, cancellationToken);
        await NotifyAsync(after, ExecutionPlanRealTimeEvents.Actions.Artifact, null, cancellationToken);
        return (await ListEvidenceAsync(plan.CardNumber, cancellationToken)).Items.First(i => i.ArtifactId == evidence.Id);
    }

    /// <summary>
    /// 0128: o original de uma evidência em streaming, sem limite — do banco (guardada) ou do DevOps (remota, com a
    /// integração de quem chama). Não guarda nada.
    /// </summary>
    public async Task<(string FileName, CardEvidenceStream Stream)> OpenEvidenceSourceAsync(string cardNumber, int number, CancellationToken cancellationToken)
    {
        var card = cardNumber.Trim();
        var evidence = (await _repository.GetCardArtifactsAsync(card, cancellationToken))
                           .FirstOrDefault(a => a.Number == number && a.ExternalKey is not null)
                       ?? throw new ExecutionPlanNotFoundException($"Evidência #{number} não encontrada no card {card}.");
        var fileName = OriginalFileName(evidence.Name);
        if (!evidence.IsRemote)
        {
            var data = await _repository.GetArtifactContentAsync(evidence.Id, cancellationToken) ?? [];
            return (fileName, new CardEvidenceStream(new MemoryStream(data, writable: false), evidence.ContentType, data.LongLength));
        }
        if (_evidence is null)
            throw new DomainException("Leitura das evidências do DevOps indisponível nesta instalação.");
        var key = evidence.ExternalKey!.StartsWith("devops:", StringComparison.Ordinal) ? evidence.ExternalKey["devops:".Length..] : evidence.ExternalKey;
        CardEvidence? source;
        try
        {
            source = (await _evidence.ListAsync(card, cancellationToken)).FirstOrDefault(e => e.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is not OperationCanceledException and not DomainException)
        {
            throw new DomainException($"Não deu para ler o card no DevOps: {e.Message}");
        }
        if (source is null)
            throw new ExecutionPlanNotFoundException($"A evidência #{number} não está mais no card do DevOps (removida ou editada).");
        try
        {
            return (source.FileName, await _evidence.OpenAsync(source, cancellationToken));
        }
        catch (Exception e) when (e is not OperationCanceledException and not DomainException)
        {
            throw new DomainException($"O DevOps não entregou a evidência #{number}: {e.Message}");
        }
    }

    /// <summary><c>ev03-anexo-video.mp4</c> → <c>anexo-video.mp4</c> (sem o número do PRMake).</summary>
    internal static string OriginalFileName(string evidenceName) => Regex.Replace(evidenceName, "^ev\\d+-", "");

    private static string EvidenceName(int number, CardEvidence e) => $"ev{number:00}-{EvidenceOrigin(e)}-{EvidenceFile(e)}";

    /// <summary>De onde a evidência veio, no nome do arquivo: descricao, &lt;campo&gt;, discussion ou anexo.</summary>
    internal static string EvidenceOrigin(CardEvidence e) => e.Source switch
    {
        "campo" => Slug(e.SourceDetail) is "repro-steps" or "descricao" or "" ? "descricao" : Slug(e.SourceDetail),
        "discussion" => "discussion",
        _ => "anexo"
    };

    internal static string EvidenceFile(CardEvidence e) => e.FileName.Length > 80 ? e.FileName[^80..] : e.FileName;

    private static string SourceOf(string name) =>
        name.Contains("-discussion-", StringComparison.Ordinal) ? "discussion"
        : name.Contains("-anexo-", StringComparison.Ordinal) ? "anexo"
        : "campo";

    internal static string EvidenceDescription(CardEvidence e)
    {
        string When(DateTimeOffset? at) => at is { } d ? TimeZoneInfo.ConvertTime(d, EvidenceZone).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) : "";
        var text = e.Source switch
        {
            "campo" => $"Evidência do DevOps — colada em {e.SourceDetail ?? "um campo do card"}",
            "discussion" => $"Evidência do DevOps — discussion: {e.SourceDetail ?? "comentário"}{(e.At is null ? "" : $" em {When(e.At)}")}",
            _ => $"Evidência do DevOps — anexo do card{(e.At is null ? "" : $" (enviado em {When(e.At)})")}"
        };
        return string.IsNullOrWhiteSpace(e.Comment) ? text : $"{text}: {e.Comment.Trim()}";
    }

    /// <summary>0128: descrição da evidência guardada só no DevOps.</summary>
    internal static string RemoteDescription(CardEvidence e) =>
        $"{EvidenceDescription(e)} — grande demais, fica só no DevOps (o leitor de evidências transforma em texto)";

    internal static string ContentTypeFor(string name, string declared) =>
        Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".pdf" => "application/pdf",
            ".txt" or ".log" or ".sql" or ".ini" or ".config" => "text/plain; charset=utf-8",
            ".csv" => "text/csv; charset=utf-8",
            ".json" or ".har" => "application/json; charset=utf-8",
            ".xml" => "application/xml; charset=utf-8",
            _ => string.IsNullOrWhiteSpace(declared) || declared == "application/octet-stream" ? "application/octet-stream" : declared
        };

    private static string Slug(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var normalized = text.Normalize(System.Text.NormalizationForm.FormD);
        var plain = new string(normalized.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());
        return Regex.Replace(plain.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
    }
}
