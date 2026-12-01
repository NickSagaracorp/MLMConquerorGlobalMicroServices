using MLMConquerorGlobalEdition.SharedKernel.Server.Hosting;
using MLMConquerorGlobalEdition.SharedKernel;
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
using AnnualFeeRules = MLMConquerorGlobalEdition.SharedKernel.Billing.AnnualFeeRules;
using Microsoft.OpenApi.Models;
using MLMConquerorGlobalEdition.Billing.Extensions;
using MLMConquerorGlobalEdition.Billing.Jobs;
using MLMConquerorGlobalEdition.Billing.Middleware;
using MLMConquerorGlobalEdition.Billing.Services.Recurring;
using MLMConquerorGlobalEdition.Billing.Services.Recurring.HighVolume;
using MLMConquerorGlobalEdition.Billing.Services;
using MLMConquerorGlobalEdition.Billing.Services.CardGateway;
using MLMConquerorGlobalEdition.Billing.Services.Routing;
using MLMConquerorGlobalEdition.Notifications;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Seeders;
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

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));

builder.Services.AddMediatR(cfg =>
{
    cfg.RegisterServicesFromAssembly(typeof(Program).Assembly);
    cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(ErrorHandlingBehavior<,>));
});

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();
builder.Services.AddSingleton<IDateTimeProvider, DateTimeProvider>();

builder.Services.AddSingleton<IErrorTrackingService, ErrorTrackingService>();

{
    var redisConn = builder.Configuration.GetConnectionString("Redis") ?? "localhost:6379";
    builder.Services.AddStackExchangeRedisCache(options => options.Configuration = redisConn);

    // CacheService.TryClaimOnceAsync necesita una conexión para SET NX: con ella, la marca de "permiso
    // de step-up ya usado en Billing" (compra de tokens con saldo) vale entre todas las instancias; sin
    // ella valdría solo dentro de cada proceso. AbortOnConnectFail=false: arrancar no depende de Redis,
    // y si Redis no responde la marca lanza y la compra con saldo se rechaza (falla cerrado). Mismo
    // registro que BizCenter, AdminAPI y SignupAPI.
    builder.Services.AddSingleton<StackExchange.Redis.IConnectionMultiplexer>(_ =>
    {
        var options = StackExchange.Redis.ConfigurationOptions.Parse(redisConn);
        options.AbortOnConnectFail = false;
        options.ConnectTimeout     = 5000;
        options.ConnectRetry       = 3;
        return StackExchange.Redis.ConnectionMultiplexer.Connect(options);
    });
}
builder.Services.AddSingleton<ICacheService, CacheService>();

builder.Services.AddSingleton<IPushNotificationService, FirebasePushNotificationService>();

// ── Legacy wallet/payout gateway services (untouched) ────────────────────
builder.Services.AddScoped<StripeGatewayService>();
builder.Services.AddScoped<EWalletGatewayService>();
builder.Services.AddScoped<IGatewayService>(sp => sp.GetRequiredService<StripeGatewayService>());
builder.Services.AddScoped<IGatewayService>(sp => sp.GetRequiredService<EWalletGatewayService>());
builder.Services.AddScoped<IGatewayResolver, GatewayResolver>();

// ── Card gateway — Spreedly universal proxy ───────────────────────────────
// All processor-specific stub classes are collapsed into a
// single SpreedlyCardGatewayService. The routing engine selects the downstream
// processor; SpreedlyCardGatewayService looks up the per-processor Spreedly
// gateway token from ApiCredential and calls Spreedly's purchase endpoint.
// Ambiente de las filas de ApiCredential que lee Spreedly (Billing:Spreedly:Environment). Ver OpcionesSpreedly.
builder.Services.AddOptions<OpcionesSpreedly>()
    .Bind(builder.Configuration.GetSection(OpcionesSpreedly.Seccion))
    .PostConfigure(o => o.Environment = OpcionesSpreedly.Resolver(o.Environment, builder.Environment.IsDevelopment()));
builder.Services.AddScoped<SpreedlyCardGatewayService>();
builder.Services.AddScoped<ICardGatewayService>(sp => sp.GetRequiredService<SpreedlyCardGatewayService>());
builder.Services.AddScoped<ICardGatewayResolver, CardGatewayResolver>();

// ── Routing engine ────────────────────────────────────────────────────────
builder.Services.AddScoped<IGatewaySplitSelector, GatewaySplitSelector>();
// Quién rutea los cobros con tarjeta (GlobalParameters Billing.CardRouting): Spreedly por defecto, o las
// reglas propias de abajo si el admin lo pide en Billing -> Gateways.
builder.Services.AddScoped<MLMConquerorGlobalEdition.Repository.Services.Billing.ILectorDeRuteoDeTarjeta,
                           MLMConquerorGlobalEdition.Repository.Services.Billing.LectorDeRuteoDeTarjeta>();
builder.Services.AddScoped<IGatewayRouter, GatewayRouter>();
builder.Services.AddScoped<IGatewayChargeOrchestrator, GatewayChargeOrchestrator>();
builder.Services.AddSingleton<ICardBrandDetector, CardBrandDetector>();
builder.Services.AddHttpClient("CurrencyConverter");
builder.Services.AddScoped<ICurrencyConversionService, CurrencyConversionService>();

// ── Recurring Billing Engine services ────────────────────────────────────
builder.Services.AddScoped<IRecurringBillingScheduler, RecurringBillingScheduler>();
builder.Services.AddScoped<ICommissionBalanceService, CommissionBalanceService>();
builder.Services.AddScoped<IRecurringBillingEnrollmentService, RecurringBillingEnrollmentService>();
builder.Services.AddScoped<IRecurringBillingProcessor, RecurringBillingProcessor>();

// ── High-volume pipeline services ──────────────────────────────────
builder.Services.AddScoped<IRecurringBillingPlanner, RecurringBillingPlanner>();
builder.Services.AddScoped<IRecurringChargeWorker, RecurringChargeWorker>();
builder.Services.AddScoped<IUplineAggregator, UplineAggregator>();
builder.Services.AddScoped<IDownstreamTriggers, DownstreamTriggers>();
// La recompra libera las segundas mitades del Fast Start y del Boost (plan p. 4 y 8).
builder.Services.AddScoped<ICommissionTriggerDispatcher, CommissionTriggerDispatcher>();

// ── SharedKernel deps required by PayoutReceiptService ───────────────────
// PayoutReceiptService (registered via AddPayoutServices) depends on
// SharedKernel.Interfaces.IEmailService.  The Billing-local IDateTimeProvider
// (line ~40) satisfies the IDateTimeProvider constructor parameter because
// PayoutReceiptService lives inside the Billing.Services.* namespace hierarchy
// and the compiler resolves the unqualified name to the Billing-local type.
// IEmailService has no Billing-local equivalent, so it resolves to the
// SharedKernel interface. AddNotifications (below) registers the concrete
// implementation — SesEmailService or NullEmailService — by Notifications:Email:Provider.
// Same pattern for ISmsService / Notifications:Sms:Provider.
builder.Services.AddNotifications(builder.Configuration);

// ── Payout gateway abstraction + orchestrator ─────────────────────────────
builder.Services.AddPayoutServices();

// ── Compra de tokens ─────────────────────────────────────────────
// Después de AddPayoutServices: usa su IEWalletClient y el candado de fondos por miembro
// (sp_getapplock, compartido con los pagos), que con varias instancias de Billing sigue
// serializando el dinero del mismo miembro.
builder.Services.AddTokenPurchaseServices();

// ── Cuota anual del Biz Center ──────────────────────────────────
builder.Services.AddAnnualFeeServices();

builder.Services.AddScoped<MembershipAutoRenewalJob>();
builder.Services.AddScoped<CommissionPayoutJob>();
builder.Services.AddScoped<ExchangeRateRefreshJob>();
builder.Services.AddScoped<DelayedFallbackChargeJob>();
builder.Services.AddScoped<RecurringBillingSweepJob>();
builder.Services.AddScoped<RecurringBillingPlanningJob>();
builder.Services.AddScoped<ChargeWorkerDispatchJob>();
builder.Services.AddScoped<ChargeWorkerJob>();
builder.Services.AddScoped<UplineAggregatorJob>();
builder.Services.AddScoped<DownstreamTriggersJob>();
builder.Services.AddScoped<ReceiptAnchorJob>();
builder.Services.AddScoped<RebillHoldSweepJob>();
builder.Services.AddScoped<PayoutReconciliationJob>();
builder.Services.AddScoped<DeferredPayoutAccountJob>();

var hangfireConnStr = builder.Configuration.GetConnectionString("HangFire")
    ?? builder.Configuration.GetConnectionString("DefaultConnection")!;

builder.Services.AddHangfire(config =>
    config
        .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
        .UseSimpleAssemblyNameTypeSerializer()
        .UseRecommendedSerializerSettings()
        .UseSqlServerStorage(hangfireConnStr, new SqlServerStorageOptions
        {
            CommandBatchMaxTimeout = TimeSpan.FromMinutes(5),
            SlidingInvisibilityTimeout = TimeSpan.FromMinutes(5),
            QueuePollInterval = TimeSpan.Zero,
            UseRecommendedIsolationLevel = true,
            DisableGlobalLocks = true
        }));

// Restrict this Hangfire server to its own queues so it does not pick up
// jobs whose types live in assemblies this service does not reference.
// Per-processor queues ("billing-{processor}") allow horizontal scaling:
// on high-volume days each processor pool can have dedicated workers.
builder.Services.AddHangfireServer(options =>
{
    options.Queues = new[]
    {
        "billing",
        // Spreedly decide el gateway (Billing.CardRouting = Spreedly, el modo por defecto).
        "billing-spreedly",
        "billing-nmi-spreedly",
        "billing-nmi-direct",
        "billing-checkout-eur",
        "billing-checkout-us",
        "billing-checkout-us-llc",
        "billing-shift4",
        "billing-stripe-ems"
    };
});

builder.Services.AddControllers();

// Los tokens los firman SignupAPI y AdminAPI con RSA/RS256. Este servicio solo los
// valida, con la llave pública del mismo par — igual que AdminAPI, SignupAPI, BizCenter,
// RankEngine y TicketManagementSystem.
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
    c.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "MLMConqueror Billing API",
        Version = "v1",
        Description = "Payment processing, membership renewals, and commission payouts."
    });
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "Bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Enter your JWT Bearer token."
    });
    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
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

// Apply pending EF migrations and seed baseline gateway routing data (idempotent).
using (var scope = app.Services.CreateScope())
{
    var db     = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    await db.Database.MigrateAsync();
    await GatewayRoutingSeeder.SeedAsync(db, logger);
}

app.UseMiddleware<DomainExceptionMiddleware>();
app.UseSwagger();
app.UseSwaggerUI(c =>
{
    c.SwaggerEndpoint("/swagger/v1/swagger.json", "MLMConqueror Billing API v1");
    c.RoutePrefix = "swagger";
});
app.UseIpRateLimiting();
app.UseAuthentication();
app.UseAuthorization();

// Un token de suplantacion marcado de solo lectura no escribe. Va detras de la autorizacion para
// que un 401 o un 403 por rol se contesten antes, y delante de las rutas para que ninguna llegue a
// ejecutarse. Ver ImpersonationScope.
app.UseImpersonationReadOnly();

app.MapControllers();

app.UseHangfireDashboard("/hangfire");

// Un solo motor de renovacion, RecurringBillingProcessor (planificador +
// trabajadores + barrido). MembershipAutoRenewalJob renovaba por su cuenta TODA suscripcion activa con
// StartDate <= hoy - 30, sin candado ni idempotencia: con los dos, doble cobro. RemoveIfExists lo borra
// tambien de la base de Hangfire si un despliegue anterior lo dejo programado (quitar solo el
// AddOrUpdate lo dejaria vivo alli). La clase sigue registrada, como CommissionPayoutJob.
RecurringJob.RemoveIfExists("membership-auto-renewal");

// Alta de los estados de cuota anual que falten. APAGADA por defecto: sin
// Billing:AnnualFee:EnrollmentJobEnabled = true se registra con Cron.Never(), asi que no corre al
// arrancar ni de madrugada, pero sale en el panel de Hangfire para lanzarla a mano. Encendida, diaria
// a las 00:30 NY, antes del planificador de las 01:00 NY. Todos los crons de este servicio van en hora de
// Nueva York (HoraNuevaYork.Zona), igual que las fechas de negocio que escriben (IDateTimeProvider.Now).
RecurringJob.AddOrUpdate<AnnualFeeStateEnrollmentJob>(
    "annual-fee-state-enrollment",
    job => job.ExecuteAsync(CancellationToken.None),
    app.Configuration.GetValue<bool>(AnnualFeeRules.EnrollmentJobEnabledConfigKey)
        ? "30 0 * * *"              // 00:30 NY diario
        : Cron.Never(),
    new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona });

// Pagos de cuota anual que se quedaron Pending: a conciliar, nunca liberados. No mueve
// dinero: solo cambia Pending a NeedsReconciliation para que tesorería lo mire.
RecurringJob.AddOrUpdate<AnnualFeeStalePendingJob>(
    "annual-fee-stale-pending",
    job => job.ExecuteAsync(CancellationToken.None),
    "45 * * * *",                   // Cada hora, a los 45 (no coincide con los de tokens); sin periodo
    new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona });

// Hourly exchange-rate refresh
RecurringJob.AddOrUpdate<ExchangeRateRefreshJob>(
    "exchange-rate-refresh",
    job => job.ExecuteAsync(CancellationToken.None),
    "0 * * * *",                    // Cada hora; sin periodo
    new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona });

// High-volume pipeline Stage 1 — runs before RecurringBillingSweepJob.
// Cobra lo que vence HOY en Nueva York (NextAttemptDate <= hoy NY). El parametro RecurringBilling:BatchStartTimeUtc
// (05:00 por defecto) solo fija la hora prevista que se anota en el lote, no cuando corre este cron.
RecurringJob.AddOrUpdate<RecurringBillingPlanningJob>(
    "recurring-billing-planning",
    job => job.ExecuteAsync(CancellationToken.None),
    "0 1 * * *",                    // 01:00 NY diario: lo que vence hoy (NY)
    new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona });

RecurringJob.AddOrUpdate<RecurringBillingSweepJob>(
    "recurring-billing-sweep",
    job => job.ExecuteAsync(CancellationToken.None),
    "0 3 * * *",                    // 03:00 NY diario: red de seguridad despues del planificador (hoy NY)
    new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona });

RecurringJob.AddOrUpdate<ReceiptAnchorJob>(
    "receipt-anchor",
    job => job.ExecuteAsync(CancellationToken.None),
    "30 1 * * *",                   // 01:30 NY diario: encadena los recibos pendientes; sin periodo
    new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona });

// Segundas mitades retenidas: libera las recompras que entraron y vence las que pasaron la gracia.
RecurringJob.AddOrUpdate<RebillHoldSweepJob>(
    "rebill-hold-sweep",
    job => job.ExecuteAsync(CancellationToken.None),
    "15 * * * *",                   // Cada hora, al minuto 15; sin periodo
    new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona, QueueName = "billing" }); // cola explicita, sin depender de [Queue]

RecurringJob.AddOrUpdate<PayoutReconciliationJob>(
    "payout-reconciliation",
    job => job.ExecuteAsync(CancellationToken.None),
    "*/30 * * * *",                 // Cada 30 minutos: payouts Pending atascados; sin periodo
    new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona });

// Abre la cuenta del proveedor para quien ya gano su primera comision y todavia no tiene una.
// Cada 15 minutos: la cuenta debe quedar lista con dias de margen antes de la corrida de
// payouts, porque i-Payout exige que el ambassador verifique su mail.
RecurringJob.AddOrUpdate<DeferredPayoutAccountJob>(
    "deferred-payout-accounts",
    job => job.ExecuteAsync(CancellationToken.None),
    "*/15 * * * *",                 // Cada 15 minutos; sin periodo
    new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona });

// Caduca las compras de tokens en cripto que nadie confirmó y libera su cupo.
RecurringJob.AddOrUpdate<TokenPurchaseCryptoExpiryJob>(
    "token-purchase-crypto-expiry",
    job => job.ExecuteAsync(CancellationToken.None),
    "0 * * * *",                    // Cada hora; sin periodo
    new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona });

// Pasa a conciliar las compras de tokens con tarjeta o eWallet que se quedaron en Pending (el proceso
// murió entre el cobro y la emisión). Nunca las libera: el dinero pudo moverse.
RecurringJob.AddOrUpdate<TokenPurchaseStalePendingJob>(
    "token-purchase-stale-pending",
    job => job.ExecuteAsync(CancellationToken.None),
    "30 * * * *",                   // Cada hora, a la media para no coincidir con la caducidad; sin periodo
    new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona });

// Auto-payout disabled by business decision: PaymentDate on a CommissionEarning
// is purely informational (= EarnedDate + N days for "when it becomes payable")
// and must NOT trigger automatic status flips to Paid. Commission payment is
// now a manual workflow — admin triggers payouts explicitly through the
// upcoming Payouts UI. Keep the recurring schedule disabled and leave
// CommissionPayoutJob registered as a service so it can be invoked on demand
// (manually) once that flow ships.
RecurringJob.RemoveIfExists("commission-payout");
// RecurringJob.AddOrUpdate<CommissionPayoutJob>(
//     "commission-payout",
//     job => job.ExecuteAsync(CancellationToken.None),
//     "0 8 * * 5",                    // Viernes 08:00 NY si se reactiva
//     new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona });

app.MapGet("/health", async (AppDbContext db, CancellationToken ct) =>
{
    var canConnect = await db.Database.CanConnectAsync(ct);
    var status = canConnect ? "Healthy" : "Unhealthy";
    return Results.Ok(new
    {
        service   = "MLMConquerorGlobalEdition.Billing",
        status,
        checks    = new { database = canConnect ? "Healthy" : "Unhealthy" },
        timestamp = DateTime.UtcNow
    });
}).AllowAnonymous();

app.Run();
