using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AutoMapper;
using cliqx.auth.api.Dtos;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using cliqx.auth.api.Models.Identity;
using cliqx.auth.api.Models;

namespace ProSales.Repository.Contexts
{
    // 0125: IdentityUserPasskey<int> = tabela "AspNetUserPasskeys" (schema v3 do Identity, ver Program.cs).
    public class DefaultContext : IdentityDbContext<User, Role, int,
    IdentityUserClaim<int>, UserRole, IdentityUserLogin<int>, IdentityRoleClaim<int>, IdentityUserToken<int>,
    IdentityUserPasskey<int>>
    {
        private readonly IMapper _mapper;

        public DefaultContext(DbContextOptions<DefaultContext> options,
            IMapper mapper) : base(options)
        {
            _mapper = mapper;
        }

        public DbSet<UserForgetCode> UserForgetCodes { get; set; }
        public DbSet<UserService> UserServices { get; set; }
        public DbSet<MyService> Services { get; set; }
        /// <summary>Tentativas de login (0079).</summary>
        public DbSet<LoginEvent> LoginEvents { get; set; }
        /// <summary>Desafios das cerimônias de passkey, de uso único (0125).</summary>
        public DbSet<PasskeyChallenge> PasskeyChallenges { get; set; }
        /// <summary>Chaves de acesso registradas (0130) — também lidas/gravadas pela API principal.</summary>
        public DbSet<AccessKey> AccessKeys { get; set; }
        /// <summary>Uso de chaves antigas (0130), gravado pela API principal.</summary>
        public DbSet<LegacyKeyUsage> LegacyKeyUsages { get; set; }
        /// <summary>Configurações de segurança das chaves (0130), uma linha.</summary>
        public DbSet<SecuritySettings> SecuritySettings { get; set; }

        /// <summary>Schema do PostgreSQL com todas as tabelas da autenticação (feature 0014).</summary>
        public const string Schema = "auth";

        protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
        {
            // As datas são gravadas com DateTime.Now (horário "de parede", como no datetime2 do SQL
            // Server). No Npgsql, DateTime vira timestamptz por padrão e exige Kind=Utc; aqui fica
            // "timestamp without time zone", que guarda o valor como está. Não grave DateTime.UtcNow
            // nessas colunas: o Npgsql recusa Kind=Utc em timestamp sem fuso.
            configurationBuilder.Properties<DateTime>().HaveColumnType("timestamp without time zone");
            configurationBuilder.Properties<DateTime?>().HaveColumnType("timestamp without time zone");
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.HasDefaultSchema(Schema);

            // 0125: o schema v3 do Identity (passkeys) também limita o tamanho destas colunas, que aqui sempre foram
            // "text". Mantém como estão — a feature só precisa da tabela de passkeys.
            modelBuilder.Entity<IdentityUserToken<int>>(b =>
            {
                b.Property(x => x.LoginProvider).Metadata.SetMaxLength(null);
                b.Property(x => x.Name).Metadata.SetMaxLength(null);
            });
            modelBuilder.Entity<IdentityUserLogin<int>>(b =>
            {
                b.Property(x => x.LoginProvider).Metadata.SetMaxLength(null);
                b.Property(x => x.ProviderKey).Metadata.SetMaxLength(null);
            });
            modelBuilder.Entity<User>().Property(x => x.PhoneNumber).Metadata.SetMaxLength(null);

            // Sem HasData: seeds com Guid.NewGuid()/DateTime.Now/hash aleatório mudavam a cada build e
            // todo "migrations add" gerava UpdateData que resetaria o admin de produção. Papéis padrão e
            // admin inicial agora vêm do AuthSeeder (idempotente, só com o banco vazio).

            modelBuilder.Entity<UserRole>(ur =>
            {
                ur.HasKey(k => new { k.UserId, k.RoleId });

                ur
                .HasOne(x => x.Role)
                .WithMany(r => r.UserRoles)
                .HasForeignKey(fk => fk.RoleId)
                .IsRequired();

                ur
                .HasOne(x => x.User)
                .WithMany(r => r.UserRoles)
                .HasForeignKey(fk => fk.UserId)
                .IsRequired();
            });

            // 0079: histórico de logins (sucesso e falha) para a análise de uso.
            modelBuilder.Entity<LoginEvent>(b =>
            {
                b.ToTable("LoginEvents");
                b.HasKey(x => x.Id);
                b.Property(x => x.UserName).IsRequired().HasMaxLength(LoginEvent.MaxUserNameLength);
                b.Property(x => x.Reason).IsRequired().HasMaxLength(LoginEvent.MaxReasonLength);
                b.Property(x => x.Ip).HasMaxLength(LoginEvent.MaxIpLength);
                b.Property(x => x.UserAgent).HasMaxLength(LoginEvent.MaxUserAgentLength);
                b.HasIndex(x => x.At);
                b.HasIndex(x => new { x.UserExternalId, x.At });
                b.Property(x => x.Method).IsRequired().HasMaxLength(LoginEvent.MaxMethodLength)
                    .HasDefaultValue(LoginEvent.MethodPassword);
                b.Property(x => x.PasskeyId).HasMaxLength(LoginEvent.MaxPasskeyIdLength);
            });

            // 0125: estado das cerimônias de passkey (a auth não usa cookie; o front é de outra origem).
            modelBuilder.Entity<PasskeyChallenge>(b =>
            {
                b.ToTable("PasskeyChallenges");
                b.HasKey(x => x.Id);
                b.Property(x => x.Kind).IsRequired().HasMaxLength(PasskeyChallenge.MaxKindLength);
                b.Property(x => x.State).IsRequired();
                b.HasIndex(x => x.ExpiresAt);
            });

            // 0130: chaves de acesso. Tamanhos e índices iguais ao mapeamento da API principal (AuthenticationContext).
            modelBuilder.Entity<AccessKey>(b =>
            {
                b.ToTable("AccessKeys");
                b.HasKey(x => x.Id);
                b.Property(x => x.Id).ValueGeneratedNever();
                b.Property(x => x.UserName).IsRequired().HasMaxLength(256);
                b.Property(x => x.Kind).IsRequired().HasMaxLength(20);
                b.Property(x => x.Name).IsRequired().HasMaxLength(AccessKey.MaxNameLength);
                b.Property(x => x.Scopes).IsRequired().HasMaxLength(100);
                b.Property(x => x.CreatedIp).HasMaxLength(64);
                b.Property(x => x.LastUsedIp).HasMaxLength(64);
                b.Property(x => x.LastUsedOrigin).HasMaxLength(20);
                b.Property(x => x.RevokedBy).HasMaxLength(256);
                b.Property(x => x.RevokeReason).HasMaxLength(200);
                b.Property(x => x.Machine).HasMaxLength(200);
                b.Property(x => x.ClientId).HasMaxLength(1000);
                b.HasIndex(x => new { x.UserId, x.Kind });
                b.HasIndex(x => x.WorkerId);
                b.HasIndex(x => x.RequestId);
                b.HasIndex(x => x.ExpiresAt);
            });

            modelBuilder.Entity<LegacyKeyUsage>(b =>
            {
                b.ToTable("LegacyKeyUsages");
                b.HasKey(x => x.Id);
                b.Property(x => x.TokenHash).IsRequired().HasMaxLength(64);
                b.Property(x => x.Kind).IsRequired().HasMaxLength(20);
                b.Property(x => x.Origin).IsRequired().HasMaxLength(20);
                b.Property(x => x.UserName).HasMaxLength(256);
                b.Property(x => x.LastIp).HasMaxLength(64);
                b.Property(x => x.UserAgent).HasMaxLength(300);
                b.HasIndex(x => new { x.TokenHash, x.Origin }).IsUnique();
                b.HasIndex(x => x.LastSeenAt);
            });

            modelBuilder.Entity<SecuritySettings>(b =>
            {
                b.ToTable("SecuritySettings");
                b.HasKey(x => x.Id);
                b.Property(x => x.Id).ValueGeneratedNever();
                b.Property(x => x.UpdatedBy).HasMaxLength(256);
            });

            modelBuilder.Entity<UserService>(us =>
            {
                us.HasKey(k => new { k.ServiceId, k.UserId });

                us
                .HasOne(x => x.Service)
                .WithMany(r => r.UserServices)
                .HasForeignKey(fk => fk.ServiceId)
                .IsRequired();

                us
                .HasOne(x => x.User)
                .WithMany(r => r.UserServices)
                .HasForeignKey(fk => fk.UserId)
                .IsRequired();
            });
        }
    }


}