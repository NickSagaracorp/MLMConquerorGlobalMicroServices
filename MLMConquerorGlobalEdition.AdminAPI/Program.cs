using MLMConquerorGlobalEdition.SharedKernel.Server.Hosting;
using MLMConquerorGlobalEdition.SharedKernel.Server.Middleware;
using System.Security.Cryptography;
using AspNetCoreRateLimit;
using MediatR;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using MLMConquerorGlobalEdition.AdminAPI.Middleware;
using MLMConquerorGlobalEdition.AdminAPI.Services;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Identity;
using MLMConquerorGlobalEdition.Repository.Services;
using FluentValidation;
using FluentValidation.AspNetCore;
using MLMConquerorGlobalEdition.SharedKernel.Server.Behaviors;
using MLMConquerorGlobalEdition.SharedKernel.Server.Configuration;
using MLMConquerorGlobalEdition.SharedKernel.Configuration;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;
using MLMConquerorGlobalEdition.SharedKernel.Logging;
using MLMConquerorGlobalEdition.Repository.Seeders;
using MLMConquerorGlobalEdition.Repository.Services.Ranks;
using MLMConquerorGlobalEdition.Billing.Extensions;
using MLMConquerorGlobalEdition.Billing.Services.Routing;
using MLMConquerorGlobalEdition.Billing.Services.Recurring.HighVolume;
using ICacheService         = MLMConquerorGlobalEdition.SharedKernel.Interfaces.ICacheService;
using IErrorTrackingService = MLMConquerorGlobalEdition.SharedKernel.Interfaces.IErrorTrackingService;
using ICurrentUserService   = MLMConquerorGlobalEdition.SharedKernel.Interfaces.ICurrentUserService;
using IDateTimeProvider     = MLMConquerorGlobalEdition.SharedKernel.Interfaces.IDateTimeProvider;
using CacheService          = MLMConquerorGlobalEdition.SharedKernel.Server.Services.CacheService;
using MLMConquerorGlobalEdition.Authn;
using MLMConquerorGlobalEdition.Notifications;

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

builder.Services.AddIdentityCore<ApplicationUser>(options =>
{
    options.Password.RequiredLength         = 8;
    options.Password.RequireDigit           = true;
    options.Password.RequireUppercase       = true;
    options.Password.RequireNonAlphanumeric = false;
    options.User.RequireUniqueEmail         = true;
    options.Lockout.MaxFailedAccessAttempts = 5;
    options.Lockout.DefaultLockoutTimeSpan  = TimeSpan.FromMinutes(15);
})
.AddRoles<IdentityRole>()
.AddEntityFrameworkStores<AppDbContext>()
.AddDefaultTokenProviders();

// Aquí no sale ningún correo con enlace, pero la Identity es la misma que la de SignupAPI: dejar
// este anfitrión con el día entero por defecto sería tener dos vigencias distintas para el mismo
// proveedor de tokens. Ver EmailLinkLifetime.
builder.Services.AddEmailLinkTokenLifetime(builder.Configuration);

builder.Services.AddMediatR(cfg =>
{
    cfg.RegisterServicesFromAssemblyContaining<Program>();
    cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
    cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(ErrorHandlingBehavior<,>));
});

builder.Services.AddValidatorsFromAssemblyContaining<Program>();
// Run DTO-level validators automatically on every model-binding (defense-in-depth
// against injection / oversize payloads BEFORE handlers execute).
builder.Services.AddFluentValidationAutoValidation();


builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();
builder.Services.AddRankServices();
MLMConquerorGlobalEdition.Repository.Services.Teams.PlacementServicesRegistration.AddPlacementServices(builder.Services);
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Teams.IDualTreeNodeService,
                            MLMConquerorGlobalEdition.Repository.Services.Teams.DualTreeNodeService>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Teams.IDualTeamService,
                            MLMConquerorGlobalEdition.Repository.Services.Teams.DualTeamService>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Teams.IEnrollmentTeamService,
                            MLMConquerorGlobalEdition.Repository.Services.Teams.EnrollmentTeamService>();
// «Calificado»: un solo servicio. La anualidad no existe todavía.
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Teams.IAnnualFeeStatus,
                            MLMConquerorGlobalEdition.Repository.Services.AnnualFee.BillingStateAnnualFeeStatus>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.AnnualFee.IAnnualFeeOverviewService,
                            MLMConquerorGlobalEdition.Repository.Services.AnnualFee.AnnualFeeOverviewService>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Teams.IQualificationService,
                            MLMConquerorGlobalEdition.Repository.Services.Teams.QualificationService>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Commissions.ICommissionsService,
                            MLMConquerorGlobalEdition.Repository.Services.Commissions.CommissionsService>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Commissions.IDailyResidualReportService,
                            MLMConquerorGlobalEdition.Repository.Services.Commissions.DailyResidualReportService>();
// Foto diaria de puntos (45 dias): historial del Daily Residual y selector de dia de los arboles.
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Commissions.IDailyPointsHistoryService,
                            MLMConquerorGlobalEdition.Repository.Services.Commissions.DailyPointsHistoryService>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Wallets.IMemberWalletService,
                            MLMConquerorGlobalEdition.Repository.Services.Wallets.MemberWalletService>();
// Perfil de miembro del Admin: los mismos servicios que sirven al BizCenter (reportes del equipo,
// y eventos del equipo), llamados con el miembro de la ruta.
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Teams.IEnrollmentActivityService,
                            MLMConquerorGlobalEdition.Repository.Services.Teams.EnrollmentActivityService>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Teams.ITeamStatusChangesService,
                            MLMConquerorGlobalEdition.Repository.Services.Teams.TeamStatusChangesService>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Loyalty.ILoyaltyPointsService,
                            MLMConquerorGlobalEdition.Repository.Services.Loyalty.LoyaltyPointsService>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Events.ITeamEventRegistrationsService,
                            MLMConquerorGlobalEdition.Repository.Services.Events.TeamEventRegistrationsService>();
builder.Services.AddSingleton<IDateTimeProvider, DateTimeProvider>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Reports.IEarningsRankingService,
                            MLMConquerorGlobalEdition.Repository.Services.Reports.EarningsRankingService>();
builder.Services.AddSingleton<MLMConquerorGlobalEdition.AdminAPI.Reports.CsvReportWriter>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Reports.IRankReportService,
                            MLMConquerorGlobalEdition.Repository.Services.Reports.RankReportService>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Reports.IClubRecognitionDetector,
                            MLMConquerorGlobalEdition.Repository.Services.Reports.ClubRecognitionDetector>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Reports.IClubRecognitionReportService,
                            MLMConquerorGlobalEdition.Repository.Services.Reports.ClubRecognitionReportService>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Reports.ITopCountriesReportService,
                            MLMConquerorGlobalEdition.Repository.Services.Reports.TopCountriesReportService>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Reports.IMemberCountrySnapshotWriter,
                            MLMConquerorGlobalEdition.Repository.Services.Reports.MemberCountrySnapshotWriter>();
builder.Services.AddSingleton<IHtmlSanitizerService, HtmlSanitizerService>();

// El recalculador de piernas por ruta (DualTeamPointsRecalculator) se retiro; las piernas se
// mantienen de forma incremental en DualTeamNodes y LegPointMaintenance.

// ── Billing routing + high-volume planner (preview endpoint) ─────────────
// Note: Billing services bind to the sibling `MLMConquerorGlobalEdition.Billing.Services.IDateTimeProvider`
// and `MLMConquerorGlobalEdition.Billing.Services.ICurrentUserService` (separate types from SharedKernel's —
// same simple names, different namespaces), so both must be registered alongside the SharedKernel variants.
// PayoutOrchestrator (and ChargeHandler) take the Billing-local types; AdminAPI's own handlers take SharedKernel's.
builder.Services.AddSingleton<MLMConquerorGlobalEdition.Billing.Services.IDateTimeProvider,
                               MLMConquerorGlobalEdition.Billing.Services.DateTimeProvider>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Billing.Services.ICurrentUserService,
                            MLMConquerorGlobalEdition.Billing.Services.CurrentUserService>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Billing.Services.Routing.ICurrencyConversionService,
                            MLMConquerorGlobalEdition.Billing.Services.Routing.CurrencyConversionService>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Billing.Services.Routing.ICardBrandDetector,
                            MLMConquerorGlobalEdition.Billing.Services.Routing.CardBrandDetector>();
builder.Services.AddScoped<MLMConquerorGlobalEdition.Billing.Services.Routing.IGatewaySplitSelector,
                            MLMConquerorGlobalEdition.Billing.Services.Routing.GatewaySplitSelector>();
// El router lee quién rutea las tarjetas (Billing.CardRouting); la pantalla Gateways lo cambia.
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Billing.ILectorDeRuteoDeTarjeta,
                            MLMConquerorGlobalEdition.Repository.Services.Billing.LectorDeRuteoDeTarjeta>();
builder.Services.AddScoped<IGatewayRouter,
                            MLMConquerorGlobalEdition.Billing.Services.Routing.GatewayRouter>();
builder.Services.AddScoped<IRecurringBillingPlanner, RecurringBillingPlanner>();

// ── Payout gateway abstraction + orchestrator ─────────────────────────────
builder.Services.AddPayoutServices();
// Candado de fondos por miembro (sp_getapplock), el mismo de Billing, el BizCenter y SignupAPI. Ya lo
// registra AddPayoutServices (TryAdd); se declara aquí también porque conceder tokens y ajustar el
// saldo (GrantTokensHandler, UpdateTokenBalanceHandler) lo usan y no deben depender de los pagos.
Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions
    .TryAddScoped<MLMConquerorGlobalEdition.Repository.Services.Funds.IMemberFundsGate,
                  MLMConquerorGlobalEdition.Repository.Services.Funds.SqlServerMemberFundsGate>(builder.Services);

builder.Services.AddSingleton<IErrorTrackingService, ErrorTrackingService>();
// AdminAPI ya NO tiene puerta de entrada: la única que firma tokens aquí es la impersonación
// (StartImpersonationHandler), y el administrador que la usa llegó con un token emitido por
// SignupAPI, que es donde vive el segundo factor.
builder.Services.AddAuthnAccessTokens();
builder.Services.AddScoped<IS3StorageService, S3StorageService>();
// Aviso a los SuperAdmin cuando cambia una dirección de depósito cripto (Parámetros globales).
builder.Services.AddScoped<ICryptoDepositAlertNotifier, CryptoDepositAlertNotifier>();

// Cache backend — probe Redis at startup. Cache:Mode controls behavior on
// failure: "Required" (production) → throw. "Optional" (dev) → fall back
// to in-process memory cache. CacheBackendInfo is a singleton the
// /health/cache endpoint reads.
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
        // CacheService.IncrementAsync necesita una conexión para INCR: sin contador atómico
        // los topes de 2FA (5 intentos por challenge, 3 emisiones por ventana) dejan de ser
        // topes en cuanto hay concurrencia.
        //
        // Se abre una conexión propia en vez de reutilizar la del sondeo. Aquella lleva
        // ConnectTimeout=250 para no retrasar el arranque cuando Redis no está, y ese valor
        // es demasiado agresivo para una conexión de larga vida: bajo carga o con latencia
        // de red, una reconexión se quedaría corta y los contadores caerían al respaldo por
        // proceso más a menudo de lo debido, justo cuando más tráfico hay.
        multiplexer!.Dispose();
        builder.Services.AddSingleton<StackExchange.Redis.IConnectionMultiplexer>(_ =>
            StackExchange.Redis.ConnectionMultiplexer.Connect(
                OpcionesRedis(redisConn, connectTimeout: 5000, connectRetry: 3)));
        builder.Services.AddStackExchangeRedisCache(o => o.Configuration = redisConn);
        info = new MLMConquerorGlobalEdition.SharedKernel.Services.CacheBackendInfo
        {
            Backend = "Redis", ConnectionHint = redisConn,
            Mode = required ? "Required" : "Optional"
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
            Backend = "Memory", ConnectionHint = "in-process", Mode = "Optional"
        };
        Console.WriteLine($"[Cache] Redis unreachable at {redisConn} — falling back to in-process memory cache (mode=Optional).");
    }
    builder.Services.AddSingleton(info);
}
builder.Services.AddSingleton<ICacheService, CacheService>();

// Paneles del admin precalculados en segundo plano (con un millón de miembros, el CEO tarda cerca de un minuto).
// Paneles:Precalcular = false lo apaga; entonces cada pantalla calcula al abrirse, como antes.
if (builder.Configuration.GetValue("Paneles:Precalcular", true))
    builder.Services.AddHostedService<MLMConquerorGlobalEdition.AdminAPI.Features.Dashboards.PrecalculoDePaneles>();

// Email/SMS transport — provider selected by Notifications:Email:Provider /
// Notifications:Sms:Provider config. Defaults to Null (log-only) when unset.
builder.Services.AddNotifications(builder.Configuration);

builder.Services.AddControllers()
    .AddJsonOptions(o =>
        o.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));

var allowedOrigins = builder.Configuration
    .GetSection("Cors:AllowedOrigins")
    .Get<string[]>()
    ?? (builder.Environment.IsDevelopment()
        ? new[] { "https://localhost:7001", "https://localhost:7003" }
        : Array.Empty<string>());

builder.Services.AddCors(options =>
{
    options.AddPolicy("AdminApiPolicy", policy =>
    {
        if (allowedOrigins.Length > 0)
            policy.WithOrigins(allowedOrigins)
                  .AllowAnyHeader()
                  .WithMethods("GET", "POST", "PUT", "DELETE", "PATCH")
                  .AllowCredentials();
    });
});

// La privada se valida aquí, al arrancar, aunque quien la use sea JwtService.
// Ese servicio es Scoped, así que su constructor —y con él el guarda— no correría
// hasta la primera petición que firme un token: el servicio arrancaría con una llave
// revocada o ausente y solo fallaría cuando alguien intentara iniciar sesión.
JwtKeyGuard.ValidatePrivateKey(builder.Configuration["Jwt:PrivateKeyBase64"]);

var publicKeyBase64 = JwtKeyGuard.ValidatePublicKey(builder.Configuration["Jwt:PublicKeyBase64"]);

var rsaValidation = RSA.Create();
rsaValidation.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyBase64), out _);
var jwtValidationKey = new RsaSecurityKey(rsaValidation);

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.UseSecurityTokenValidators = true;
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

builder.Services.AddHttpClient();
builder.Services.AddHttpClient("HealthCheck")
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        ServerCertificateCustomValidationCallback = (_, _, _, _) => true
    });
// SignupAPI recibe el Bearer del administrador (confirmar cripto, Re-check de Entrax). Fuera de
// Development valida el certificado y exige Services:SignupAPI (no está en el appsettings.json base):
// ver SignupApiRegistration.
builder.Services.AddSignupApiClient(builder.Configuration, builder.Environment);

// Billing confirma, rechaza o reabre las compras de tokens en cripto y cierra las que quedaron a
// conciliar; AdminTokenPurchasesController le reenvía el Bearer del administrador. Sin
// desactivar la validación del certificado. Fuera de Development
// exige Services:BillingBaseUrl (no está en el appsettings.json base): ver BillingApiRegistration.
builder.Services.AddBillingApiClient(builder.Configuration, builder.Environment);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo { Title = "MLMConqueror AdminAPI", Version = "v1" });
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name         = "Authorization",
        Type         = SecuritySchemeType.Http,
        Scheme       = "Bearer",
        BearerFormat = "JWT",
        In           = ParameterLocation.Header,
        Description  = "Enter your JWT token."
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
    await CompanyInfoSeeder.SeedAsync(db, logger);
    await CountryProductDefaultSeeder.SeedAsync(db, logger);
    await GatewayRoutingSeeder.SeedAsync(db, logger);
    await RecurringBillingSeeder.SeedAsync(db, logger);
    await RankGateSeeder.SeedAsync(db, logger);
}

if (!app.Environment.IsDevelopment())
    app.UseHsts();

app.UseHttpsRedirection();
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseMiddleware<DomainExceptionMiddleware>();
app.UseCors("AdminApiPolicy");

app.UseSwagger();
app.UseSwaggerUI();
app.UseStaticFiles();

app.UseIpRateLimiting();
app.UseAuthentication();
app.UseAuthorization();

// Un token de suplantacion marcado de solo lectura no escribe. Va detras de la autorizacion para
// que un 401 o un 403 por rol se contesten antes, y delante de las rutas para que ninguna llegue a
// ejecutarse. Ver ImpersonationScope.
app.UseImpersonationReadOnly();

app.MapControllers();

app.MapGet("/health", async (AppDbContext db, CancellationToken ct) =>
{
    var canConnect = await db.Database.CanConnectAsync(ct);
    var status = canConnect ? "Healthy" : "Unhealthy";
    return Results.Ok(new
    {
        service   = "MLMConquerorGlobalEdition.AdminAPI",
        status,
        checks    = new { database = canConnect ? "Healthy" : "Unhealthy" },
        timestamp = DateTime.UtcNow
    });
}).AllowAnonymous();

// Cache backend introspection — see notes on BizCenter API. "Memory" in
// production means Redis is down and admins are working on stale data.
app.MapGet("/health/cache", (MLMConquerorGlobalEdition.SharedKernel.Services.CacheBackendInfo info) =>
    Results.Ok(new
    {
        service        = "MLMConquerorGlobalEdition.AdminAPI",
        backend        = info.Backend,
        connectionHint = info.ConnectionHint,
        mode           = info.Mode,
        memoryFallback = info.IsMemoryFallback,
        timestamp      = DateTime.UtcNow
    })).AllowAnonymous();

app.Run();
