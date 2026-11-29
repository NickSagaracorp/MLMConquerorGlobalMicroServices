using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SharedKernel.Server.Hosting;
using MLMConquerorGlobalEdition.SharedKernel.Server.Middleware;
using System.Text;
using AspNetCoreRateLimit;
using Hangfire;
using Hangfire.SqlServer;
using MediatR;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using System.Security.Cryptography;
using MLMConquerorGlobalEdition.SharedKernel.Configuration;
using Microsoft.OpenApi.Models;
using MLMConquerorGlobalEdition.CommissionEngine.Jobs;
using MLMConquerorGlobalEdition.CommissionEngine.Middleware;
using MLMConquerorGlobalEdition.CommissionEngine.Services;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services;
using MLMConquerorGlobalEdition.SharedKernel.Server.Behaviors;
using ICacheService = MLMConquerorGlobalEdition.SharedKernel.Interfaces.ICacheService;
using IPushNotificationService = MLMConquerorGlobalEdition.SharedKernel.Interfaces.IPushNotificationService;
using CacheService = MLMConquerorGlobalEdition.SharedKernel.Server.Services.CacheService;
using IErrorTrackingService = MLMConquerorGlobalEdition.SharedKernel.Interfaces.IErrorTrackingService;

var builder = WebApplication.CreateBuilder(args);
// Secretos de AWS Secrets Manager (lista SecretosAws:Secretos de este servicio). Va antes que
// cualquier cosa que lea la configuracion: si falta uno, el servicio no arranca.
builder.Configuration.AddSecretosDeAws();

// DbContext
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));

// MediatR — scans all handlers in this assembly + error-handling pipeline behavior
builder.Services.AddMediatR(cfg =>
{
    cfg.RegisterServicesFromAssembly(typeof(Program).Assembly);
    cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(ErrorHandlingBehavior<,>));
});


// Services
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();
builder.Services.AddSingleton<IDateTimeProvider, DateTimeProvider>();
builder.Services.AddSingleton<MLMConquerorGlobalEdition.SharedKernel.Interfaces.IDateTimeProvider>(
    sp => sp.GetRequiredService<IDateTimeProvider>());

// Error Tracking — singleton; uses IServiceScopeFactory for isolated DB writes
builder.Services.AddSingleton<IErrorTrackingService, ErrorTrackingService>();

builder.Services.AddStackExchangeRedisCache(options =>
{
    options.Configuration = builder.Configuration.GetConnectionString("Redis")
        ?? "localhost:6379";
});
builder.Services.AddSingleton<ICacheService, CacheService>();

builder.Services.AddSingleton<IPushNotificationService, FirebasePushNotificationService>();

// El residual diario paga por el rango actual calificado: la calificacion de rango (con la carga en bloque).
MLMConquerorGlobalEdition.Repository.Services.Ranks.RankServicesRegistration.AddRankServices(builder.Services);

// HangFire job classes (scoped so they can inject DbContext / IMediator)
builder.Services.AddScoped<DailyResidualJob>();
// El recurrente "daily-residual" se registra con la interfaz de Repository (ver IDailyResidualJob).
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Jobs.IDailyResidualJob, DailyResidualJob>();
builder.Services.AddScoped<DailyResidualConsolidationJob>();
builder.Services.AddScoped<BoostBonusJob>();
builder.Services.AddScoped<BoostBonusSweepJob>();
builder.Services.AddScoped<PresidentialBonusJob>();
builder.Services.AddScoped<CarBonusJob>();
builder.Services.AddScoped<CarBonusSweepJob>();

// HangFire
var hangfireConn = builder.Configuration.GetConnectionString("DefaultConnection")!;
builder.Services.AddHangfire(config => config
    .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
    .UseSimpleAssemblyNameTypeSerializer()
    .UseRecommendedSerializerSettings()
    .UseSqlServerStorage(hangfireConn, new SqlServerStorageOptions
    {
        CommandBatchMaxTimeout = TimeSpan.FromMinutes(5),
        SlidingInvisibilityTimeout = TimeSpan.FromMinutes(5),
        QueuePollInterval = TimeSpan.Zero,
        UseRecommendedIsolationLevel = true,
        DisableGlobalLocks = true
    }));
// Restrict this Hangfire server to its own queue so it does not pick up
// jobs whose types live in assemblies this service does not reference.
builder.Services.AddHangfireServer(options =>
{
    options.WorkerCount = builder.Configuration.GetValue<int>("Hangfire:WorkerCount", 5);
    options.Queues = new[] { "commissions" };
});

// Controllers
builder.Services.AddControllers();

// JWT Authentication — los tokens los firman SignupAPI y AdminAPI con RSA/RS256. Este
// servicio solo los valida, con la llave pública del mismo par, igual que el resto.
//
// Hasta 2026-08-28 aquí se construía una SymmetricSecurityKey (HMAC) sobre "Jwt:Key", que
// además nunca se configuró: su valor seguía siendo el placeholder del andamiaje. Una
// llave HMAC no puede verificar una firma RSA, así que todo endpoint [Authorize] de este
// servicio rechazaba cualquier token legítimo con IDX10517. La audiencia también estaba
// mal escrita ("MLMConquerorGlobalEditionClients", sin el punto).
var publicKeyBase64 = JwtKeyGuard.ValidatePublicKey(builder.Configuration["Jwt:PublicKeyBase64"]);

var rsaValidation = RSA.Create();
rsaValidation.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyBase64), out _);
var jwtValidationKey = new RsaSecurityKey(rsaValidation);

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"],
            ValidAudience = builder.Configuration["Jwt:Audience"],
            IssuerSigningKey = jwtValidationKey,
            ClockSkew = TimeSpan.Zero
        };

        // Segundo cinturón, detrás de la audiencia: un token que lleve el claim de propósito es
        // un reto de 2FA sin verificar y no autoriza nada. Ver ChallengeAudience.
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = ctx =>
            {
                if (ChallengeAudience.CarriesPurpose(ctx.Principal!.Claims))
                    ctx.Fail("Un reto de 2FA no autoriza: falta completar el segundo factor.");
                return Task.CompletedTask;
            }
        };
    });

builder.Services.AddAuthorization();

// Rate Limiting
builder.Services.AddMemoryCache();
builder.Services.Configure<IpRateLimitOptions>(builder.Configuration.GetSection("IpRateLimiting"));
builder.Services.AddSingleton<IIpPolicyStore, MemoryCacheIpPolicyStore>();
builder.Services.AddSingleton<IRateLimitCounterStore, MemoryCacheRateLimitCounterStore>();
builder.Services.AddSingleton<IRateLimitConfiguration, RateLimitConfiguration>();
builder.Services.AddSingleton<IProcessingStrategy, AsyncKeyLockProcessingStrategy>();
builder.Services.AddInMemoryRateLimiting();

// Swagger
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo { Title = "MLMConqueror CommissionEngine API", Version = "v1" });
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "Bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header
    });
    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme { Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" } },
            Array.Empty<string>()
        }
    });
});

// Detras del balanceador: IP y esquema reales del cliente.
builder.Services.AddProxyForwardedHeaders(builder.Configuration);

var app = builder.Build();

// Primero de todo: lo que sigue (HSTS, redireccion, limite por IP, auth) ve al cliente real.
app.UseForwardedHeaders();

// Apply pending EF migrations automatically on startup (idempotent).
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.MigrateAsync();
}

app.UseMiddleware<DomainExceptionMiddleware>();
app.UseSwagger();
app.UseSwaggerUI();
app.UseIpRateLimiting();
app.UseAuthentication();
app.UseAuthorization();

// Un token de suplantacion marcado de solo lectura no escribe. Va detras de la autorizacion para
// que un 401 o un 403 por rol se contesten antes, y delante de las rutas para que ninguna llegue a
// ejecutarse. Ver ImpersonationScope.
app.UseImpersonationReadOnly();

app.MapControllers();

// Panel de Hangfire con el mismo filtro que el BizCenter: Admin o SuperAdmin (libre solo en Development). Antes no
// tenia filtro en el codigo y dependia de que Hangfire solo admite peticiones locales por defecto.
var dashboardPath = builder.Configuration["Hangfire:DashboardPath"] ?? "/hangfire";
app.UseHangfireDashboard(dashboardPath, new DashboardOptions
{
    Authorization = new[] { new MLMConquerorGlobalEdition.BizCenter.Infrastructure.HangfireAdminAuthorizationFilter() },
    AppPath       = "/health"
});

// Register recurring jobs. Todos en hora de Nueva York (HoraNuevaYork.Zona, con horario de verano): los periodos
// cerrados (dia, semana, mes) se calculan despues de la medianoche de Nueva York del dia siguiente al cierre.
// Cola explicita "commissions" en cada registro (la unica que atiende este servidor), sin depender del atributo [Queue]:
// un trabajo en otra cola no lo toma nadie y Hangfire acaba dandolo por envenenado.
// Con la interfaz de Repository (todos los planificadores cargan su tipo) y la cola explicita: con la clase de
// CommissionEngine, otro servicio que tomaba el turno del planificador fallaba con JobLoadException y el trabajo quedaba
// envenenado (base local: Queue = default, NextExecution vacio).
RecurringJob.AddOrUpdate<MLMConquerorGlobalEdition.Repository.Jobs.IDailyResidualJob>(
    "daily-residual",
    "commissions",
    job => job.ExecuteAsync(CancellationToken.None),
    "30 0 * * *",         // 00:30 NY diario: residual, Matching y Rank Achievement del dia que acaba de cerrar (ayer)
    new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona, QueueName = "commissions" });

RecurringJob.AddOrUpdate<BoostBonusJob>(
    "boost-bonus",
    job => job.ExecuteAsync(CancellationToken.None),
    "0 2 * * 1",          // 02:00 NY los lunes: la semana lunes-domingo que cerro ayer
    new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona, QueueName = "commissions" });

RecurringJob.AddOrUpdate<BoostBonusSweepJob>(
    "boost-bonus-sweep",
    job => job.ExecuteAsync(CancellationToken.None),
    "*/5 * * * *",        // cada 5 minutos: recupera semanas cerradas (NY) que falten
    new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona, QueueName = "commissions" });

RecurringJob.AddOrUpdate<PresidentialBonusJob>(
    "presidential-bonus",
    job => job.ExecuteAsync(CancellationToken.None),
    "0 1 1 * *",          // 01:00 NY el dia 1: el mes que cerro
    new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona, QueueName = "commissions" });

RecurringJob.AddOrUpdate<CarBonusJob>(
    "car-bonus",
    job => job.ExecuteAsync(CancellationToken.None),
    "30 1 1 * *",         // 01:30 NY el dia 1: el mes que cerro
    new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona, QueueName = "commissions" });

RecurringJob.AddOrUpdate<CarBonusSweepJob>(
    "car-bonus-sweep",
    job => job.ExecuteAsync(CancellationToken.None),
    "30 2 * * *",         // 02:30 NY diario: recupera meses cerrados (NY) que falten
    new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona, QueueName = "commissions" });

RecurringJob.AddOrUpdate<DailyResidualConsolidationJob>(
    "daily-residual-consolidation",
    job => job.ExecuteAsync(CancellationToken.None),
    "0 3 * * 1",          // 03:00 NY los lunes: despues del residual del domingo (00:30), consolida lo pendiente
    new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona, QueueName = "commissions" });

app.MapGet("/health", async (AppDbContext db, CancellationToken ct) =>
{
    var canConnect = await db.Database.CanConnectAsync(ct);
    var status = canConnect ? "Healthy" : "Unhealthy";
    return Results.Ok(new
    {
        service   = "MLMConquerorGlobalEdition.CommissionEngine",
        status,
        checks    = new { database = canConnect ? "Healthy" : "Unhealthy" },
        timestamp = DateTime.UtcNow
    });
}).AllowAnonymous();

app.Run();
