using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using cliqx.auth.api.Models.Identity;
using cliqx.auth.api.Security;
using ProSales.Repository.Contexts;
using Microsoft.OpenApi;
using System.Reflection;
using Services;
using cliqx.auth.api.Services.Application;
using Microsoft.Extensions.DependencyInjection.Extensions;



var builder = WebApplication.CreateBuilder(args);

// Segredos de produção (0016): um único secret JSON por serviço no Secret Manager, montado pelo
// Cloud Run como arquivo (cabe na cota grátis). Tem precedência sobre appsettings e variáveis de
// ambiente; ausente no dev. SECRETS_FILE permite outro caminho (testes locais).
var secretsFile = Environment.GetEnvironmentVariable("SECRETS_FILE") ?? "/secrets/appsettings.secrets.json";
builder.Configuration.AddJsonFile(secretsFile, optional: true, reloadOnChange: false);

// Chaves dos tokens vêm da configuração (0016); falha no startup se faltarem.
Settings.Configure(builder.Configuration);
// 0130: chaveiro (kid) para o token da web e as chaves de acesso; sem configuração nova, k1 derivada do Auth:Secret.
SigningKeys.Configure(builder.Configuration);
InternalCalls.Configure(builder.Configuration);

// PostgreSQL (feature 0014), tabelas no schema "auth". A chave é nova de propósito: a versão
// anterior (SQL Server) lia "DefaultConnection", então as duas convivem durante a virada/rollback.
var connetionString = builder.Configuration.GetConnectionString("AuthDatabase");

builder.Services.AddDbContext<DefaultContext>(x =>
    // Banco remoto (MonsterASP) via internet pública: habilita retry em falhas transitórias.
    x.UseNpgsql(connetionString, npgsql => npgsql
        .MigrationsHistoryTable("__EFMigrationsHistory", DefaultContext.Schema)
        .EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(10), errorCodesToAdd: null))
);

builder.Services.AddCors(options =>
                {
                    options.AddPolicy("CorsPolicy", builder => builder
                    .AllowAnyOrigin()
                    .AllowAnyMethod()
                    .AllowAnyHeader());
                });

builder.Services.AddAutoMapper(typeof(Program));

builder.Services.AddControllers().AddJsonOptions(x =>
                x.JsonSerializerOptions.ReferenceHandler = ReferenceHandler.IgnoreCycles);

builder.Services.AddMyDependencyGroup();

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo { Title = "Cime Auth", Version = "v1" });
    var xmlFile = $"{Assembly.GetExecutingAssembly().GetName().Name}.xml";
    var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
    c.IncludeXmlComments(xmlPath);
});

builder.Services.AddIdentity<User, Role>(options =>
            {
                options.SignIn.RequireConfirmedEmail = true;
                options.Password.RequireDigit = false;
                options.Password.RequireNonAlphanumeric = true;
                options.Password.RequireLowercase = true;
                options.Password.RequireUppercase = true;
                options.Password.RequiredLength = 8;
                options.User.RequireUniqueEmail = true;
                options.SignIn.RequireConfirmedAccount = true;
                // 0125: schema v3 = tabela de passkeys (entrar com biometria).
                options.Stores.SchemaVersion = IdentitySchemaVersions.Version3;

            })
            .AddRoles<Role>()
            .AddEntityFrameworkStores<DefaultContext>()
            .AddRoleValidator<RoleValidator<Role>>()
            .AddRoleManager<RoleManager<Role>>()
            .AddSignInManager<SignInManager<User>>()
            .AddDefaultTokenProviders();


// 0125: passkeys. RP ID e origens do front vêm da configuração "Passkeys" — o front é de outra origem que a auth,
// então a origem é conferida contra a lista (o padrão do Identity compararia com o host desta API).
var passkeySettings = builder.Configuration.GetSection(PasskeySettings.Section).Get<PasskeySettings>() ?? new PasskeySettings();
builder.Services.AddSingleton(passkeySettings);
builder.Services.Configure<IdentityPasskeyOptions>(options =>
{
    options.ServerDomain = passkeySettings.ServerDomain;
    options.UserVerificationRequirement = "required";
    options.ResidentKeyRequirement = "required";
    options.AuthenticatorAttachment = "platform";
    options.ValidateOrigin = ctx => ValueTask.FromResult(passkeySettings.IsAllowedOrigin(ctx.Origin, ctx.CrossOrigin));
});
builder.Services.TryAddScoped<IPasskeyHandler<User>, PasskeyHandler<User>>();

builder.Services.AddAuthentication(
                x =>
                    {
                        x.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                        x.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
                    }
            )
                .AddJwtBearer(opt =>
                {
                    opt.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuerSigningKey = true,
                        // 0130: pelo kid do cabeçalho (chaveiro); sem kid = token antigo, assinado com o Auth:Secret cru.
                        IssuerSigningKeyResolver = (_, _, kid, _) => SigningKeys.Resolve(kid),
                        ValidateIssuer = false,
                        ValidateAudience = false
                    };
                    // Só o token da web (Bearer) entra aqui; chave de acesso (x-api-key) é da API principal.
                    opt.Events = new JwtBearerEvents
                    {
                        OnTokenValidated = ctx =>
                        {
                            if (ctx.Principal?.FindFirst("tokenType")?.Value == "x-api-key")
                                ctx.Fail("Chave de acesso não vale como login da web.");
                            return Task.CompletedTask;
                        }
                    };
                });

builder.Services.AddAuthentication(x =>
        {
            x.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            x.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
        });

builder.Services.AddAuthorization(auth =>
{
    auth.AddPolicy("Bearer", new AuthorizationPolicyBuilder()
        .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
        .RequireAuthenticatedUser().Build());
});

builder.Services.AddMvc(options =>
    {
        var policy = new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .Build();
        options.Filters.Add(new AuthorizeFilter(policy));
    }).AddNewtonsoftJson(opt => opt.SerializerSettings.ReferenceLoopHandling = Newtonsoft.Json.ReferenceLoopHandling.Ignore);

// 0130: limite por IP nas rotas anônimas sensíveis (login, código de senha, primeiro acesso) — atrás do proxy do
// Cloud Run o IP é o último salto do X-Forwarded-For (UserService.ClientIp).
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy(AuthRateLimits.Sensitive, http => System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
        ProAuth.Services.Application.UserService.ClientIp(http) ?? "?",
        _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
        {
            PermitLimit = AuthRateLimits.SensitivePerWindow, Window = AuthRateLimits.Window, QueueLimit = 0
        }));
    o.AddPolicy(AuthRateLimits.Login, http => System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
        ProAuth.Services.Application.UserService.ClientIp(http) ?? "?",
        _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
        {
            PermitLimit = AuthRateLimits.LoginPerWindow, Window = AuthRateLimits.Window, QueueLimit = 0
        }));
});

var app = builder.Build();


app.UseSwagger();
app.UseSwaggerUI();

app.MapGet("/", () =>
    {
        using (var scope = app.Services.CreateScope())
        {
            return Results.Ok("Cime Auth Service UP. Environment: " + app.Environment.EnvironmentName);
        }
    }
).AllowAnonymous();

if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

app.UseRateLimiter();

app.UseAuthorization();

app.UseCors("CorsPolicy");

app.MapControllers();

// Migrações fora do startup (0018): o pipeline roda esta mesma imagem com "--migrate" (Cloud Run
// Job) antes de publicar a revisão; se falhar, o deploy não acontece. Subindo normalmente, a auth
// não migra (cold start menor). Localmente: dotnet run -- --migrate.
if (args.Contains("--migrate"))
{
    // Falha => exit 1 na hora (o pipeline para); não depende da exceção "não tratada".
    try
    {
    using (var scope = app.Services.CreateScope())
    {
        var dbContext = scope.ServiceProvider.GetRequiredService<DefaultContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Migrations");
        // Advisory lock (pg_advisory_lock) + falha fatal: evita corrida entre instâncias. O seed
        // (papéis padrão e admin inicial, só com o banco vazio) roda dentro do mesmo lock.
        await MigrationService.ApplyMigrationsAsync(dbContext, logger,
            () => AuthSeeder.SeedAsync(scope.ServiceProvider, logger));
    }
    }
    catch (Exception ex)
    {
        app.Logger.LogCritical(ex, "Falha ao aplicar as migrations/seed.");
        Environment.Exit(1);
    }
    return;
}

app.Run();
