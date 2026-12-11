using Cime.BuildingBlocks.Persistence;
using Microsoft.EntityFrameworkCore;
using solvace.prform.domain.Entities;
using solvace.prform.domain.Entities.Teams;
using solvace.prform.domain.Entities.Usage;

namespace solvace.prform.Infra.Contexts;

public class DefaultContext(DbContextOptions<DefaultContext> options) : DbContext(options)
{
    public DbSet<Form> Forms { get; set; }
    public DbSet<PullRequestRegister> PullRequests { get; set; }
    public DbSet<PluginConfiguration> PluginConfigurations { get; set; }
    public DbSet<Plugin> Plugins { get; set; }
    public DbSet<HandoverRegister> Handovers { get; set; }
    public DbSet<PullRequestGithub> PullRequestsGithub { get; set; }
    public DbSet<UserPluginConfiguration> UserPluginConfigurations { get; set; }
    /// <summary>Consumo de IA por chamada (0042).</summary>
    public DbSet<AiUsageRecord> AiUsageRecords { get; set; }
    /// <summary>Lotes de promoção de PRs para release/hotfix (0074).</summary>
    public DbSet<PromotionBatch> PromotionBatches { get; set; }
    public DbSet<PromotionItem> PromotionItems { get; set; }
    /// <summary>Dados de uso (0079): abas abertas e os passos do usuário.</summary>
    public DbSet<UsageSession> UsageSessions { get; set; }
    public DbSet<UsageEvent> UsageEvents { get; set; }
    public DbSet<ExternalUsage> ExternalUsages { get; set; }
    /// <summary>Histórico das alterações das chaves de plugin (0086).</summary>
    public DbSet<PluginSettingChange> PluginSettingChanges { get; set; }
    /// <summary>Gasto do tradutor por mês (0120).</summary>
    public DbSet<TranslationUsage> TranslationUsages { get; set; }
    /// <summary>Grupos do Teams, modelos de mensagem e histórico dos envios (0122).</summary>
    public DbSet<TeamsGroup> TeamsGroups { get; set; }
    public DbSet<TeamsMessageTemplate> TeamsMessageTemplates { get; set; }
    public DbSet<TeamsMessageLog> TeamsMessageLogs { get; set; }

    /// <summary>Schema do PostgreSQL deste módulo (feature 0015).</summary>
    public const string Schema = "prform";

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // DateTime como no MySQL (Kind descartado, JSON sem "Z"); ver PostgresConventions (0015).
        configurationBuilder.UseUnspecifiedDateTimes();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.HasDefaultSchema(Schema);

        // 0042: consumo de IA por chamada (custo por ação, por usuário).
        modelBuilder.Entity<AiUsageRecord>(b =>
        {
            b.ToTable("AiUsageRecords");
            b.HasKey(x => x.Id);
            b.Property(x => x.UserName).IsRequired().HasMaxLength(AiUsageRecord.MaxUserNameLength);
            b.Property(x => x.Action).IsRequired().HasMaxLength(AiUsageRecord.MaxActionLength);
            b.Property(x => x.Route).IsRequired().HasMaxLength(AiUsageRecord.MaxRouteLength);
            b.Property(x => x.Provider).IsRequired().HasMaxLength(AiUsageRecord.MaxProviderLength);
            b.Property(x => x.Model).HasMaxLength(AiUsageRecord.MaxModelLength);
            b.Property(x => x.CostUsd).HasPrecision(14, 6);
            b.Property(x => x.Error).HasMaxLength(AiUsageRecord.MaxErrorLength);
            b.HasIndex(x => new { x.UserExternalId, x.CreatedAt });
            b.HasIndex(x => x.CreatedAt);
        });

        // 0079: dados de uso — sessões (abas) e eventos, gravados em lote pelo navegador.
        modelBuilder.Entity<UsageSession>(b =>
        {
            b.ToTable("UsageSessions");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.UserName).IsRequired().HasMaxLength(UsageSession.MaxUserNameLength);
            b.Property(x => x.Ip).HasMaxLength(UsageSession.MaxIpLength);
            b.Property(x => x.UserAgent).HasMaxLength(UsageSession.MaxUserAgentLength);
            b.Property(x => x.Browser).HasMaxLength(UsageSession.MaxShortLength);
            b.Property(x => x.Os).HasMaxLength(UsageSession.MaxShortLength);
            b.Property(x => x.Device).HasMaxLength(UsageSession.MaxShortLength);
            b.Property(x => x.ScreenSize).HasMaxLength(UsageSession.MaxShortLength);
            b.Property(x => x.Language).HasMaxLength(UsageSession.MaxShortLength);
            b.Property(x => x.TimeZone).HasMaxLength(UsageSession.MaxShortLength);
            b.Property(x => x.AppVersion).HasMaxLength(UsageSession.MaxShortLength);
            b.Property(x => x.LastScreen).HasMaxLength(UsageSession.MaxScreenLength);
            b.Property(x => x.LastRoute).HasMaxLength(UsageSession.MaxRouteLength);
            b.HasIndex(x => x.LastSeenAt);
            b.HasIndex(x => new { x.UserExternalId, x.LastSeenAt });
        });
        modelBuilder.Entity<UsageEvent>(b =>
        {
            b.ToTable("UsageEvents");
            b.HasKey(x => x.Id);
            b.Property(x => x.UserName).IsRequired().HasMaxLength(UsageSession.MaxUserNameLength);
            b.Property(x => x.Kind).IsRequired().HasMaxLength(UsageEvent.MaxKindLength);
            b.Property(x => x.Screen).HasMaxLength(UsageEvent.MaxScreenLength);
            b.Property(x => x.Route).HasMaxLength(UsageEvent.MaxRouteLength);
            b.Property(x => x.Card).HasMaxLength(UsageEvent.MaxCardLength);
            b.Property(x => x.Name).HasMaxLength(UsageEvent.MaxNameLength);
            b.Property(x => x.Detail).HasMaxLength(UsageEvent.MaxDetailLength);
            b.HasIndex(x => x.At);
            b.HasIndex(x => new { x.UserExternalId, x.At });
            b.HasIndex(x => new { x.SessionId, x.At });
        });
        // 0135: uso por fora da tela (executor, MCP, skills, API) — por hora, somado com upsert (ExternalUsageStore).
        modelBuilder.Entity<ExternalUsage>(b =>
        {
            b.ToTable("ExternalUsage");
            b.HasKey(x => x.Id);
            b.Property(x => x.UserName).IsRequired().HasMaxLength(UsageSession.MaxUserNameLength);
            b.Property(x => x.Channel).IsRequired().HasMaxLength(ExternalUsage.MaxChannelLength);
            b.Property(x => x.KeyKind).IsRequired().HasMaxLength(ExternalUsage.MaxKeyKindLength);
            b.Property(x => x.Area).IsRequired().HasMaxLength(ExternalUsage.MaxAreaLength);
            b.Property(x => x.LastPath).HasMaxLength(ExternalUsage.MaxPathLength);
            b.Property(x => x.LastUserAgent).HasMaxLength(ExternalUsage.MaxUserAgentLength);
            b.Property(x => x.LastIp).HasMaxLength(UsageSession.MaxIpLength);
            b.HasIndex(x => new { x.Hour, x.UserExternalId, x.Channel, x.KeyKind, x.Area }).IsUnique();
            b.HasIndex(x => new { x.UserExternalId, x.LastAt });
            b.HasIndex(x => x.LastAt);
        });

        // 0074: promoção de PRs em lote (release/hotfix) — um lote tem N itens (card × repositório × destino).
        modelBuilder.Entity<PromotionBatch>(b =>
        {
            b.ToTable("PromotionBatches");
            b.HasKey(x => x.Id);
            b.Property(x => x.Version).IsRequired().HasMaxLength(PromotionBatch.MaxVersionLength);
            b.Property(x => x.Kind).HasMaxLength(PromotionBatch.MaxKindLength);
            b.Property(x => x.OwnerName).IsRequired().HasMaxLength(PromotionBatch.MaxOwnerNameLength);
            b.HasIndex(x => new { x.OwnerUserId, x.CreatedAt });
            b.HasMany(x => x.Items).WithOne(x => x.Batch).HasForeignKey(x => x.BatchId).OnDelete(DeleteBehavior.Cascade);
            b.Navigation(x => x.Items).HasField("_items");
        });

        modelBuilder.Entity<PromotionItem>(b =>
        {
            b.ToTable("PromotionItems");
            b.HasKey(x => x.Id);
            b.Property(x => x.CardNumber).IsRequired().HasMaxLength(PromotionItem.MaxCardLength);
            b.Property(x => x.CardTitle).IsRequired().HasMaxLength(PromotionItem.MaxTitleLength);
            b.Property(x => x.RepositoryId).IsRequired().HasMaxLength(PromotionItem.MaxRepositoryLength);
            b.Property(x => x.SourceBranch).IsRequired().HasMaxLength(PromotionItem.MaxBranchLength);
            b.Property(x => x.SourceBase).HasMaxLength(PromotionItem.MaxBranchLength);
            b.Property(x => x.TargetTemplate).IsRequired().HasMaxLength(PromotionItem.MaxBranchLength);
            b.Property(x => x.TargetBranch).IsRequired().HasMaxLength(PromotionItem.MaxBranchLength);
            b.Property(x => x.Mode).IsRequired().HasMaxLength(20);
            b.Property(x => x.Status).IsRequired().HasMaxLength(30);
            b.Property(x => x.Message).HasMaxLength(PromotionItem.MaxMessageLength);
            b.Property(x => x.NewBranch).HasMaxLength(PromotionItem.MaxBranchLength);
            b.Property(x => x.ConflictFiles).HasMaxLength(PromotionItem.MaxFilesLength);
            b.Property(x => x.PullRequestUrl).HasMaxLength(PromotionItem.MaxUrlLength);
            b.Property(x => x.RowVersion).IsRowVersion();
            b.HasIndex(x => new { x.BatchId, x.Position });
            b.HasIndex(x => new { x.Status, x.WorkerId });
            b.HasIndex(x => new { x.CardNumber, x.RepositoryId, x.TargetBranch });
        });

        // Handover nasce público. O default no banco garante que os registros já existentes
        // permaneçam públicos após a criação da coluna, até serem alterados manualmente.
        modelBuilder.Entity<HandoverRegister>()
            .Property(x => x.IsPublic)
            .HasDefaultValue(true);

        // Um registro por card (root cause/descrição únicos para todos os repositórios).
        modelBuilder.Entity<PullRequestRegister>(b =>
        {
            b.Property(x => x.CardNumber).HasMaxLength(PullRequestRegister.MaxCardNumberLength);
            b.HasIndex(x => x.CardNumber).IsUnique();
            b.HasMany(x => x.GithubPullRequests)
                .WithOne(x => x.PullRequestRegister)
                .HasForeignKey(x => x.PullRequestRegisterId)
                .OnDelete(DeleteBehavior.Cascade);
            b.Navigation(x => x.GithubPullRequests).HasField("_githubPullRequests");
        });

        modelBuilder.Entity<PullRequestGithub>(b =>
        {
            b.ToTable("PullRequestsGithub");
            b.Property(x => x.CardNumber).HasMaxLength(PullRequestRegister.MaxCardNumberLength);
            b.Property(x => x.RepositoryId).HasMaxLength(PullRequestGithub.MaxRepositoryIdLength);
            b.Property(x => x.BranchPrefix).HasMaxLength(PullRequestGithub.MaxBranchPrefixLength);
            b.Property(x => x.BranchName).HasMaxLength(PullRequestGithub.MaxBranchNameLength);
            b.Property(x => x.TargetBranch).HasMaxLength(PullRequestGithub.MaxBranchNameLength);
            b.Property(x => x.Url).HasMaxLength(PullRequestGithub.MaxUrlLength);
            b.Property(x => x.Title).HasMaxLength(PullRequestGithub.MaxTitleLength);
            b.Property(x => x.Status).HasMaxLength(PullRequestGithub.MaxStatusLength);
            b.HasIndex(x => x.CardNumber);
            b.HasIndex(x => new { x.RepositoryId, x.GithubPrNumber }).IsUnique();
        });

        // Plugins de uso pessoal: um registro por usuário x plugin. O plugin é soft delete,
        // então não há cascade físico — os dados do usuário ficam (e só deixam de ser lidos).
        // 0086: xmin como token de concorrência do PATCH das configurações (coluna de sistema — a migração não cria nada).
        modelBuilder.Entity<PluginConfiguration>()
            .Property(x => x.Version)
            .IsRowVersion();

        // 0086: histórico das alterações por chave (quem, quando, antes → depois; segredo mascarado).
        modelBuilder.Entity<PluginSettingChange>(b =>
        {
            b.ToTable("PluginSettingChanges");
            b.HasKey(x => x.Id);
            b.Property(x => x.Key).IsRequired().HasMaxLength(PluginSettingChange.MaxKeyLength);
            b.Property(x => x.OldValue).HasColumnType("text");
            b.Property(x => x.NewValue).HasColumnType("text");
            b.Property(x => x.ChangedBy).HasMaxLength(PluginSettingChange.MaxChangedByLength);
            b.HasIndex(x => new { x.PluginId, x.Key, x.ChangedAt });
            b.HasIndex(x => x.ChangedAt);
        });

        // 0120: gasto do tradutor por mês (upsert atômico em TranslationUsageStore).
        modelBuilder.Entity<TranslationUsage>(b =>
        {
            b.ToTable("TranslationUsage");
            b.HasKey(x => x.Month);
            b.Property(x => x.Month).HasMaxLength(TranslationUsage.MonthLength);
        });

        // 0122: grupos do Teams, modelos de mensagem e histórico dos envios.
        modelBuilder.Entity<TeamsGroup>(b =>
        {
            b.ToTable("TeamsGroups");
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).HasMaxLength(TeamsGroup.NameMax);
            b.Property(x => x.Description).HasMaxLength(TeamsGroup.DescriptionMax);
            b.Property(x => x.WebhookUrl).HasMaxLength(TeamsGroup.WebhookMax);
            b.Property(x => x.CreatedByName).HasMaxLength(200);
            b.Property(x => x.UpdatedByName).HasMaxLength(200);
            b.Property(x => x.LastError).HasMaxLength(TeamsGroup.ErrorMax);
            b.HasIndex(x => x.IsDeleted);
        });
        modelBuilder.Entity<TeamsMessageTemplate>(b =>
        {
            b.ToTable("TeamsMessageTemplates");
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).HasMaxLength(TeamsMessageTemplate.NameMax);
            b.Property(x => x.Description).HasMaxLength(TeamsGroup.DescriptionMax);
            b.Property(x => x.Title).HasMaxLength(TeamsMessageTemplate.TitleMax);
            b.Property(x => x.Body).HasMaxLength(TeamsMessageTemplate.BodyMax);
            b.Property(x => x.ButtonText).HasMaxLength(TeamsMessageTemplate.ButtonMax);
            b.Property(x => x.ButtonUrl).HasMaxLength(TeamsMessageTemplate.UrlMax);
            b.Property(x => x.TitleColor).HasMaxLength(20);
            b.Property(x => x.CreatedByName).HasMaxLength(200);
            b.Property(x => x.UpdatedByName).HasMaxLength(200);
        });
        modelBuilder.Entity<TeamsMessageLog>(b =>
        {
            b.ToTable("TeamsMessageLogs");
            b.HasKey(x => x.Id);
            b.Property(x => x.GroupName).HasMaxLength(TeamsGroup.NameMax);
            b.Property(x => x.TemplateKey).HasMaxLength(40);
            b.Property(x => x.TemplateName).HasMaxLength(TeamsMessageTemplate.NameMax);
            b.Property(x => x.Title).HasMaxLength(TeamsMessageTemplate.TitleMax);
            b.Property(x => x.CardNumber).HasMaxLength(40);
            b.Property(x => x.SentByName).HasMaxLength(200);
            b.Property(x => x.Error).HasMaxLength(TeamsGroup.ErrorMax);
            b.HasIndex(x => new { x.GroupId, x.SentAt });
            b.HasIndex(x => new { x.CardNumber, x.SentAt });
        });

        modelBuilder.Entity<Plugin>()
            .Property(x => x.IsPersonal)
            .HasDefaultValue(false);

        modelBuilder.Entity<Plugin>()
            .Property(x => x.IsOptional)
            .HasDefaultValue(false);

        modelBuilder.Entity<Plugin>()
            .Property(x => x.PersonalFields)
            .HasColumnType("text");

        modelBuilder.Entity<UserPluginConfiguration>(b =>
        {
            b.ToTable("UserPluginConfigurations");
            b.Property(x => x.Options).HasColumnType("text");
            b.HasIndex(x => new { x.PluginId, x.UserExternalId }).IsUnique();
            b.HasIndex(x => x.UserExternalId);
            b.HasOne(x => x.Plugin)
                .WithMany()
                .HasForeignKey(x => x.PluginId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}



