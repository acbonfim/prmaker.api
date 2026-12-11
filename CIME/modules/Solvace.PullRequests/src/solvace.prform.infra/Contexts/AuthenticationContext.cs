using Microsoft.EntityFrameworkCore;
using solvace.prform.domain.Entities;
using solvace.prform.domain.Entities.User;
using solvace.prform.domain.Entities.Usage;
using solvace.prform.domain.Entities.Security;

namespace solvace.prform.Infra.Contexts;

/// <summary>
/// Leitura (somente) dos usuários da autenticação: nome e departamento pelo ExternalId, e o histórico de logins (0079).
/// Banco da Cime.Auth (PostgreSQL, schema "auth", feature 0014). Sem migrações aqui: o schema é da auth.
/// 0130: também as chaves de acesso (conferidas a cada uso; as do executor/execução/Claude Code são gravadas aqui), o uso
/// das chaves antigas e as configurações de segurança — mesmas tabelas da migração AccessKeys0130 da auth.
/// </summary>
public class AuthenticationContext(DbContextOptions<AuthenticationContext> options) : DbContext(options)
{
    public const string Schema = "auth";

    public DbSet<User> Users { get; set; }
    /// <summary>Tentativas de login gravadas pela Cime.Auth (0079).</summary>
    public DbSet<LoginEventRecord> LoginEvents { get; set; }
    public DbSet<AccessKeyRecord> AccessKeys { get; set; }
    public DbSet<LegacyKeyUsageRecord> LegacyKeyUsages { get; set; }
    public DbSet<SecuritySettingsRecord> SecuritySettings { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<User>().ToTable("AspNetUsers", Schema);
        modelBuilder.Entity<LoginEventRecord>(b =>
        {
            b.ToTable("LoginEvents", Schema);
            b.HasKey(x => x.Id);
        });
        modelBuilder.Entity<AccessKeyRecord>(b =>
        {
            b.ToTable("AccessKeys", Schema);
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
        });
        modelBuilder.Entity<LegacyKeyUsageRecord>(b =>
        {
            b.ToTable("LegacyKeyUsages", Schema);
            b.HasKey(x => x.Id);
        });
        modelBuilder.Entity<SecuritySettingsRecord>(b =>
        {
            b.ToTable("SecuritySettings", Schema);
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
        });
    }
}



