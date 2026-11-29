using MLMConquerorGlobalEdition.SharedKernel.Server.Hosting;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SharedKernel.Server.Middleware;
using System.Security.Cryptography;
using AspNetCoreRateLimit;
using Hangfire;
using Hangfire.Dashboard;
using MediatR;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using Hangfire.InMemory;
using MLMConquerorGlobalEdition.BizCenter.Infrastructure;
using MLMConquerorGlobalEdition.BizCenter.Jobs;
using MLMConquerorGlobalEdition.BizCenter.Middleware;
using MLMConquerorGlobalEdition.BizCenter.Services;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services;
using MLMConquerorGlobalEdition.Repository.Services.Ranks;
using MLMConquerorGlobalEdition.Repository.Seeders;
using FluentValidation;
using FluentValidation.AspNetCore;
using MLMConquerorGlobalEdition.SharedKernel.Server.Behaviors;
using MLMConquerorGlobalEdition.SharedKernel.Server.Configuration;
using MLMConquerorGlobalEdition.SharedKernel.Configuration;
using MLMConquerorGlobalEdition.SharedKernel.Logging;
using ICacheService             = MLMConquerorGlobalEdition.SharedKernel.Interfaces.ICacheService;
using IPushNotificationService  = MLMConquerorGlobalEdition.SharedKernel.Interfaces.IPushNotificationService;
using CacheService              = MLMConquerorGlobalEdition.SharedKernel.Server.Services.CacheService;
using IErrorTrackingService     = MLMConquerorGlobalEdition.SharedKernel.Interfaces.IErrorTrackingService;

using MLMConquerorGlobalEdition.Repository.Services.Payout;
using MLMConquerorGlobalEdition.Notifications;
using MLMConquerorGlobalEdition.Repository.Jobs;

var builder = WebApplication.CreateBuilder(args);
// Secretos de AWS Secrets Manager (lista SecretosAws:Secretos de este servicio). Va antes que
// cualquier cosa que lea la configuracion: si falta uno, el servicio no arranca.
builder.Configuration.AddSecretosDeAws();

builder.Logging.AddPiiMaskingConsole();

// La base es SQL Server con intercalación que no distingue mayúsculas: los grids filtran sin LOWER(), con índice.
MLMConquerorGlobalEdition.Repository.Grid.GridQueryableExtensions.BaseSinDistincionDeMayusculas = true;
// El total de cada lectura de grid se cuenta una vez por combinacion de filtros y dura 60 s: paginar no recuenta.
MLMConquerorGlobalEdition.Repository.Grid.GridQueryableExtensions.DuracionDeTotalesEnCache = TimeSpan.FromSeconds(60);

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));

// Identity is needed here because the BizCenter Profile page lets the member
// change their own email and password (handled in-process via UserManager,
// audit-logged to MemberCredentialChangeLogs). Mirrors the AdminAPI setup.
builder.Services.AddIdentityCore<MLMConquerorGlobalEdition.Repository.Identity.ApplicationUser>(options =>
{
    options.Password.RequiredLength         = 8;
    options.Password.RequireDigit           = true;
    options.Password.RequireUppercase       = true;
    options.Password.RequireNonAlphanumeric = false;
    options.User.RequireUniqueEmail         = true;
})
.AddRoles<IdentityRole>()
.AddEntityFrameworkStores<AppDbContext>()
.AddDefaultTokenProviders();

// Aquí no sale ningún correo con enlace, pero la Identity es la misma que la de SignupAPI: dejar
// este anfitrión con el día entero por defecto sería tener dos vigencias distintas para el mismo
// proveedor de tokens. Ver EmailLinkLifetime.
builder.Services.AddEmailLinkTokenLifetime(builder.Configuration);

// Order matters: Validation runs first, then error handling wraps the handler.
builder.Services.AddMediatR(cfg =>
{
    cfg.RegisterServicesFromAssembly(typeof(Program).Assembly);
    cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
    cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(ErrorHandlingBehavior<,>));
});

// Auto-register all FluentValidation validators in this assembly
builder.Services.AddValidatorsFromAssembly(typeof(Program).Assembly);
// Run DTO-level validators automatically on every model-binding (defense-in-depth
// against injection / oversize payloads BEFORE handlers execute).
builder.Services.AddFluentValidationAutoValidation();

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();
// La comprobación de propiedad de las rutas que llevan un {memberId} ajeno en la URL. Ver
// DownlineGuard: la regla sigue siendo CallerIdentity.CanActOnMember, con la descendencia del que
// llama como sujeto añadido para las pantallas que recorren el árbol hacia abajo.
builder.Services.AddScoped<IDownlineGuard, DownlineGuard>();
// Candado de fondos por miembro (sp_getapplock), el mismo de Billing: distribuir y transferir tokens
// no se cruzan entre sí ni con la emisión de una compra.
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Funds.IMemberFundsGate,
                           MLMConquerorGlobalEdition.Repository.Services.Funds.SqlServerMemberFundsGate>();
// Registers all rank services in one call:
//   IEnrollmentTeamPointsService, IPersonalCustomerPointsService,
//   IRankQualificationService, IRankComputationService.
// EnrollmentTeamService now depends on IEnrollmentTeamPointsService so this
// call must precede the EnrollmentTeamService registration.
builder.Services.AddRankServices();
MLMConquerorGlobalEdition.Repository.Services.Teams.PlacementServicesRegistration.AddPlacementServices(builder.Services);
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Teams.IDualTreeNodeService,
                            MLMConquerorGlobalEdition.Repository.Services.Teams.DualTreeNodeService>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Teams.IEnrollmentTeamService,
                            MLMConquerorGlobalEdition.Repository.Services.Teams.EnrollmentTeamService>();
// «Calificado»: un solo servicio. La anualidad pagada es el estado de cuota anual al día.
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Teams.IAnnualFeeStatus,
                            MLMConquerorGlobalEdition.Repository.Services.AnnualFee.BillingStateAnnualFeeStatus>();
// Tarjeta de la cuota anual: resumen y preferencia. El pago lo hace Billing.
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.AnnualFee.IAnnualFeeOverviewService,
                            MLMConquerorGlobalEdition.Repository.Services.AnnualFee.AnnualFeeOverviewService>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Teams.IQualificationService,
                            MLMConquerorGlobalEdition.Repository.Services.Teams.QualificationService>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Teams.IDualTeamService,
                            MLMConquerorGlobalEdition.Repository.Services.Teams.DualTeamService>();

// El recalculador de piernas por ruta (DualTeamPointsRecalculator) se retiro; las piernas se
// mantienen de forma incremental en DualTeamNodes y LegPointMaintenance.
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Commissions.ICommissionsService,
                            MLMConquerorGlobalEdition.Repository.Services.Commissions.CommissionsService>();

builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Commissions.IDailyResidualReportService,
                            MLMConquerorGlobalEdition.Repository.Services.Commissions.DailyResidualReportService>();
// Foto diaria de puntos (45 dias): historial del Daily Residual y selector de dia de los arboles.
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Commissions.IDailyPointsHistoryService,
                            MLMConquerorGlobalEdition.Repository.Services.Commissions.DailyPointsHistoryService>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Teams.IEnrollmentActivityService,
                            MLMConquerorGlobalEdition.Repository.Services.Teams.EnrollmentActivityService>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Teams.ITeamStatusChangesService,
                            MLMConquerorGlobalEdition.Repository.Services.Teams.TeamStatusChangesService>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Loyalty.ILoyaltyPointsService,
                            MLMConquerorGlobalEdition.Repository.Services.Loyalty.LoyaltyPointsService>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Events.ITeamEventRegistrationsService,
                            MLMConquerorGlobalEdition.Repository.Services.Events.TeamEventRegistrationsService>();

// "Mis enlaces": plantillas de appsettings validadas al arrancar. Con una plantilla
// inválida el BizCenter no arranca. Sin sección no hay enlaces, y arranca. Un
// appsettings.{Entorno}.json fusiona la lista POR ÍNDICE (no la sustituye): para cambiarla en un
// entorno hay que repetirla entera.
MLMConquerorGlobalEdition.Repository.Services.Links.MyLinksServiceCollectionExtensions.AddMyLinks(
    builder.Services,
    builder.Configuration
        .GetSection(MLMConquerorGlobalEdition.Repository.Services.Links.MyLinksOptions.SectionName)
        .Get<MLMConquerorGlobalEdition.Repository.Services.Links.MyLinksOptions>()
    ?? new MLMConquerorGlobalEdition.Repository.Services.Links.MyLinksOptions());
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Wallets.IMemberWalletService,
                            MLMConquerorGlobalEdition.Repository.Services.Wallets.MemberWalletService>();

// MemberWalletService da de alta la cuenta en el proveedor cuando el miembro elige o cambia
// su método de cobro, así que necesita los clientes de gateway. Se registran los clientes
// SOLOS (no el pipeline completo de payouts): BizCenter no orquesta pagos ni emite recibos.
builder.Services.AddPayoutGatewayClients();
builder.Services.AddScoped<IS3PresignedUrlService, S3PresignedUrlService>();

// Profile photo upload uses the same S3 bucket the Signup wizard uses for
// checkout screenshots. The credentials lookup mirrors SignupAPI's wiring.
builder.Services.AddSingleton<Amazon.S3.IAmazonS3>(_ =>
{
    var accessKey = builder.Configuration["AWS:Credentials:AccessKey"];
    var secretKey = builder.Configuration["AWS:Credentials:SecretKey"];
    var region    = builder.Configuration["AWS:S3:Region"] ?? "us-east-1";
    if (string.IsNullOrEmpty(accessKey) || string.IsNullOrEmpty(secretKey))
        return new Amazon.S3.AmazonS3Client(Amazon.RegionEndpoint.GetBySystemName(region));
    return new Amazon.S3.AmazonS3Client(accessKey, secretKey, Amazon.RegionEndpoint.GetBySystemName(region));
});
builder.Services.AddScoped<IS3FileService, S3FileService>();
// Certificados de rango: RankEngine los guarda en S3 (o en su disco en desarrollo); se leen y se sirven desde aqui.
builder.Services.AddScoped<ICertificatePdfReader, CertificatePdfReader>();

builder.Services.AddDataProtection();
builder.Services.AddScoped<MLMConquerorGlobalEdition.SharedKernel.Interfaces.IEncryptionService, EncryptionService>();
// La tokenización de tarjeta ya no es de este proyecto: vive en SharedKernel, que es el único sitio
// que alcanzan a la vez BizCenter, SignupAPI y la aplicación de alta. Aquí sigue registrándose la
// implementación simulada porque este alta de tarjeta SÍ recibe el número en el servidor —viene por
// el cuerpo de AddCreditCardCommand—, cosa que el alta de miembro no hace y no debe hacer.
builder.Services.AddScoped<MLMConquerorGlobalEdition.SharedKernel.Billing.ICardTokenizationService,
                            MLMConquerorGlobalEdition.SharedKernel.Billing.SimulatedCardTokenizationService>();
builder.Services.AddSingleton<IDateTimeProvider, DateTimeProvider>();
builder.Services.AddSingleton<MLMConquerorGlobalEdition.SharedKernel.Interfaces.IDateTimeProvider>(
    sp => sp.GetRequiredService<IDateTimeProvider>());
builder.Services.AddSingleton<IErrorTrackingService, ErrorTrackingService>();

// Email/SMS transport — provider selected by Notifications:Email:Provider /
// Notifications:Sms:Provider config. Defaults to Null (log-only) when unset.
// El BizCenter lo necesita para avisar al dueño cuando cambia el correo de la cuenta: el aviso va
// al correo ANTERIOR, el único que quien robó la sesión no controla.
builder.Services.AddNotifications(builder.Configuration);
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Security.ISecurityFactorNotifier,
                           MLMConquerorGlobalEdition.Repository.Services.Security.SecurityFactorNotifier>();

// Cache backend — probe Redis at startup. Cache:Mode controls behavior on
// failure: "Required" (production) → throw, refuse to start with memory
// cache that wouldn't be safe across multiple instances. "Optional" (dev)
// → fall back to in-process memory cache so dev keeps working without
// Redis. CacheBackendInfo is a singleton the /health/cache endpoint reads.
{
    var redisConn = builder.Configuration.GetConnectionString("Redis") ?? "localhost:6379";

    // La cadena puede traer opciones (ssl, password, abortConnect...): en ElastiCache siempre
    // las trae. Se interpreta completa; meterla entera como un solo EndPoint la rompe y el
    // sondeo da Redis por inalcanzable aunque este arriba.
    static StackExchange.Redis.ConfigurationOptions OpcionesRedis(string cadena, int connectTimeout, int? connectRetry = null)
    {
        var opciones = StackExchange.Redis.ConfigurationOptions.Parse(cadena);
        opciones.ConnectTimeout     = connectTimeout;
        opciones.AbortOnConnectFail = false;
        if (connectRetry is int reintentos) opciones.ConnectRetry = reintentos;
        return opciones;
    }
    var mode      = (builder.Configuration["Cache:Mode"] ?? "Optional").Trim();
    var required  = mode.Equals("Required", StringComparison.OrdinalIgnoreCase);

    var redisReachable = false;
    StackExchange.Redis.IConnectionMultiplexer? multiplexer = null;
    try
    {
        multiplexer = StackExchange.Redis.ConnectionMultiplexer.Connect(
            OpcionesRedis(redisConn, connectTimeout: required ? 5000 : 250)); // con TLS (ElastiCache) 250 ms no alcanza;
        redisReachable = multiplexer.IsConnected;
    }
    catch { redisReachable = false; }

    MLMConquerorGlobalEdition.SharedKernel.Services.CacheBackendInfo info;
    if (redisReachable)
    {
        // CacheService.TryClaimOnceAsync necesita una conexión para SET NX: sin ella, la marca de
        // "permiso de step-up ya usado" vale solo dentro de este proceso, y el mismo permiso
        // pasaría una vez por cada instancia del BizCenter. Mismo registro que AdminAPI y
        // SignupAPI.
        //
        // Se abre una conexión propia en vez de reutilizar la del sondeo: aquella lleva
        // ConnectTimeout=250 para no retrasar el arranque cuando Redis no está, demasiado
        // agresivo para una conexión de larga vida.
        multiplexer!.Dispose();
        builder.Services.AddSingleton<StackExchange.Redis.IConnectionMultiplexer>(_ =>
            StackExchange.Redis.ConnectionMultiplexer.Connect(
                OpcionesRedis(redisConn, connectTimeout: 5000, connectRetry: 3)));
        builder.Services.AddStackExchangeRedisCache(o => o.Configuration = redisConn);
        info = new MLMConquerorGlobalEdition.SharedKernel.Services.CacheBackendInfo
        {
            Backend        = "Redis",
            ConnectionHint = redisConn,
            Mode           = required ? "Required" : "Optional"
        };
        Console.WriteLine($"[Cache] Redis reachable at {redisConn} — distributed cache enabled (mode={info.Mode}).");
    }
    else if (required)
    {
        multiplexer?.Dispose();
        throw new InvalidOperationException(
            $"[Cache] Cache:Mode is 'Required' but Redis at '{redisConn}' is unreachable. " +
            "Refusing to start with in-process memory cache.");
    }
    else
    {
        multiplexer?.Dispose();
        builder.Services.AddDistributedMemoryCache();
        info = new MLMConquerorGlobalEdition.SharedKernel.Services.CacheBackendInfo
        {
            Backend        = "Memory",
            ConnectionHint = "in-process",
            Mode           = "Optional"
        };
        Console.WriteLine($"[Cache] Redis unreachable at {redisConn} — falling back to in-process memory cache (mode=Optional).");
    }
    builder.Services.AddSingleton(info);
}
builder.Services.AddSingleton<ICacheService, CacheService>();
// Valida el permiso de step-up con la llave pública. El BizCenter no firma nada: el permiso lo
// emite SignupAPI al verificar el código. Ver StepUpGrant. Singleton porque solo guarda la llave y
// lee IDateTimeProvider, que aquí también es singleton.
builder.Services.AddSingleton<MLMConquerorGlobalEdition.SharedKernel.Server.Security.StepUpGrantValidator>();

builder.Services.AddSingleton<IPushNotificationService, FirebasePushNotificationService>();

builder.Services.AddScoped<MemberStatisticSnapshotJob>();
builder.Services.AddScoped<ExpiredTokenCleanupJob>();
builder.Services.AddScoped<LoyaltyPointsMonthlyRollupJob>();
builder.Services.AddScoped<AutoPlacementJob>();
builder.Services.AddScoped<ApplyDualLegDeltasJob>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Reports.IMemberCountrySnapshotWriter,
                            MLMConquerorGlobalEdition.Repository.Services.Reports.MemberCountrySnapshotWriter>();
builder.Services.AddScoped<MemberCountrySnapshotJob>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Reports.IReportSnapshotWriter,
                            MLMConquerorGlobalEdition.Repository.Services.Reports.ReportSnapshotWriter>();
builder.Services.AddScoped<ReportSnapshotJob>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Reports.IClubRecognitionDetector,
                            MLMConquerorGlobalEdition.Repository.Services.Reports.ClubRecognitionDetector>();
builder.Services.AddScoped<ClubRecognitionJob>();
builder.Services.AddHangfire(cfg =>
{
    cfg.SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
       .UseSimpleAssemblyNameTypeSerializer()
       .UseRecommendedSerializerSettings();

    if (builder.Environment.IsDevelopment())
        cfg.UseInMemoryStorage();
    else
        cfg.UseSqlServerStorage(
            builder.Configuration.GetConnectionString("HangFire")
            ?? builder.Configuration.GetConnectionString("DefaultConnection"));
});
// Restrict this Hangfire server to its own queue so it does not pick up
// jobs whose types live in assemblies this service does not reference.
builder.Services.AddHangfireServer(options =>
{
    options.WorkerCount = builder.Configuration.GetValue("Hangfire:WorkerCount", 5);
    options.Queues = new[] { "bizcenter" };
});

builder.Services.AddControllers();
builder.Services.AddHttpClient("certificates");

// Typed HttpClient for RankEngine on-demand calls (currently just the member
// self-service certificate-generation endpoint). The BaseAddress falls back to
// the canonical dev port (7009) so local environments work without extra config.
{
    var rankEngineBaseUrl = builder.Configuration["Services:RankEngineBaseUrl"]
                            ?? "https://localhost:7009/";
    builder.Services.AddHttpClient("rankengine", c =>
    {
        c.BaseAddress = new Uri(rankEngineBaseUrl);
        c.Timeout     = TimeSpan.FromSeconds(15);
    });
}
builder.Services.AddScoped<IRankEngineClient, RankEngineClient>();

// Cliente de Billing para la compra de tokens. Ver BillingClientRegistration: valida el
// certificado, 90 s, y fuera de Development exige Services:BillingBaseUrl.
builder.Services.AddBillingClient(builder.Configuration, builder.Environment);

var allowedOrigins = builder.Configuration
    .GetSection("Cors:AllowedOrigins")
    .Get<string[]>()
    ?? (builder.Environment.IsDevelopment()
        ? new[] { "https://localhost:7002", "https://localhost:7004" }
        : Array.Empty<string>());

builder.Services.AddCors(options =>
{
    options.AddPolicy("BizCenterPolicy", policy =>
    {
        if (allowedOrigins.Length > 0)
            policy.WithOrigins(allowedOrigins)
                  .AllowAnyHeader()
                  .WithMethods("GET", "POST", "PUT", "DELETE", "PATCH")
                  .AllowCredentials();
    });
});

var publicKeyBase64 = JwtKeyGuard.ValidatePublicKey(builder.Configuration["Jwt:PublicKeyBase64"]);

var rsaValidation = RSA.Create();
rsaValidation.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyBase64), out _);
var jwtValidationKey = new RsaSecurityKey(rsaValidation);

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer           = true,
            ValidateAudience         = true,
            ValidateLifetime         = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer              = builder.Configuration["Jwt:Issuer"],
            ValidAudience            = builder.Configuration["Jwt:Audience"],
            IssuerSigningKey         = jwtValidationKey,
            ClockSkew                = TimeSpan.Zero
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

builder.Services.AddMemoryCache();
builder.Services.Configure<IpRateLimitOptions>(builder.Configuration.GetSection("IpRateLimiting"));
builder.Services.AddSingleton<IIpPolicyStore, MemoryCacheIpPolicyStore>();
builder.Services.AddSingleton<IRateLimitCounterStore, MemoryCacheRateLimitCounterStore>();
builder.Services.AddSingleton<IRateLimitConfiguration, RateLimitConfiguration>();
builder.Services.AddSingleton<IProcessingStrategy, AsyncKeyLockProcessingStrategy>();
builder.Services.AddInMemoryRateLimiting();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo { Title = "MLMConqueror BizCenter API", Version = "v1" });
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name        = "Authorization",
        Type        = SecuritySchemeType.Http,
        Scheme      = "Bearer",
        BearerFormat = "JWT",
        In          = ParameterLocation.Header
    });
    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
            },
            Array.Empty<string>()
        }
    });
});

// Detras del balanceador: IP y esquema reales del cliente.
builder.Services.AddProxyForwardedHeaders(builder.Configuration);

var app = builder.Build();

// Primero de todo: lo que sigue (HSTS, redireccion, limite por IP, auth) ve al cliente real.
app.UseForwardedHeaders();

// Apply pending EF migrations and seed baseline data on startup (idempotent).
using (var scope = app.Services.CreateScope())
{
    var db     = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    await db.Database.MigrateAsync();
    await RankGateSeeder.SeedAsync(db, logger);
}

if (!app.Environment.IsDevelopment())
    app.UseHsts();

app.UseHttpsRedirection();

app.UseMiddleware<SecurityHeadersMiddleware>();

app.UseMiddleware<DomainExceptionMiddleware>();

// Serve uploaded ticket attachments from wwwroot/uploads. The download URL is built
// in GetTicketHandler (origin + FileUrl) and rendered by the SharedComponents
// TicketDetailPage as a regular <a href>.
app.UseStaticFiles();

app.UseCors("BizCenterPolicy");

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

app.UseHangfireDashboard("/hangfire", new DashboardOptions
{
    Authorization = new[] { new HangfireAdminAuthorizationFilter() },
    AppPath       = "/health"
});

// Todos los crons de este servicio van en hora de Nueva York (HoraNuevaYork.Zona, con horario de verano).
// Foto mensual de estadisticas ("la ultima del mes"): 23:30 NY diario, todavia dentro del dia y del mes que retrata;
// asi la ultima foto de cada mes sale de su ultimo dia y no del primero del mes siguiente.
RecurringJob.AddOrUpdate<MemberStatisticSnapshotJob>(
    "member-statistic-snapshot",
    job => job.ExecuteAsync(),
    "30 23 * * *",
    new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona });

// Reportes (Top Countries): foto del dia que cerro (ayer NY). 00:30 NY diario, despues de la medianoche de Nueva York.
RecurringJob.AddOrUpdate<MemberCountrySnapshotJob>(
    "member-country-snapshot",
    job => job.ExecuteAsync(CancellationToken.None),
    "30 0 * * *",
    new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona, QueueName = "bizcenter" });

// Club Recognition: dia que cerro (ayer NY; la primera vez, la carga historica). 00:45 NY diario, 15 minutos despues
// de la foto de paises.
RecurringJob.AddOrUpdate<ClubRecognitionJob>(
    "club-recognition",
    job => job.ExecuteAsync(CancellationToken.None),
    "45 0 * * *",
    new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona, QueueName = "bizcenter" });

// Reportes de ganancias y de rango: foto semanal (como el CSV de los lunes del sistema anterior) de la semana que cerro
// el domingo. Los lunes a las 01:15 NY, despues de Club Recognition.
// Si al arrancar falta la foto de la ultima semana cerrada, se arma una vez.
RecurringJob.AddOrUpdate<ReportSnapshotJob>(
    "report-snapshot",
    job => job.ExecuteAsync(CancellationToken.None),
    "15 1 * * 1",
    new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona, QueueName = "bizcenter" });
BackgroundJob.Enqueue<ReportSnapshotJob>(job => job.ExecuteIfMissingAsync(CancellationToken.None));

RecurringJob.AddOrUpdate<ExpiredTokenCleanupJob>(
    "expired-token-cleanup",
    job => job.ExecuteAsync(),
    "0 1 * * *",                    // 01:00 NY diario: caduca tokens vencidos; sin periodo
    new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona });

RecurringJob.AddOrUpdate<LoyaltyPointsMonthlyRollupJob>(
    "loyalty-points-monthly-rollup",
    job => job.ExecuteAsync(),
    "30 2 1 * *",                   // 02:30 NY el dia 1: desbloquea puntos de lealtad (por pagos cumplidos, sin periodo)
    new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona });

RecurringJob.AddOrUpdate<AutoPlacementJob>(
    "auto-placement",
    job => job.ExecuteAsync(),
    "0 */6 * * *",                  // Cada 6 horas (00, 06, 12, 18 NY); sin periodo
    new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona });

// Las piernas del binario se aplican desde la cola cada minuto.
RecurringJob.AddOrUpdate<ApplyDualLegDeltasJob>(
    "apply-dual-leg-deltas",
    job => job.ExecuteAsync(CancellationToken.None),
    "* * * * *",
    new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona, QueueName = "bizcenter" });

app.MapGet("/health", async (AppDbContext db, CancellationToken ct) =>
{
    var canConnect = await db.Database.CanConnectAsync(ct);
    var status = canConnect ? "Healthy" : "Unhealthy";
    return Results.Ok(new
    {
        service   = "MLMConquerorGlobalEdition.BizCenter",
        status,
        checks    = new { database = canConnect ? "Healthy" : "Unhealthy" },
        timestamp = DateTime.UtcNow
    });
}).AllowAnonymous();

// Cache backend introspection — operations team should monitor this. If
// "backend":"Memory" shows up in production, Redis is down and the API is
// running on per-instance fallback (NOT safe for multi-instance deploys).
app.MapGet("/health/cache", (MLMConquerorGlobalEdition.SharedKernel.Services.CacheBackendInfo info) =>
    Results.Ok(new
    {
        service        = "MLMConquerorGlobalEdition.BizCenter",
        backend        = info.Backend,
        connectionHint = info.ConnectionHint,
        mode           = info.Mode,
        memoryFallback = info.IsMemoryFallback,
        timestamp      = DateTime.UtcNow
    })).AllowAnonymous();

app.Run();
