namespace MLMConquerorGlobalEdition.SharedKernel;

/// <summary>
/// Centralised cache key patterns. Use the static helper methods to build keys.
/// TTLs are defined as static TimeSpan fields alongside each key pattern.
/// </summary>
public static class CacheKeys
{
    /// <summary>
    /// Catálogo del alta (SignupAPI GetProducts), por país en ISO2 MAYÚSCULAS o "all". Lo invalida el admin al
    /// cambiar los productos de un país. v2: el producto lleva el total (alta + primera mensualidad) y su desglose.
    /// </summary>
    public static string SignupProducts(string? countryIso2)
        => string.IsNullOrWhiteSpace(countryIso2)
            ? "signup:products:v2:all"
            : $"signup:products:v2:{countryIso2.Trim().ToUpperInvariant()}";

    /// <summary>
    /// Las descripciones traducidas de todos los productos (ProductTranslations), en una sola clave: son pocas
    /// filas y asi el admin invalida una clave al guardar, sin recorrer paises ni idiomas.
    /// </summary>
    public const string SignupProductTranslations = "signup:product-translations:v1";

    /// <summary>
    /// Los interruptores de pago del alta (GlobalParameters Signup.*). Caché corta: el admin la borra al guardar,
    /// y si el borrado no llega (otra instancia sin Redis), el cambio se ve como mucho en <see cref="SignupPaymentSwitchesTtl"/>.
    /// </summary>
    public const string SignupPaymentSwitches = "signup:payment-switches:v1";
    public static readonly TimeSpan SignupPaymentSwitchesTtl = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Quién rutea los cobros con tarjeta (GlobalParameters Billing.CardRouting: Spreedly o Rules). Caché corta: el
    /// admin la borra al guardar, y si el borrado no llega a otra instancia, el cambio se ve como mucho en
    /// <see cref="BillingCardRoutingTtl"/>.
    /// </summary>
    public const string BillingCardRouting = "billing:card-routing:v1";
    public static readonly TimeSpan BillingCardRoutingTtl = TimeSpan.FromMinutes(1);

    public static string MemberProfile(string memberId)      => $"member:{memberId}:profile";
    public static string MemberRank(string memberId)         => $"member:{memberId}:rank";
    public static string MemberStats(string memberId)        => $"member:{memberId}:stats";
    public static string MemberTokenBalances(string memberId)=> $"member:{memberId}:token-balances";

    /// <summary>
    /// Saldo de i-Payout que enseña la pantalla de compra de tokens (Billing, GetFundsAsync). Caché corta
    /// (<see cref="MemberEWalletBalanceTtl"/>) para no llamar a i-Payout en cada recarga; la compra con
    /// eWallet la invalida y NUNCA la usa: el débito relee el saldo real bajo el candado.
    /// </summary>
    public static string MemberEWalletBalance(string memberId) => $"member:{memberId}:ewallet-balance";
    public static readonly TimeSpan MemberEWalletBalanceTtl = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Dual-team "My Team" page snapshot, keyed by member + page + page size +
    /// search/from/to fingerprint so different filters don't collide. The
    /// downline shape is expensive to compute; team membership rarely changes
    /// minute-by-minute, so a short TTL is a safe perf win.
    /// </summary>
    public static string DualTeamMyTeam(string memberId, int page, int pageSize, string filterFingerprint)
        => $"member:{memberId}:dual-team:my-team:p{page}:s{pageSize}:f{filterFingerprint}";

    /// <summary>
    /// Aggregated left/right leg point totals for a member's binary-tree
    /// position. Computed by summing MemberStatistics.PersonalPoints across
    /// each leg's subtree. Short TTL because new orders / placements move
    /// the totals, but doing this query every time the visualizer or
    /// residuals page renders is expensive.
    /// </summary>
    public static string DualTreeStats(string memberId)
        => $"member:{memberId}:dual-team:leg-points";

    /// <summary>
    /// Admin members list snapshot, keyed by paging + filter fingerprint.
    /// The query joins MemberProfile + DualTeamTree + MembershipSubscription
    /// + MemberRankHistory and is by far the most-clicked admin grid; even a
    /// short TTL gives a noticeable perf win when admins page through.
    /// </summary>
    public static string AdminMembers(int page, int pageSize, string filterFingerprint)
        => $"admin:members:p{page}:s{pageSize}:f{filterFingerprint}";

    /// <summary>
    /// Top-of-page Members stat row (Active / NewSignups24h / Cancellations24h /
    /// Placements24h). Four COUNT queries against MemberProfile / DualTeamTree /
    /// MemberStatusHistory — cheap individually but rendered on every page load
    /// of the admin members grid. ~30s TTL is short enough that a refresh
    /// button reflects new signups within a heartbeat while still absorbing
    /// rapid page-back navigation.
    /// </summary>
    public const string AdminMemberStats = "admin:member-stats";

    /// <summary>
    /// Contadores por estado de la pantalla de comisiones del admin (total, pendientes, pagadas, canceladas) sobre
    /// TODA la tabla. Con 2,4 millones de filas el agrupado tarda lo bastante como para no repetirlo en cada visita;
    /// "Refresh" lo recalcula.
    /// </summary>
    public const string AdminCommissionStats = "admin:commission-stats";

    /// <summary>
    /// Contadores de la cabecera de Subscriptions (activas, por vencer en 7 dias, canceladas, con auto-renovacion).
    /// Son cuatro COUNT sobre toda la tabla de suscripciones; con un millon de filas no se repiten en cada carga de
    /// la pagina, y el boton Refresh los salta (bypassCache).
    /// </summary>
    public const string AdminSubscriptionStats = "admin:subscription-stats";
    public static readonly TimeSpan AdminSubscriptionStatsTtl = TimeSpan.FromMinutes(2);

    /// <summary>
    /// CEO / executive dashboard snapshot. The dashboard handler runs ~30 DB
    /// queries (counts, sums, group-bys) — perfect cache candidate. TTL is
    /// short so freshly-billed orders still surface within minutes.
    /// </summary>
    public const string AdminCeoDashboard       = "admin:dashboard:ceo";
    public const string AdminFinancialDashboard = "admin:dashboard:financial";
    public const string AdminGrowthDashboard    = "admin:dashboard:growth";
    public const string AdminHealthDashboard    = "admin:dashboard:health";

    /// <summary>
    /// Marca de challenge de 2FA ya redimido, por <c>jti</c>. Sin ella el mismo token
    /// serviría dos veces dentro de su ventana de vida: el challenge es stateless y su
    /// firma sigue siendo válida después de haberlo usado. Se escribe también cuando se
    /// agotan los intentos, para que el challenge quemado no admita ni uno más.
    /// TTL: lo que le quede de vida al challenge, así que no hay constante aquí.
    /// </summary>
    public static string TwoFactorChallengeConsumed(string jti) => $"2fa:challenge:{jti}:consumed";

    /// <summary>
    /// Contador de intentos fallidos de un challenge, por <c>jti</c>. Al superar el máximo
    /// el challenge se quema: hay que pedir otro. Sin este límite, quien tenga un challenge
    /// válido puede recorrer el millón de códigos de seis dígitos hasta acertar.
    /// TTL: lo que le quede de vida al challenge.
    /// </summary>
    public static string TwoFactorAttempts(string jti) => $"2fa:challenge:{jti}:attempts";

    /// <summary>
    /// Ventana de emisiones por usuario. Limita cuántos códigos se generan y despachan en
    /// un intervalo: cada SMS se paga al proveedor, así que sin este contador quien conozca
    /// un correo puede bombardear a un usuario a costa de la empresa.
    /// TTL: lo que le quede a la ventana configurada.
    /// </summary>
    public static string TwoFactorIssueWindow(string userId) => $"2fa:user:{userId}:issues";

    /// <summary>
    /// Ventana de emisiones de step-up por usuario, aparte de la del login. Con un solo cupo, quien
    /// tenga una sesión robada podría agotar a fuerza de pedir step-ups los códigos con los que el
    /// dueño entra a su cuenta. Mismos límites que <see cref="TwoFactorIssueWindow"/>.
    /// </summary>
    public static string StepUpIssueWindow(string userId) => $"stepup:user:{userId}:issues";

    /// <summary>
    /// Códigos fallidos de un usuario en la ventana de 24 h, por ámbito (<c>login</c> para login y
    /// enrolamiento, <c>stepup</c> para el step-up). El límite por reto (5) y el de emisiones (3 cada
    /// 15 min) juntos aún dejaban ~1.440 intentos al día contra la misma cuenta; este contador es el
    /// tope diario. Ámbitos separados por lo mismo que los cupos de emisión: quien tenga una sesión
    /// robada y queme el step-up no puede dejar al dueño sin poder entrar.
    /// TTL: 24 h desde el primer fallo (el contador no renueva su vencimiento al incrementarse).
    /// </summary>
    public static string TwoFactorFailures(string userId, string scope) => $"2fa:user:{userId}:failures:{scope}";

    /// <summary>
    /// Marca de código TOTP ya usado, por usuario y etiqueta con clave del código (ver
    /// <c>IChallengeTokenService.TotpReplayTag</c>; nunca un hash sin clave, que con seis dígitos
    /// se invierte al instante). Identity acepta el mismo código durante la tolerancia de reloj
    /// (~150 s); en una operación de dinero eso significaría autorizar dos veces con el mismo código.
    /// TTL: la ventana de tolerancia configurada, nunca por debajo de 150 s.
    /// </summary>
    public static string TwoFactorTotpUsed(string userId, string codeTag) =>
        $"2fa:user:{userId}:totp:{codeTag}";

    /// <summary>
    /// Marca de permiso de step-up ya usado. Se reclama con <c>ICacheService.TryClaimOnceAsync</c>
    /// (SET NX con caducidad): el primero que la crea gana y pasa; cualquier otro con el mismo jti
    /// la encuentra ya puesta y es una repetición. Si la caché falla, TryClaimOnceAsync lanza y el
    /// filtro cierra: nunca se asume "no usado".
    /// </summary>
    public static string StepUpGrantConsumed(string jti) => $"stepup:grant:{jti}:consumed";

    /// <summary>
    /// La marca de Billing para el mismo permiso. Distinta de <see cref="StepUpGrantConsumed"/>: el
    /// BizCenter quema la suya antes de reenviar, y si Billing usara la misma, la llamada legítima
    /// chocaría con ella. Con dos marcas el permiso vale una vez en cada servicio, no una vez en total.
    /// </summary>
    public static string BillingStepUpGrantConsumed(string jti) => $"stepup:grant:{jti}:consumed:billing";

    public const string RankDefinitions  = "rank:definitions";
    public const string MembershipLevels = "membership:levels";
    public const string CommissionTypes  = "commission:types";

    public static readonly TimeSpan MemberProfileTtl       = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan MemberRankTtl          = TimeSpan.FromHours(1);
    public static readonly TimeSpan MemberStatsTtl         = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan MemberTokenBalancesTtl = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan DualTeamMyTeamTtl      = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan DualTreeStatsTtl       = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan AdminMembersTtl        = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan AdminCommissionStatsTtl = TimeSpan.FromMinutes(2);
    // Los paneles del admin y los contadores del listado los recalcula AdminAPI en segundo plano cada
    // AdminPanelesIntervalo (PrecalculoDePaneles). Duran tres intervalos: si una vuelta falla, la pantalla sigue
    // leyendo la anterior en vez de recalcular agregados sobre un millon de filas mientras el admin espera.
    public static readonly TimeSpan AdminPanelesIntervalo  = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan AdminMemberStatsTtl        = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan AdminCeoDashboardTtl       = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan AdminFinancialDashboardTtl = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan AdminGrowthDashboardTtl    = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan AdminHealthDashboardTtl    = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan RankDefinitionsTtl     = TimeSpan.FromHours(24);
    public static readonly TimeSpan MembershipLevelsTtl    = TimeSpan.FromHours(24);
    public static readonly TimeSpan CommissionTypesTtl     = TimeSpan.FromHours(24);
}
