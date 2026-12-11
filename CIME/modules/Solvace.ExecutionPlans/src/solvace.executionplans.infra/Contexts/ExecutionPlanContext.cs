using Cime.BuildingBlocks.Persistence;
using Microsoft.EntityFrameworkCore;
using solvace.executionplans.domain.Entities;

namespace solvace.executionplans.infra.Contexts;

public class ExecutionPlanContext : DbContext
{
    public ExecutionPlanContext(DbContextOptions<ExecutionPlanContext> options) : base(options)
    {
    }

    public DbSet<ExecutionPlan> Plans { get; set; }
    public DbSet<ExecutionStep> Steps { get; set; }
    public DbSet<ExecutionLog> Logs { get; set; }
    public DbSet<ExecutionArtifact> Artifacts { get; set; }
    public DbSet<ExecutionArtifactContent> ArtifactContents { get; set; }
    public DbSet<ExecutionQuestion> Questions { get; set; }
    public DbSet<ExecutionLink> Links { get; set; }
    public DbSet<ExecutionNote> Notes { get; set; }
    public DbSet<ExecutionRequest> Requests { get; set; }
    public DbSet<ExecutionWorker> Workers { get; set; }
    /// <summary>0132: conexão de máquina nova pelo Permitir.</summary>
    public DbSet<ExecutionPairing> Pairings { get; set; }
    public DbSet<ExecutionUserSettings> UserSettings { get; set; }
    public DbSet<ExecutionCodeRef> CodeRefs { get; set; }
    public DbSet<ExecutionSuggestion> Suggestions { get; set; }
    // 0117: card em tratamento sem plano (só itens de trabalho).
    public DbSet<CardHandling> CardHandlings { get; set; }
    // 0080: Especialista do caso.
    public DbSet<CaseChat> CaseChats { get; set; }
    public DbSet<CaseMessage> CaseMessages { get; set; }
    public DbSet<CaseFile> CaseFiles { get; set; }
    public DbSet<CaseFileContent> CaseFileContents { get; set; }
    public DbSet<CasePoint> CasePoints { get; set; }
    public DbSet<CaseProposal> CaseProposals { get; set; }
    public DbSet<CaseAction> CaseActions { get; set; }
    public DbSet<CaseReader> CaseReaders { get; set; }
    public DbSet<CaseThread> CaseThreads { get; set; }
    // 0085: itens de trabalho do card.
    public DbSet<WorkItem> WorkItems { get; set; }
    public DbSet<WorkItemTask> WorkItemTasks { get; set; }
    public DbSet<WorkItemLog> WorkItemLogs { get; set; }
    public DbSet<WorkItemRun> WorkItemRuns { get; set; }
    public DbSet<WorkItemFile> WorkItemFiles { get; set; }
    public DbSet<WorkItemFileContent> WorkItemFileContents { get; set; }
    public DbSet<WorkItemDeliverable> WorkItemDeliverables { get; set; }
    public DbSet<WorkItemDeliverableContent> WorkItemDeliverableContents { get; set; }
    // 0094: itens de trabalho relatados ao card (menção/manual).
    public DbSet<WorkItemRelated> WorkItemRelateds { get; set; }
    // 0099: épicos da Mesa de gestão e os cards do DevOps de cada um.
    public DbSet<Epic> Epics { get; set; }
    public DbSet<EpicCard> EpicCards { get; set; }
    // 0099 (ajustes 2): histórias e bugs escritos no PRMake dentro do épico (viram card do DevOps uma vez só).
    public DbSet<EpicStory> EpicStories { get; set; }
    // 0100: aba AWS — índice de pipelines (compartilhado), último retrato por card e fila de coleta da máquina.
    public DbSet<AwsPipeline> AwsPipelines { get; set; }
    public DbSet<AwsCardSnapshot> AwsCardSnapshots { get; set; }
    public DbSet<AwsRefresh> AwsRefreshes { get; set; }
    /// <summary>0121: VPN de cada executor (estado + pedido conectar/desligar pendente).</summary>
    public DbSet<WorkerVpn> WorkerVpns { get; set; }
    // 0102: perguntas da Base Solvace respondidas pelo executor.
    public DbSet<BaseQuestion> BaseQuestions { get; set; }
    public DbSet<AiGeneration> AiGenerations { get; set; }

    // 0123: Mako, o assistente pessoal (a conversa é a do especialista, chave MAKO-<id>).
    public DbSet<MakoProfile> MakoProfiles { get; set; }
    public DbSet<MakoMemory> MakoMemories { get; set; }
    public DbSet<MakoFeedItem> MakoFeedItems { get; set; }
    public DbSet<MakoTask> MakoTasks { get; set; }
    public DbSet<MakoTaskRun> MakoTaskRuns { get; set; }
    public DbSet<MakoConnector> MakoConnectors { get; set; }
    public DbSet<MakoDevicePermission> MakoDevicePermissions { get; set; }

    /// <summary>0085: sequência global dos números de item e sub-tarefa (<c>#0000000</c>).</summary>
    public const string WorkItemNumberSequence = "work_item_number_seq";

    /// <summary>Índice único parcial das fotografias do card sem plano (<c>PlanId IS NULL</c>).</summary>
    public const string CardCodeRefIndex = "IX_ExecutionCodeRefs_CardNumber_Ref_NoPlan";

    /// <summary>Schema do PostgreSQL deste módulo (feature 0023).</summary>
    public const string Schema = "execution";

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.UseUnspecifiedDateTimes();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<ExecutionPlan>(entity =>
        {
            entity.ToTable("ExecutionPlans");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.CardNumber).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Kind).IsRequired().HasMaxLength(50);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(ExecutionPlan.MaxTitleLength);
            entity.Property(e => e.Summary).HasColumnType("text");
            entity.Property(e => e.Status).IsRequired().HasMaxLength(20);
            entity.Property(e => e.StatusReason).HasMaxLength(ExecutionStep.MaxReasonLength);
            entity.Property(e => e.StatusChangedBy).HasMaxLength(200);
            entity.Property(e => e.CreatedBy).IsRequired().HasMaxLength(200);
            // xmin: toda alteração do plano (inclusive via etapas/logs, que tocam UpdatedAt) é serializada.
            entity.Property(e => e.Version).IsRowVersion();

            entity.Property(e => e.Phase).IsRequired().HasMaxLength(20).HasDefaultValue(ExecutionPhase.Analysis);
            entity.HasOne<ExecutionPlan>().WithMany().HasForeignKey(e => e.ParentPlanId).OnDelete(DeleteBehavior.Restrict);

            entity.HasMany(e => e.Steps).WithOne().HasForeignKey(s => s.PlanId).OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.CardNumber, e.CreatedAt });
            // 0070: pendências do usuário (GET pending, a cada minuto por aba aberta)
            entity.HasIndex(e => new { e.CreatedByUserId, e.Status });

            // 0033: sessões do Claude Code (retomar e custo) — JSON no próprio plano.
            entity.OwnsMany(e => e.Sessions, s =>
            {
                s.ToJson();
                s.Property(x => x.SessionId).HasMaxLength(ExecutionSession.MaxSessionIdLength);
                s.Property(x => x.Host).HasMaxLength(ExecutionSession.MaxHostLength);
                s.Property(x => x.Cwd).HasMaxLength(ExecutionSession.MaxCwdLength);
                // 0047: consumo por modelo e a linha de base por modelo, dentro do mesmo JSON da sessão.
                s.OwnsMany(x => x.Models, m => m.Property(x => x.Model).HasMaxLength(ExecutionModelUsage.MaxModelLength));
                s.OwnsMany(x => x.BaseModels, m => m.Property(x => x.Model).HasMaxLength(ExecutionModelUsage.MaxModelLength));
                // 0055: de onde a sessão leu e os arquivos de código explorados (com as linhas de base).
                s.OwnsMany(x => x.Sources, r => r.Property(x => x.Key).HasMaxLength(ExecutionReadSource.MaxKeyLength));
                s.OwnsMany(x => x.BaseSources, r => r.Property(x => x.Key).HasMaxLength(ExecutionReadSource.MaxKeyLength));
                s.OwnsMany(x => x.ExploredFiles, f => f.Property(x => x.Path).HasMaxLength(ExecutionExploredFile.MaxPathLength));
                s.OwnsMany(x => x.BaseExploredFiles, f => f.Property(x => x.Path).HasMaxLength(ExecutionExploredFile.MaxPathLength));
            });
            entity.Property(e => e.ResumeRequestedBy).HasMaxLength(200);
            // 0075: situação do card, contexto da passagem e Dev Test in QA automático.
            entity.Property(e => e.Handoff).HasColumnType("text");
            entity.Property(e => e.FlowKey).HasMaxLength(ExecutionPlan.MaxFlowKeyLength);
            entity.Property(e => e.HandoffBy).HasMaxLength(200);
            entity.Property(e => e.SituationKind).HasMaxLength(20);
            entity.Property(e => e.DevTestInQaError).HasMaxLength(ExecutionPlan.MaxDevTestInQaErrorLength);
            entity.Property(e => e.EvidenceError).HasMaxLength(ExecutionPlan.MaxEvidenceTextLength);
            entity.Property(e => e.EvidenceSkipReason).HasMaxLength(ExecutionPlan.MaxEvidenceTextLength);
            entity.Property(e => e.SituationPostedText).HasColumnType("text");
            entity.Property(e => e.SituationPostedBy).HasMaxLength(200);
            entity.Ignore(e => e.QaValidationStep);
            // 0080: divergência entre a análise e a base real.
            entity.Property(e => e.DivergenceText).HasMaxLength(ExecutionPlan.MaxDivergenceLength);
            entity.Property(e => e.DivergenceStepKey).HasMaxLength(ExecutionStep.MaxKeyLength);
            entity.Property(e => e.DivergenceConfirmedBy).HasMaxLength(200);
            entity.Ignore(e => e.DivergencePending);
        });

        modelBuilder.Entity<ExecutionStep>(entity =>
        {
            entity.ToTable("ExecutionSteps");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Key).IsRequired().HasMaxLength(ExecutionStep.MaxKeyLength);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(ExecutionStep.MaxTitleLength);
            entity.Property(e => e.Description).HasColumnType("text");
            entity.Property(e => e.Status).IsRequired().HasMaxLength(20);
            entity.Property(e => e.StatusReason).HasMaxLength(ExecutionStep.MaxReasonLength);
            entity.Property(e => e.StatusChangedBy).HasMaxLength(200);
            entity.Property(e => e.WaitingOn).HasMaxLength(20);
            entity.Property(e => e.Activity).HasMaxLength(ExecutionStep.MaxActivityLength);
            entity.Property(e => e.Checkpoint).HasColumnType("text");
            entity.Property(e => e.Executor).IsRequired().HasMaxLength(20).HasDefaultValue(ExecutionExecutor.Claude);
            entity.Property(e => e.Kind).IsRequired().HasMaxLength(20).HasDefaultValue(ExecutionStepKind.Task);
            entity.Property(e => e.TaskKind).HasMaxLength(WorkItemTask.MaxKindLength);
            entity.Property(e => e.Repository).HasMaxLength(200);
            entity.Property(e => e.DependsOn).HasColumnType("jsonb");
            // Card 78680: pausa e posição escolhida pela pessoa.
            entity.Property(e => e.Held).HasDefaultValue(false);
            entity.Property(e => e.HeldBy).HasMaxLength(200);
            entity.Property(e => e.OrderPinned).HasDefaultValue(false);
            // 0103: agendada (pausada até o horário).
            entity.HasIndex(e => e.ScheduledAt).HasFilter("\"ScheduledAt\" IS NOT NULL");

            entity.HasIndex(e => new { e.PlanId, e.Key }).IsUnique();
        });

        modelBuilder.Entity<ExecutionLog>(entity =>
        {
            entity.ToTable("ExecutionLogs");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.StepKey).HasMaxLength(ExecutionStep.MaxKeyLength);
            entity.Property(e => e.Kind).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Message).IsRequired().HasColumnType("text");
            entity.Property(e => e.ClientId).HasMaxLength(ExecutionLog.MaxClientIdLength);

            entity.HasOne<ExecutionPlan>().WithMany().HasForeignKey(e => e.PlanId).OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.PlanId, e.Id });
            // Dedup do reenvio da fila local (NULL não conflita).
            entity.HasIndex(e => new { e.PlanId, e.ClientId }).IsUnique();
        });

        modelBuilder.Entity<ExecutionArtifact>(entity =>
        {
            entity.ToTable("ExecutionArtifacts");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.StepKey).HasMaxLength(ExecutionStep.MaxKeyLength);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(ExecutionArtifact.MaxNameLength);
            entity.Property(e => e.Kind).IsRequired().HasMaxLength(20);
            entity.Property(e => e.ContentType).IsRequired().HasMaxLength(150);
            entity.Property(e => e.Sha256).IsRequired().HasMaxLength(64);
            entity.Property(e => e.Description).HasMaxLength(ExecutionArtifact.MaxDescriptionLength);
            entity.Property(e => e.CreatedBy).IsRequired().HasMaxLength(200);

            entity.HasOne<ExecutionPlan>().WithMany().HasForeignKey(e => e.PlanId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Content).WithOne().HasForeignKey<ExecutionArtifactContent>(c => c.ArtifactId).OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.PlanId, e.Kind, e.Name }).IsUnique();
            entity.HasIndex(e => e.NoteId);
            // 0076: evidência do DevOps (não baixa de novo).
            entity.Property(e => e.ExternalKey).HasMaxLength(ExecutionArtifact.MaxExternalKeyLength);
            entity.Ignore(e => e.IsEvidence);
            // 0128: evidência só no DevOps (tamanho do original) e leitura ligada à evidência.
            entity.Ignore(e => e.IsRemote);
            entity.HasIndex(e => e.ReadingOfId);
        });

        modelBuilder.Entity<ExecutionNote>(entity =>
        {
            entity.ToTable("ExecutionNotes");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.CardNumber).IsRequired().HasMaxLength(100);
            entity.Property(e => e.StepKey).HasMaxLength(ExecutionStep.MaxKeyLength);
            entity.Property(e => e.Text).IsRequired().HasColumnType("text");
            entity.Property(e => e.AuthorName).IsRequired().HasMaxLength(200);
            entity.Property(e => e.DeletedBy).HasMaxLength(200);
            entity.Ignore(e => e.IsDeleted);

            entity.HasOne<ExecutionPlan>().WithMany().HasForeignKey(e => e.PlanId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => new { e.CardNumber, e.Number });
            entity.HasIndex(e => e.PlanId);
        });

        modelBuilder.Entity<ExecutionQuestion>(entity =>
        {
            entity.ToTable("ExecutionQuestions");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.StepKey).HasMaxLength(ExecutionStep.MaxKeyLength);
            entity.Property(e => e.Text).IsRequired().HasColumnType("text");
            // Opções guardadas como JSON (lista pequena, sempre lida junto com a pergunta).
            entity.OwnsMany(e => e.Options, o => o.ToJson());
            entity.Property(e => e.Status).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Answer).HasColumnType("text");
            entity.Property(e => e.AnsweredBy).HasMaxLength(200);
            entity.Property(e => e.CancelReason).HasMaxLength(ExecutionQuestion.MaxCancelReasonLength);
            entity.Property(e => e.AnsweredVia).HasMaxLength(20);
            entity.Property(e => e.CreatedBy).IsRequired().HasMaxLength(200);

            entity.HasOne<ExecutionPlan>().WithMany().HasForeignKey(e => e.PlanId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => new { e.PlanId, e.Status });
        });

        modelBuilder.Entity<ExecutionLink>(entity =>
        {
            entity.ToTable("ExecutionLinks");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.StepKey).IsRequired().HasMaxLength(ExecutionStep.MaxKeyLength);
            entity.Property(e => e.Kind).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Url).IsRequired().HasMaxLength(ExecutionLink.MaxUrlLength);
            entity.Property(e => e.Title).HasMaxLength(ExecutionLink.MaxTitleLength);
            entity.Property(e => e.Status).HasMaxLength(20);
            entity.Property(e => e.Repository).HasMaxLength(200);
            entity.Property(e => e.TargetBranch).HasMaxLength(200);
            entity.Property(e => e.CreatedBy).IsRequired().HasMaxLength(200);
            entity.Property(e => e.StatusChangedBy).HasMaxLength(200);
            entity.Property(e => e.ChecksStatus).HasMaxLength(20);
            entity.Property(e => e.ChecksFailed).HasMaxLength(ExecutionLink.MaxChecksFailedLength);
            entity.Property(e => e.ChecksHeadSha).HasMaxLength(64);
            entity.Property(e => e.ReviewersPending).HasMaxLength(ExecutionLink.MaxReviewersLength);
            entity.Ignore(e => e.DisplayName);

            entity.HasOne<ExecutionPlan>().WithMany().HasForeignKey(e => e.PlanId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => new { e.PlanId, e.StepKey });
        });

        modelBuilder.Entity<ExecutionArtifactContent>(entity =>
        {
            entity.ToTable("ExecutionArtifactContents");
            entity.HasKey(e => e.ArtifactId);
            entity.Property(e => e.Data).IsRequired().HasColumnType("bytea");
        });

        // 0075: fotografias do código citado (a lista sai por projeção, sem Snapshot/Proposal/Implemented).
        modelBuilder.Entity<ExecutionCodeRef>(entity =>
        {
            entity.ToTable("ExecutionCodeRefs");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.CardNumber).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Ref).IsRequired().HasMaxLength(ExecutionCodeRef.MaxRefLength);
            entity.Property(e => e.Repository).HasMaxLength(ExecutionCodeRef.MaxRepositoryLength);
            entity.Property(e => e.Path).IsRequired().HasMaxLength(ExecutionCodeRef.MaxPathLength);
            entity.Property(e => e.CommitSha).HasMaxLength(64);
            entity.Property(e => e.Branch).HasMaxLength(ExecutionCodeRef.MaxBranchLength);
            entity.Property(e => e.Language).HasMaxLength(ExecutionCodeRef.MaxLanguageLength);
            entity.Property(e => e.Change).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Title).HasMaxLength(ExecutionCodeRef.MaxTitleLength);
            entity.Property(e => e.Why).HasMaxLength(ExecutionCodeRef.MaxWhyLength);
            entity.Property(e => e.Snapshot).HasColumnType("text");
            entity.Property(e => e.Proposal).HasColumnType("text");
            entity.Property(e => e.Implemented).HasColumnType("text");
            entity.Property(e => e.ImplementedSha).HasMaxLength(64);
            entity.Property(e => e.CreatedBy).IsRequired().HasMaxLength(200);
            // 0115: gravada pela conversa do caso (o /clear apaga). Sem default no modelo (false é o padrão do bool).
            entity.Property(e => e.FromConversation).IsRequired();
            entity.Property(e => e.ConversationKey).HasMaxLength(100);
            entity.OwnsMany(e => e.Annotations, a => a.ToJson());

            // PlanId nulo = fotografia do card sem plano (itens de trabalho avulsos): a FK segue, opcional.
            entity.HasOne<ExecutionPlan>().WithMany().HasForeignKey(e => e.PlanId).IsRequired(false).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => new { e.PlanId, e.Ref }).IsUnique();
            entity.HasIndex(e => new { e.CardNumber, e.Ref });
            // Única por (card, ref) entre as do card sem plano (o índice acima não vale para PlanId nulo).
            entity.HasIndex(e => new { e.CardNumber, e.Ref }, CardCodeRefIndex).IsUnique().HasFilter("\"PlanId\" IS NULL");
        });

        // 0078: assistente do card (sugestões que não travam o plano).
        modelBuilder.Entity<ExecutionSuggestion>(entity =>
        {
            entity.ToTable("ExecutionSuggestions");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.CardNumber).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Kind).IsRequired().HasMaxLength(40);
            entity.Property(e => e.DedupKey).IsRequired().HasMaxLength(120);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(ExecutionSuggestion.MaxTitleLength);
            entity.Property(e => e.Text).HasMaxLength(ExecutionSuggestion.MaxTextLength);
            entity.Property(e => e.Status).IsRequired().HasMaxLength(20);
            entity.Property(e => e.ChosenAction).HasMaxLength(40);
            entity.Property(e => e.Result).HasMaxLength(ExecutionSuggestion.MaxResultLength);
            entity.Property(e => e.ResolvedBy).HasMaxLength(200);
            entity.OwnsMany(e => e.Actions, a => a.ToJson());
            entity.Ignore(e => e.IsOpen);

            // 0117: PlanId nulo = card em tratamento sem plano (só itens de trabalho).
            entity.HasOne<ExecutionPlan>().WithMany().HasForeignKey(e => e.PlanId).IsRequired(false).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => new { e.CardNumber, e.DedupKey }).IsUnique();
        });

        // 0117: tratamento do card sem plano (quem começou, publicar a situação, comentário da situação).
        modelBuilder.Entity<CardHandling>(entity =>
        {
            entity.ToTable("CardHandlings");
            entity.HasKey(e => e.CardNumber);
            entity.Property(e => e.CardNumber).HasMaxLength(100);
            entity.Property(e => e.StartedBy).IsRequired().HasMaxLength(200);
            entity.Property(e => e.Origin).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Note).HasMaxLength(CardHandling.MaxNoteLength);
            entity.Property(e => e.SituationPostedText).HasMaxLength(CardHandling.MaxPostedTextLength);
            entity.Property(e => e.SituationPostedBy).HasMaxLength(200);
        });

        // 0039: fila de execução, executores e configurações do usuário.
        modelBuilder.Entity<ExecutionRequest>(entity =>
        {
            entity.ToTable("ExecutionRequests");
            entity.Property(e => e.Route).HasMaxLength(20);
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.CardNumber).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Kind).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Source).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Status).IsRequired().HasMaxLength(20);
            entity.Property(e => e.SessionId).HasMaxLength(ExecutionSession.MaxSessionIdLength);
            entity.Property(e => e.SessionHost).HasMaxLength(ExecutionSession.MaxHostLength);
            entity.Property(e => e.SessionCwd).HasMaxLength(ExecutionSession.MaxCwdLength);
            entity.Property(e => e.OwnerName).IsRequired().HasMaxLength(200);
            entity.Property(e => e.RequestedBy).IsRequired().HasMaxLength(200);
            entity.Property(e => e.WorkerName).HasMaxLength(ExecutionWorker.MaxNameLength);
            entity.Property(e => e.Note).HasMaxLength(ExecutionRequest.MaxNoteLength);
            entity.Property(e => e.WaitReason).HasMaxLength(500);
            entity.Property(e => e.LastError).HasMaxLength(ExecutionRequest.MaxErrorLength);
            entity.Property(e => e.StderrTail).HasColumnType("text");
            entity.Property(e => e.FinishedReason).HasMaxLength(ExecutionRequest.MaxErrorLength);
            entity.Property(e => e.FinishedBy).HasMaxLength(200);
            entity.Property(e => e.CostUsd).HasPrecision(12, 4);
            entity.Property(e => e.SessionCostUsd).HasPrecision(12, 4);
            entity.Property(e => e.Model).HasMaxLength(ExecutionRequest.MaxModelLength);
            entity.Property(e => e.Phase).HasMaxLength(ExecutionRequest.MaxPhaseLength);
            entity.Property(e => e.CurrentActivity).HasMaxLength(ExecutionActivity.MaxLabelLength);
            entity.Property(e => e.CurrentActivityTool).HasMaxLength(ExecutionActivity.MaxToolLength);
            entity.Property(e => e.RecentActivities).HasColumnType("text");
            entity.Property(e => e.Version).IsRowVersion();
            entity.Ignore(e => e.IsActive);
            entity.Ignore(e => e.IsFinished);

            // Um pedido ativo por card: dois cliques (ou tela + regra) não abrem duas sessões. 0080: por pista — o
            // especialista do caso tem a dele (um ativo por card) e não disputa com a análise/correção.
            entity.HasIndex(e => e.CardNumber, "IX_ExecutionRequests_ActiveCard")
                .IsUnique()
                .HasFilter("\"Status\" IN ('queued', 'claimed', 'running') AND \"Kind\" NOT IN ('specialist', 'work-item', 'work-item-undo')");
            entity.HasIndex(e => e.CardNumber, "IX_ExecutionRequests_ActiveCaseCard")
                .IsUnique()
                .HasFilter("\"Status\" IN ('queued', 'claimed', 'running') AND \"Kind\" = 'specialist'");
            // 0085: itens de trabalho rodam em paralelo (pista própria por item) — um pedido ativo por item.
            entity.HasIndex(e => e.WorkItemId, "IX_ExecutionRequests_ActiveWorkItem")
                .IsUnique()
                .HasFilter("\"Status\" IN ('queued', 'claimed', 'running') AND \"Kind\" IN ('work-item', 'work-item-undo')");
            entity.HasIndex(e => new { e.CardNumber, e.CreatedAt });
            entity.HasIndex(e => new { e.OwnerUserId, e.Status });
            entity.HasIndex(e => new { e.WorkerId, e.Status });
        });

        // 0102: perguntas da Base Solvace respondidas pelo executor (o andamento é o do pedido).
        modelBuilder.Entity<BaseQuestion>(entity =>
        {
            entity.ToTable("BaseQuestions");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Key).IsRequired().HasMaxLength(20);
            entity.Property(e => e.OwnerName).IsRequired().HasMaxLength(200);
            entity.Property(e => e.Question).IsRequired().HasMaxLength(BaseQuestion.MaxQuestionLength);
            entity.Property(e => e.Files).HasColumnType("text");
            entity.Property(e => e.Hints).HasColumnType("text");
            entity.Property(e => e.Answer).HasColumnType("text");
            entity.Property(e => e.Version).IsRowVersion();
            entity.Ignore(e => e.IsAnswered);
            entity.HasIndex(e => e.Key).IsUnique();
            entity.HasIndex(e => e.RequestId);
            entity.HasIndex(e => new { e.OwnerUserId, e.CreatedAt });
        });

        // 0111: ações de IA da tela geradas pelo executor (o andamento é o do pedido; o prompt sai no fim).
        modelBuilder.Entity<AiGeneration>(entity =>
        {
            entity.ToTable("AiGenerations");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Key).IsRequired().HasMaxLength(20);
            entity.Property(e => e.OwnerName).IsRequired().HasMaxLength(200);
            entity.Property(e => e.Action).IsRequired().HasMaxLength(AiGeneration.MaxActionLength);
            entity.Property(e => e.Prompt).HasColumnType("text");
            entity.Property(e => e.Result).HasColumnType("text");
            entity.Property(e => e.Version).IsRowVersion();
            entity.Ignore(e => e.HasResult);
            entity.HasIndex(e => e.Key).IsUnique();
            entity.HasIndex(e => e.RequestId);
            entity.HasIndex(e => new { e.OwnerUserId, e.CreatedAt });
        });

        // 0080: Especialista do caso — conversa por card, arquivos (conteúdo em tabela própria), pontos, propostas e ações.
        modelBuilder.Entity<CaseChat>(entity =>
        {
            entity.ToTable("CaseChats");
            entity.HasKey(e => e.CardNumber);
            entity.Property(e => e.CardNumber).HasMaxLength(100);
            entity.Property(e => e.SessionId).HasMaxLength(ExecutionSession.MaxSessionIdLength);
            entity.Property(e => e.SessionHost).HasMaxLength(ExecutionSession.MaxHostLength);
            entity.Property(e => e.SessionCwd).HasMaxLength(ExecutionSession.MaxCwdLength);
            entity.Property(e => e.CostUsd).HasPrecision(12, 4);
            entity.Property(e => e.Version).IsRowVersion();
        });

        modelBuilder.Entity<CaseReader>(entity =>
        {
            entity.ToTable("CaseReaders");
            entity.HasKey(e => new { e.CardNumber, e.UserId });
            entity.Property(e => e.CardNumber).HasMaxLength(100);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(CaseReader.MaxNameLength);
        });

        modelBuilder.Entity<CaseMessage>(entity =>
        {
            entity.ToTable("CaseMessages");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.CardNumber).IsRequired().HasMaxLength(100);
            entity.Property(e => e.AuthorKind).IsRequired().HasMaxLength(20);
            entity.Property(e => e.AuthorName).IsRequired().HasMaxLength(200);
            entity.Property(e => e.Kind).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Text).IsRequired().HasColumnType("text");
            entity.Property(e => e.Transcript).HasMaxLength(CaseMessage.MaxTranscriptLength);
            entity.Property(e => e.Mentions).HasColumnType("jsonb");
            entity.Property(e => e.Steps).HasColumnType("jsonb");
            entity.Property(e => e.Model).HasMaxLength(ExecutionModelUsage.MaxModelLength);
            // 0107: escolha clicável do especialista.
            entity.Property(e => e.ChoiceJson).HasColumnName("Choice").HasColumnType("jsonb");
            entity.Property(e => e.IntentJson).HasColumnName("Intent").HasColumnType("jsonb");
            entity.Ignore(e => e.Intent);
            entity.Ignore(e => e.Choice);
            entity.Ignore(e => e.IsDeleted);
            entity.Ignore(e => e.FromSpecialist);
            entity.Ignore(e => e.FromPerson);
            entity.Ignore(e => e.MentionsSpecialist);

            entity.HasIndex(e => new { e.CardNumber, e.Number }).IsUnique();
            entity.HasIndex(e => e.RequestId);
        });

        modelBuilder.Entity<CaseFile>(entity =>
        {
            entity.ToTable("CaseFiles");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.CardNumber).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(CaseFile.MaxNameLength);
            entity.Property(e => e.Kind).IsRequired().HasMaxLength(20);
            entity.Property(e => e.ContentType).IsRequired().HasMaxLength(150);
            entity.Property(e => e.CreatedBy).IsRequired().HasMaxLength(200);
            entity.HasOne(e => e.Content).WithOne().HasForeignKey<CaseFileContent>(c => c.FileId).OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.CardNumber, e.Number }).IsUnique();
            entity.HasIndex(e => e.MessageId);
        });

        // 0116: conversas a mais com o especialista (épico/PRMAKE) — a principal não tem linha.
        modelBuilder.Entity<CaseThread>(entity =>
        {
            entity.ToTable("CaseThreads");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.CaseKey).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(CaseThread.MaxTitleLength + 2);
            entity.Property(e => e.TitleSource).IsRequired().HasMaxLength(20);
            entity.Property(e => e.CreatedByName).IsRequired().HasMaxLength(200);
            entity.Ignore(e => e.Key);
            entity.HasIndex(e => new { e.CaseKey, e.Number }).IsUnique();
        });

        modelBuilder.Entity<CaseFileContent>(entity =>
        {
            entity.ToTable("CaseFileContents");
            entity.HasKey(e => e.FileId);
            entity.Property(e => e.Data).IsRequired().HasColumnType("bytea");
        });

        modelBuilder.Entity<CasePoint>(entity =>
        {
            entity.ToTable("CasePoints");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.CardNumber).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Text).IsRequired().HasMaxLength(CasePoint.MaxTextLength);
            entity.Property(e => e.Status).IsRequired().HasMaxLength(20);
            entity.Property(e => e.CreatedBy).IsRequired().HasMaxLength(200);
            entity.HasIndex(e => e.CardNumber);
        });

        modelBuilder.Entity<CaseProposal>(entity =>
        {
            entity.ToTable("CaseProposals");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.CardNumber).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(CaseProposal.MaxTitleLength);
            entity.Property(e => e.Summary).HasColumnType("text");
            entity.Property(e => e.Phase).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Status).IsRequired().HasMaxLength(20);
            entity.Property(e => e.DecidedBy).HasMaxLength(200);
            entity.Property(e => e.RejectReason).HasMaxLength(500);
            entity.OwnsMany(e => e.Changes, c => c.ToJson());
            entity.Ignore(e => e.IsPending);
            entity.HasIndex(e => new { e.CardNumber, e.Number }).IsUnique();
        });

        modelBuilder.Entity<CaseAction>(entity =>
        {
            entity.ToTable("CaseActions");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.CardNumber).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(CaseAction.MaxTitleLength);
            entity.Property(e => e.Detail).HasMaxLength(CaseAction.MaxDetailLength);
            entity.Property(e => e.Status).IsRequired().HasMaxLength(20);
            entity.Property(e => e.DecidedBy).HasMaxLength(200);
            entity.Property(e => e.Result).HasMaxLength(CaseAction.MaxResultLength);
            entity.HasIndex(e => new { e.CardNumber, e.Number }).IsUnique();
        });

        // 0085: itens de trabalho — número da sequência global (item e sub-tarefa), JSON em jsonb.
        modelBuilder.HasSequence<long>(WorkItemNumberSequence, Schema).StartsAt(1).IncrementsBy(1).HasMax(9_999_999);

        modelBuilder.Entity<WorkItem>(entity =>
        {
            entity.ToTable("WorkItems");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Number).HasDefaultValueSql($"nextval('{Schema}.{WorkItemNumberSequence}')").ValueGeneratedOnAdd();
            entity.Property(e => e.CardNumber).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Type).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(WorkItem.MaxTitleLength);
            entity.Property(e => e.Description).HasColumnType("text");
            entity.Property(e => e.Status).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Origin).IsRequired().HasMaxLength(20);
            entity.Property(e => e.TemplateKey).HasMaxLength(WorkItem.MaxTemplateKeyLength);
            entity.Property(e => e.Fingerprint).IsRequired().HasMaxLength(64);
            entity.Property(e => e.CreatedByName).IsRequired().HasMaxLength(200);
            entity.Property(e => e.CancelReason).HasMaxLength(WorkItem.MaxReasonLength);
            entity.Property(e => e.LinksJson).HasColumnName("Links").IsRequired().HasColumnType("jsonb").HasDefaultValueSql("'[]'::jsonb");
            entity.Property(e => e.AwsDeployMapApplied).HasDefaultValue(false);
            // 0103: agendamento do item.
            entity.Property(e => e.ScheduledBy).HasMaxLength(200);
            entity.Property(e => e.Parked).HasDefaultValue(false);
            entity.Property(e => e.Version).IsRowVersion();
            entity.Ignore(e => e.Links);
            entity.Ignore(e => e.Editable);
            entity.Ignore(e => e.OrderedTasks);
            entity.Ignore(e => e.TasksToUndo);
            entity.Ignore(e => e.AwaitsSchedule);
            entity.Ignore(e => e.NextTaskScheduleAt);
            entity.Ignore(e => e.ScheduleBlock);
            // 0114: recorrência do item e a execução em andamento.
            entity.Property(e => e.RecurrenceUnit).HasMaxLength(10);
            entity.Property(e => e.RecurrenceDays).HasMaxLength(40);
            entity.Property(e => e.RecurrenceRunCount).HasDefaultValue(0);
            entity.Property(e => e.RecurrenceEvery).HasDefaultValue(0);
            entity.Property(e => e.RecurrenceEndedBy).HasMaxLength(200);
            entity.Property(e => e.RunTrigger).HasMaxLength(20);
            entity.Property(e => e.RunActor).HasMaxLength(WorkItemRun.MaxActorLength);
            entity.Ignore(e => e.Recurrence);
            entity.Ignore(e => e.IsRecurring);
            entity.Ignore(e => e.RunOpen);
            entity.Ignore(e => e.RecurrenceLabel);

            entity.HasMany(e => e.Tasks).WithOne().HasForeignKey(t => t.WorkItemId).OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(e => e.Logs).WithOne().HasForeignKey(l => l.WorkItemId).OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(e => e.Runs).WithOne().HasForeignKey(r => r.WorkItemId).OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => e.Number).IsUnique();
            entity.HasIndex(e => e.CardNumber);
            entity.HasIndex(e => e.PlanId);
            entity.HasIndex(e => new { e.CardNumber, e.Fingerprint });
            entity.HasIndex(e => e.ScheduledAt).HasFilter("\"ScheduledAt\" IS NOT NULL");
        });

        modelBuilder.Entity<WorkItemTask>(entity =>
        {
            entity.ToTable("WorkItemTasks");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Number).HasDefaultValueSql($"nextval('{Schema}.{WorkItemNumberSequence}')").ValueGeneratedOnAdd();
            entity.Property(e => e.Title).IsRequired().HasMaxLength(WorkItemTask.MaxTitleLength);
            entity.Property(e => e.Description).HasColumnType("text");
            entity.Property(e => e.Kind).IsRequired().HasMaxLength(WorkItemTask.MaxKindLength);
            entity.Property(e => e.Executor).IsRequired().HasMaxLength(20);
            entity.Property(e => e.ParamsJson).HasColumnName("Params").IsRequired().HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb");
            entity.Property(e => e.Status).IsRequired().HasMaxLength(20);
            entity.Property(e => e.StepKey).HasMaxLength(ExecutionStep.MaxKeyLength);
            entity.Property(e => e.Result).HasColumnType("text");
            entity.Property(e => e.OutputJson).HasColumnName("Output").IsRequired().HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb");
            entity.Property(e => e.UndoJson).HasColumnName("Undo").HasColumnType("jsonb");
            // Card 78680: pausa e dependências (números das sub-tarefas do item).
            entity.Property(e => e.Held).HasDefaultValue(false);
            entity.Property(e => e.HeldBy).HasMaxLength(200);
            entity.Property(e => e.DependsOn).HasColumnType("jsonb").IsRequired().HasDefaultValueSql("'[]'::jsonb");
            entity.Ignore(e => e.Params);
            entity.Ignore(e => e.OutputElement);
            entity.Ignore(e => e.Undo);

            entity.HasIndex(e => e.Number).IsUnique();
            entity.HasIndex(e => new { e.WorkItemId, e.Order });
            entity.HasIndex(e => e.ScheduledAt).HasFilter("\"ScheduledAt\" IS NOT NULL");
        });

        modelBuilder.Entity<WorkItemLog>(entity =>
        {
            entity.ToTable("WorkItemLogs");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).UseIdentityByDefaultColumn();
            entity.Property(e => e.Actor).IsRequired().HasMaxLength(WorkItemLog.MaxActorLength);
            entity.Property(e => e.Kind).IsRequired().HasMaxLength(WorkItemLog.MaxKindLength);
            entity.Property(e => e.Text).IsRequired().HasMaxLength(WorkItemLog.MaxTextLength);

            entity.HasIndex(e => new { e.WorkItemId, e.Id });
        });

        // 0114: histórico de execuções do item recorrente (só inserido).
        modelBuilder.Entity<WorkItemRun>(entity =>
        {
            entity.ToTable("WorkItemRuns");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).UseIdentityByDefaultColumn();
            entity.Property(e => e.Status).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Trigger).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Actor).IsRequired().HasMaxLength(WorkItemRun.MaxActorLength);
            entity.Property(e => e.Summary).HasMaxLength(WorkItemRun.MaxSummaryLength);
            entity.Property(e => e.TasksJson).HasColumnName("Tasks").IsRequired().HasColumnType("jsonb").HasDefaultValueSql("'[]'::jsonb");
            entity.Ignore(e => e.Tasks);

            entity.HasIndex(e => new { e.WorkItemId, e.Id });
        });

        // 0085 r5: arquivos do item (número por item; mesmo tipo + nome substitui; conteúdo em tabela própria).
        modelBuilder.Entity<WorkItemFile>(entity =>
        {
            entity.ToTable("WorkItemFiles");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Name).IsRequired().HasMaxLength(ExecutionArtifact.MaxNameLength);
            entity.Property(e => e.Kind).IsRequired().HasMaxLength(20);
            entity.Property(e => e.ContentType).IsRequired().HasMaxLength(150);
            entity.Property(e => e.Sha256).IsRequired().HasMaxLength(64);
            entity.Property(e => e.CreatedBy).IsRequired().HasMaxLength(200);

            entity.HasOne<WorkItem>().WithMany().HasForeignKey(e => e.WorkItemId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Content).WithOne().HasForeignKey<WorkItemFileContent>(c => c.FileId).OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.WorkItemId, e.Number }).IsUnique();
            entity.HasIndex(e => new { e.WorkItemId, e.Kind, e.Name }).IsUnique();
        });

        modelBuilder.Entity<WorkItemFileContent>(entity =>
        {
            entity.ToTable("WorkItemFileContents");
            entity.HasKey(e => e.FileId);
            entity.Property(e => e.Data).IsRequired().HasColumnType("bytea");
        });

        // 0091: entregas do item/sub-tarefa (PR, branch, código com o diff, chamado, DevOps, Timeline...). Diff em tabela própria.
        modelBuilder.Entity<WorkItemDeliverable>(entity =>
        {
            entity.ToTable("WorkItemDeliverables");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.CardNumber).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Kind).IsRequired().HasMaxLength(30);
            entity.Property(e => e.Key).IsRequired().HasMaxLength(WorkItemDeliverable.MaxKeyLength);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(WorkItemDeliverable.MaxTitleLength);
            entity.Property(e => e.Url).HasMaxLength(WorkItemDeliverable.MaxUrlLength);
            entity.Property(e => e.Status).HasMaxLength(40);
            entity.Property(e => e.Repository).HasMaxLength(WorkItemDeliverable.MaxRefLength);
            entity.Property(e => e.Branch).HasMaxLength(WorkItemDeliverable.MaxRefLength);
            entity.Property(e => e.Target).HasMaxLength(WorkItemDeliverable.MaxRefLength);
            entity.Property(e => e.Sha).HasMaxLength(64);
            entity.Property(e => e.Text).HasMaxLength(WorkItemDeliverable.MaxTextLength);
            entity.Property(e => e.DataJson).HasColumnName("Data").HasColumnType("jsonb").IsRequired();
            entity.Property(e => e.Source).IsRequired().HasMaxLength(20);
            entity.Property(e => e.CreatedBy).IsRequired().HasMaxLength(200);

            entity.HasOne<WorkItem>().WithMany().HasForeignKey(e => e.WorkItemId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Content).WithOne().HasForeignKey<WorkItemDeliverableContent>(c => c.DeliverableId).OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.WorkItemId, e.TaskNumber });
            entity.HasIndex(e => new { e.CardNumber, e.TaskNumber, e.Key }).IsUnique().AreNullsDistinct(false);
        });

        modelBuilder.Entity<WorkItemDeliverableContent>(entity =>
        {
            entity.ToTable("WorkItemDeliverableContents");
            entity.HasKey(e => e.DeliverableId);
            entity.Property(e => e.Data).IsRequired().HasColumnType("bytea");
        });

        // 0094: itens de trabalho relatados ao card (menção em conversa/plano/Timeline/item ou manual) — um por item relatado.
        modelBuilder.Entity<WorkItemRelated>(entity =>
        {
            entity.ToTable("WorkItemRelated");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.CardNumber).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Source).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Context).HasMaxLength(WorkItemRelated.MaxContextLength);
            entity.Property(e => e.CreatedByName).IsRequired().HasMaxLength(200);

            entity.HasIndex(e => new { e.CardNumber, e.RelatedItemNumber }).IsUnique();
            entity.HasIndex(e => e.CardNumber);
        });

        // 0099: épicos — número da mesma sequência global dos itens/sub-tarefas (#n identifica épico, item ou sub-tarefa).
        modelBuilder.Entity<Epic>(entity =>
        {
            entity.ToTable("Epics");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Number).HasDefaultValueSql($"nextval('{Schema}.{WorkItemNumberSequence}')").ValueGeneratedOnAdd();
            entity.Property(e => e.Title).IsRequired().HasMaxLength(Epic.MaxTitleLength);
            entity.Property(e => e.Description).HasColumnType("text");
            entity.Property(e => e.Status).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Color).IsRequired().HasMaxLength(Epic.MaxColorLength);
            entity.Property(e => e.TagsJson).HasColumnName("Tags").IsRequired().HasColumnType("jsonb").HasDefaultValueSql("'[]'::jsonb");
            // Ajustes 1: filtros do board salvos no épico.
            entity.Property(e => e.BoardFiltersJson).HasColumnName("BoardFilters").IsRequired().HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb");
            entity.Property(e => e.DevOpsTeam).HasMaxLength(Epic.MaxTeamLength);
            entity.Property(e => e.DevOpsBoard).HasMaxLength(Epic.MaxBoardLength);
            entity.Property(e => e.DevOpsCardId).HasMaxLength(Epic.MaxDevOpsCardLength);
            // 0104: rascunhos de histórias pelos cards do épico. Sem default no modelo (bool com default true faria o EF omitir o
            // false no insert); os épicos existentes ganham true pelo defaultValue da migração.
            entity.Property(e => e.AllowCardStoryDrafts).IsRequired();
            entity.Property(e => e.CreatedByName).IsRequired().HasMaxLength(200);
            entity.Property(e => e.Version).IsRowVersion();
            entity.Ignore(e => e.Key);
            entity.Ignore(e => e.Tags);
            entity.Ignore(e => e.BoardFilters);

            entity.HasMany(e => e.Cards).WithOne().HasForeignKey(c => c.EpicId).OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => e.Number).IsUnique();
            entity.HasIndex(e => new { e.Status, e.UpdatedAt });
            entity.HasIndex(e => e.CreatedBy);
        });

        modelBuilder.Entity<EpicCard>(entity =>
        {
            entity.ToTable("EpicCards");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.CardNumber).IsRequired().HasMaxLength(EpicCard.MaxCardLength);
            entity.Property(e => e.Role).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Title).HasMaxLength(EpicCard.MaxTitleLength);
            entity.Property(e => e.WorkItemType).HasMaxLength(EpicCard.MaxTypeLength);
            entity.Property(e => e.AddedByName).IsRequired().HasMaxLength(200);

            entity.HasIndex(e => new { e.EpicId, e.CardNumber }).IsUnique();
            entity.HasIndex(e => e.CardNumber);
        });

        // 0099 (ajustes 2): histórias/bugs do épico — número da mesma sequência global (#n resolve a história).
        modelBuilder.Entity<EpicStory>(entity =>
        {
            entity.ToTable("EpicStories");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Number).HasDefaultValueSql($"nextval('{Schema}.{WorkItemNumberSequence}')").ValueGeneratedOnAdd();
            entity.Property(e => e.Type).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(EpicStory.MaxTitleLength);
            entity.Property(e => e.Description).HasColumnType("text");
            entity.Property(e => e.AcceptanceCriteria).HasColumnType("text");
            entity.Property(e => e.ReproSteps).HasColumnType("text");
            entity.Property(e => e.Severity).HasMaxLength(EpicStory.MaxSeverityLength);
            entity.Property(e => e.TagsJson).HasColumnName("Tags").IsRequired().HasColumnType("jsonb").HasDefaultValueSql("'[]'::jsonb");
            entity.Property(e => e.FieldsJson).HasColumnName("Fields").IsRequired().HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb");
            entity.Property(e => e.Status).IsRequired().HasMaxLength(20);
            entity.Property(e => e.CardId).HasMaxLength(EpicStory.MaxCardLength);
            entity.Property(e => e.SourceCard).HasMaxLength(EpicStory.MaxCardLength);
            entity.Property(e => e.ConvertedByName).HasMaxLength(200);
            entity.Property(e => e.CreatedByName).IsRequired().HasMaxLength(200);
            entity.Property(e => e.Version).IsRowVersion();
            entity.Ignore(e => e.Tags);
            entity.Ignore(e => e.Fields);
            entity.Ignore(e => e.IsConverted);

            entity.HasOne<Epic>().WithMany().HasForeignKey(e => e.EpicId).OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => e.Number).IsUnique();
            entity.HasIndex(e => new { e.EpicId, e.Status });
            entity.HasIndex(e => e.CardId);
        });

        // 0100: aba AWS. O índice é por nome da pipeline; o retrato, um por card; a fila, por pessoa (executor de quem pediu).
        modelBuilder.Entity<AwsPipeline>(entity =>
        {
            entity.ToTable("AwsPipelines");
            entity.HasKey(e => e.Name);
            entity.Property(e => e.Name).HasMaxLength(AwsPipeline.MaxNameLength);
            entity.Property(e => e.Account).HasMaxLength(20);
            entity.Property(e => e.Region).HasMaxLength(30);
            entity.Property(e => e.Updated).HasMaxLength(64);
            entity.Property(e => e.Type).HasMaxLength(10);
            entity.Property(e => e.RepositoriesJson).HasColumnName("Repositories").IsRequired().HasColumnType("jsonb").HasDefaultValueSql("'[]'::jsonb");
            entity.Property(e => e.RepositoryKeys).IsRequired().HasColumnType("text").HasDefaultValue(string.Empty);
            entity.Property(e => e.FilePathsJson).HasColumnName("FilePaths").IsRequired().HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb");
            entity.Property(e => e.Tier).HasMaxLength(20);
            entity.Property(e => e.CodebuildEnv).HasMaxLength(40);
            entity.Property(e => e.DeployTargetsJson).HasColumnName("DeployTargets").IsRequired().HasColumnType("jsonb").HasDefaultValueSql("'[]'::jsonb");
            entity.Property(e => e.StagesJson).HasColumnName("Stages").IsRequired().HasColumnType("jsonb").HasDefaultValueSql("'[]'::jsonb");
        });

        modelBuilder.Entity<AwsCardSnapshot>(entity =>
        {
            entity.ToTable("AwsCardSnapshots");
            entity.HasKey(e => e.CardNumber);
            entity.Property(e => e.CardNumber).HasMaxLength(100);
            entity.Property(e => e.DataJson).HasColumnName("Data").IsRequired().HasColumnType("jsonb");
            entity.Property(e => e.CollectedBy).IsRequired().HasMaxLength(200);
        });

        modelBuilder.Entity<AwsRefresh>(entity =>
        {
            entity.ToTable("AwsRefreshes");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.CardNumber).IsRequired().HasMaxLength(100);
            entity.Property(e => e.RequestedByName).IsRequired().HasMaxLength(200);
            entity.Property(e => e.Status).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Source).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Error).HasMaxLength(AwsRefresh.MaxErrorLength);
            entity.Property(e => e.RowVersion).IsRowVersion();
            entity.Ignore(e => e.IsActive);

            entity.HasIndex(e => new { e.RequestedByUserId, e.Status });
            entity.HasIndex(e => new { e.CardNumber, e.CreatedAt });
        });

        modelBuilder.Entity<WorkerVpn>(entity =>
        {
            entity.ToTable("WorkerVpns");
            entity.HasKey(e => e.WorkerId);
            entity.Property(e => e.WorkerId).ValueGeneratedNever();
            entity.Property(e => e.State).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Via).HasMaxLength(30);
            entity.Property(e => e.ViaName).HasMaxLength(200);
            entity.Property(e => e.Profile).HasMaxLength(200);
            entity.Property(e => e.Message).HasMaxLength(WorkerVpn.MaxMessageLength);
            entity.Property(e => e.CommandAction).HasMaxLength(20);
            entity.Property(e => e.CommandCode).HasMaxLength(12);
            entity.Property(e => e.CommandRequestedBy).HasMaxLength(200);
            entity.Property(e => e.RowVersion).IsRowVersion();

            entity.HasIndex(e => e.OwnerUserId);
        });

        modelBuilder.Entity<ExecutionWorker>(entity =>
        {
            entity.ToTable("ExecutionWorkers");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.OwnerName).IsRequired().HasMaxLength(200);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(ExecutionWorker.MaxNameLength);
            entity.Property(e => e.Host).IsRequired().HasMaxLength(ExecutionWorker.MaxNameLength);
            entity.Property(e => e.Os).HasMaxLength(100);
            entity.Property(e => e.AgentVersion).HasMaxLength(50);
            entity.Property(e => e.ClaudeVersion).HasMaxLength(100);
            entity.Property(e => e.SkillsVersion).HasMaxLength(100);
            entity.Property(e => e.Workspace).HasMaxLength(500);
            entity.Property(e => e.Status).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Capabilities).HasColumnType("jsonb");
            entity.Property(e => e.Doctor).HasColumnType("jsonb");
            entity.Property(e => e.RevokedBy).HasMaxLength(200);
            entity.Property(e => e.Version).IsRowVersion();
            entity.Ignore(e => e.IsRevoked);
            entity.Ignore(e => e.DoctorPending);

            entity.HasIndex(e => new { e.OwnerUserId, e.Host });
        });

        modelBuilder.Entity<ExecutionPairing>(entity =>
        {
            entity.ToTable("ExecutionPairings");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.UserCode).IsRequired().HasMaxLength(9);
            entity.Property(e => e.DeviceSecretHash).IsRequired().HasMaxLength(64);
            entity.Property(e => e.Host).IsRequired().HasMaxLength(ExecutionPairing.MaxNameLength);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(ExecutionPairing.MaxNameLength);
            entity.Property(e => e.Os).HasMaxLength(100);
            entity.Property(e => e.Arch).HasMaxLength(50);
            entity.Property(e => e.AgentVersion).HasMaxLength(50);
            entity.Property(e => e.Ip).HasMaxLength(64);
            entity.Property(e => e.Status).IsRequired().HasMaxLength(20);
            entity.Property(e => e.ApprovedByName).HasMaxLength(200);
            entity.HasIndex(e => e.UserCode).IsUnique();
            entity.HasIndex(e => e.CreatedAt);
        });

        modelBuilder.Entity<ExecutionUserSettings>(entity =>
        {
            entity.ToTable("ExecutionUserSettings");
            entity.HasKey(e => e.UserId);
            entity.Property(e => e.UserId).ValueGeneratedNever();
            entity.Property(e => e.DailyBudgetUsd).HasPrecision(12, 4);
            entity.Property(e => e.AutoAssignedTo).HasMaxLength(200);
            entity.Property(e => e.AutoLastError).HasMaxLength(1000);
        });

        // 0123: Mako — perfil, memória, feed, tarefas (+ execuções), conectores e permissões por dispositivo; tudo por pessoa.
        modelBuilder.Entity<MakoProfile>(entity =>
        {
            entity.ToTable("MakoProfiles");
            entity.HasKey(e => e.UserId);
            entity.Property(e => e.UserId).ValueGeneratedNever();
            entity.Property(e => e.Name).IsRequired().HasMaxLength(200);
            entity.Property(e => e.Roles).HasMaxLength(200);
            entity.Property(e => e.GitHubLogin).HasMaxLength(100);
        });

        modelBuilder.Entity<MakoMemory>(entity =>
        {
            entity.ToTable("MakoMemories");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Text).IsRequired().HasMaxLength(MakoMemory.MaxTextLength);
            entity.Property(e => e.Kind).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Source).IsRequired().HasMaxLength(20);
            entity.HasIndex(e => new { e.UserId, e.UpdatedAt });
        });

        modelBuilder.Entity<MakoFeedItem>(entity =>
        {
            entity.ToTable("MakoFeedItems");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Kind).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Icon).HasMaxLength(40);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(MakoFeedItem.MaxTitleLength);
            entity.Property(e => e.Body).HasMaxLength(MakoFeedItem.MaxBodyLength);
            entity.Property(e => e.Card).HasMaxLength(100);
            entity.Property(e => e.Link).HasMaxLength(500);
            entity.Property(e => e.WidgetJson).HasColumnName("Widget").HasColumnType("jsonb");
            entity.Property(e => e.Status).HasMaxLength(20);
            entity.Property(e => e.Action).HasMaxLength(2000);
            entity.Property(e => e.Signature).HasMaxLength(200);
            entity.Property(e => e.Digest).HasMaxLength(MakoFeedItem.MaxDigestLength + 1);
            entity.HasIndex(e => new { e.UserId, e.BumpedAt });
            entity.HasIndex(e => new { e.UserId, e.Signature });
            entity.HasIndex(e => e.TaskId);
        });

        modelBuilder.Entity<MakoTask>(entity =>
        {
            entity.ToTable("MakoTasks");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.UserName).IsRequired().HasMaxLength(200);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(MakoTask.MaxTitleLength);
            entity.Property(e => e.Instruction).IsRequired().HasColumnType("text");
            entity.Property(e => e.Kind).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Every).HasMaxLength(20);
            entity.Property(e => e.Time).HasMaxLength(5);
            entity.Property(e => e.Weekdays).HasMaxLength(20);
            entity.Property(e => e.Level).IsRequired().HasMaxLength(20);
            entity.Property(e => e.LastStatus).HasMaxLength(20);
            entity.Property(e => e.TemplateKey).HasMaxLength(60);
            entity.Property(e => e.SeenJson).HasColumnName("Seen").HasColumnType("text");
            entity.Property(e => e.OptionsJson).HasColumnName("Options").HasColumnType("jsonb");
            entity.Ignore(e => e.IsRecurring);
            entity.Ignore(e => e.Schedule);
            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => new { e.Enabled, e.NextRunAt });
        });

        modelBuilder.Entity<MakoTaskRun>(entity =>
        {
            entity.ToTable("MakoTaskRuns");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).UseIdentityByDefaultColumn();
            entity.Property(e => e.TaskTitle).IsRequired().HasMaxLength(MakoTask.MaxTitleLength);
            entity.Property(e => e.Trigger).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Status).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Summary).HasMaxLength(MakoTaskRun.MaxSummaryLength);
            entity.Property(e => e.Model).HasMaxLength(100);
            entity.Property(e => e.CostUsd).HasPrecision(12, 6);
            entity.Ignore(e => e.IsOpen);
            entity.HasIndex(e => new { e.UserId, e.Id });
            entity.HasIndex(e => e.TaskId);
            entity.HasIndex(e => e.RequestId);
        });

        modelBuilder.Entity<MakoConnector>(entity =>
        {
            entity.ToTable("MakoConnectors");
            entity.HasKey(e => new { e.UserId, e.Key });
            entity.Property(e => e.Key).HasMaxLength(40);
            entity.Property(e => e.StateJson).HasColumnName("State").HasColumnType("jsonb");
        });

        modelBuilder.Entity<MakoDevicePermission>(entity =>
        {
            entity.ToTable("MakoDevicePermissions");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Device).IsRequired().HasMaxLength(MakoDevicePermission.MaxDeviceLength);
            entity.Property(e => e.Scope).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Label).IsRequired().HasMaxLength(200);
            entity.Property(e => e.PermissionsJson).HasColumnName("Permissions").IsRequired().HasColumnType("jsonb");
            entity.HasIndex(e => new { e.UserId, e.Device }).IsUnique();
        });
    }
}
