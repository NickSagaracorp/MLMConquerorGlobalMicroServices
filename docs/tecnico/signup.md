# Signup: alta de ambassadors y clientes

Alcance: el alta de punta a punta, desde las pantallas de `Signups` hasta la activación, la colocación en los árboles, los puntos, las comisiones que nacen del alta y los procesos recurrentes que la completan.

Última revisión: 29-nov-2026 (procesos recurrentes en hora de Nueva York)

Todas las rutas son relativas a la raíz del repositorio. Las citas `archivo:línea` se tomaron del código en `master` (73c13a9) el día de la revisión; si el archivo cambió, busca el nombre del método citado. Las líneas de los `Program.cs` y los horarios de la sección 5 están actualizados al cambio a hora de Nueva York (copia de trabajo del 29-nov).

---

## 1. Qué es y cómo funciona

### 1.1 En pocas palabras

El alta es un asistente de tres pasos contra `SignupAPI`:

1. **Fase 1, crear el alta** (`POST api/v1/signups/ambassador` o `.../member`). Se crean, en estado *pendiente*, el perfil del miembro, un pedido vacío, una suscripción, el nodo en el **Enrollment Tree** (árbol de patrocinio, tabla `GenealogyTree`) y el usuario de Identity **inactivo**. El id del pedido es el `signupId` de los pasos siguientes.
2. **Fase 2, elegir productos** (`POST api/v1/signups/{signupId}/select-products`). Se escriben las líneas del pedido y su total, y se calcula el nivel de membresía del alta.
3. **Fase 3, pagar y completar** (`POST api/v1/signups/{signupId}/complete`). Según el método de pago:
   - **Token**: se canjea el código y se **activa en el acto**.
   - **Tarjeta**: solo si `Signup:CardEnabled = true` (apagado por defecto; ver 6.2). Hoy **no cobra**: guarda la tarjeta y activa.
   - **Cripto**: el pedido queda en `Processing` y se espera a que alguien de la casa confirme a mano el cobro (`confirm-crypto-payment`).
   - **Entrax** (rublos por SBP): el pedido queda en `Processing`, se emite un QR y la activación llega cuando Entrax dice "paid" (callback, pantalla, barrido o Re-check del admin).
   - **Código de descuento**: siempre rechazado (no existe sistema de códigos).

**Activar** significa, siempre en el mismo sitio (`SignupActivationService.ActivateAsync`): pedido `Completed`, miembro `Active`, suscripción `Active` por un mes, una fila de estadísticas para la línea de patrocinio, Member Bonus y Builder Bonus, Fast Start Bonus si aplica y alta en el cobro recurrente. Los **puntos** del producto suben solos por un interceptor de EF al pasar la suscripción a `Active`.

La **colocación en el Dual Team** (árbol binario, `DualTeamTree`) no ocurre en el alta (salvo que no haya patrocinador: entonces el nuevo es raíz de los dos árboles). El patrocinador o el propio miembro la hacen a mano en 30 días; si no, la hace `AutoPlacementJob` (BizCenter) al vencer el plazo.

### 1.2 Tipos de alta

| Alta | Endpoint | `MemberType` | Prefijo de `MemberId` | Rol de Identity | Diferencias |
|---|---|---|---|---|---|
| Ambassador | `POST api/v1/signups/ambassador` | `Ambassador` (0) | `AMB-######` | `Ambassador` | Exige 18 años; admite sitio replicado, EIN, WhatsApp, negocio; crea `CommissionCountDowns` (ventanas FSB) y la billetera por país; si no tiene patrocinador crea también la raíz del binario. |
| Cliente ("member") | `POST api/v1/signups/member` | `ExternalMember` (1) | `MBR-######` | `Member` | Sin edad mínima en el handler; sin sitio replicado, sin contador FSB, sin billetera, sin raíz de binario. |

Evidencia: `MLMConquerorGlobalEdition.SignupAPI/Features/Signups/Commands/SignupAmbassador/SignupAmbassadorHandler.cs:56-59` (edad), `:173` (tipo), `:428` (prefijo), `:394` (rol); `MLMConquerorGlobalEdition.SignupAPI/Features/Signups/Commands/SignupMember/SignupMemberHandler.cs:115`, `:302`, `:277`.

### 1.3 Flujo paso a paso

```mermaid
sequenceDiagram
    autonumber
    actor A as Aspirante (navegador)
    participant UI as Signups / Signups.Client
    participant API as SignupAPI
    participant DB as SQL Server (AppDbContext)
    participant EX as Entrax
    participant ADM as AdminWeb / AdminAPI
    participant HF as Hangfire (jobs)

    A->>UI: /ambassador-join/{patrocinador} o /member-join/{patrocinador}
    UI->>UI: PortalSessionBounce mata sesiones abiertas de los portales
    UI->>API: GET countries, products, membership-levels, payment-options, crypto-deposit-addresses
    UI->>API: POST validate-sponsor, validate-replicate-site, validate-token (opcional)
    UI->>API: POST signups/ambassador | signups/member (fase 1)
    API->>DB: SignupRiskFingerprints (antifraude)
    API->>DB: MemberProfiles, Orders, MembershipSubscriptions, GenealogyTree, CommissionCountDowns, Wallets, RankEvaluationQueue (Pending)
    API->>DB: AspNetUsers (IsActive=false) + rol
    API-->>UI: signupId (= Orders.Id)
    UI->>API: POST signups/{id}/select-products (fase 2)
    API->>DB: OrderDetails, Orders.TotalAmount, MemberProfiles.SignupMembershipLevelId
    UI->>API: POST signups/{id}/complete (fase 3)
    alt Token o Tarjeta (si está encendida)
        API->>DB: canje de token / CreditCards, MemberStatistics
        API->>DB: Orders Pending→Completed (UPDATE condicional) + activación
        API->>DB: CommissionEarnings, MemberStatisticDeltas, SubscriptionBillingStates, DualLegDeltas (interceptor)
        API-->>UI: AccessToken + RefreshToken
    else Cripto
        API->>DB: Orders→Processing, CryptoPaymentConfirmations (AwaitingPayment)
        ADM->>API: POST signups/{id}/confirm-crypto-payment (Bearer del admin)
        API->>DB: activación (mismo servicio)
    else Entrax
        API->>DB: Orders→Processing, EntraxPayments (AwaitingPayment)
        API->>EX: crear QR (USD, importe del servidor)
        EX-->>API: callback firmado / la pantalla consulta entrax-status
        API->>EX: GET /payment/{id} (siempre re-consulta)
        API->>DB: activación (mismo servicio) + PaymentHistories
    end
    HF->>DB: apply-member-statistic-deltas (1 min), apply-dual-leg-deltas (1 min)
    HF->>DB: process-rank-queue (5 min), fsb-sweep (5 min), builder-bonus-sweep y contest-points-sweep (10 min)
    HF->>DB: auto-placement (6 h) coloca en DualTeamTree a quien venció su plazo de 30 días
```

#### Fase 1: crear el alta (`SignupAmbassadorHandler` / `SignupMemberHandler`)

1. **Antifraude antes del handler.** El controlador registra la huella (`VisitorId`, IP, User-Agent) en `SignupRiskFingerprints`; si la misma huella aparece 3 veces en 24 h (configurable), responde `400 SIGNUP_BLOCKED` sin llegar al handler. `MLMConquerorGlobalEdition.SignupAPI/Controllers/SignupsController.cs:52-59`, `MLMConquerorGlobalEdition.SignupAPI/Services/FraudFingerprintService.cs:30-31,75`.
2. **Validación del DTO** (FluentValidation en el *model binding*): nombres, correo, contraseña (dígito, mayúscula, minúscula y especial), país ISO2 en mayúsculas, SSN obligatorio si el país es `US`, edad 18-120 en ambassador, `MembershipLevelId > 0`. `MLMConquerorGlobalEdition.SignupAPI/DTOs/Validators/AmbassadorSignupRequestValidator.cs:10-130`, `MemberSignupRequestValidator.cs`.
3. **Reglas del handler**: menor de 18 → `UNDERAGE`; correo ya en Identity → `EMAIL_TAKEN`; sitio replicado vacío o con espacios se guarda como `NULL`; sitio ocupado → `DuplicateReplicateSiteException`; patrocinador por slug **o** `MemberId`, y debe estar `Active` → si no, `SPONSOR_NOT_FOUND`; nivel inexistente o inactivo → `MEMBERSHIP_LEVEL_NOT_FOUND`. `SignupAmbassadorHandler.cs:56-109`.
4. **Construcción y guardado** en un bucle con reintento (hasta 5) ante choque de `MemberId`, de `Node` o de miembro vivo duplicado en el árbol (`SignupAmbassadorHandler.cs:124-346`):
   - `MemberProfiles` en `Pending`, `EnrollDate = ahora`, frecuencia de pago de `CompanyInfo.DefaultPayoutFrequency` (o semanal).
   - `Orders` en `Pending`, total 0, `OrderNo` de `OrderNumberHelper`.
   - `MembershipSubscriptions` en `Pending`, `ChangeReason = New`, `LastOrderId = pedido`.
   - `GenealogyTree`: el nodo cuelga del nodo vigente del patrocinador; el cálculo del `Node` y el guardado van bajo el candado `genealogy-children:{patrocinador}` (`sp_getapplock`, 15 s). `MLMConquerorGlobalEdition.Repository/Queries/GenealogyChildrenGate.cs:22-60`.
   - Solo ambassador: `CommissionCountDowns` con las ventanas FSB (W1 0-7 días, W1 extendida 0-14, W2 7-14, W3 14-21) (`:253-268`); billetera preferida `Pending` con el tipo de `CountryPayoutDefaults` del país (`:296-311`); si no hay patrocinador, raíz de `DualTeamTree` (`:284-289`).
   - `RankEvaluationQueue`: una fila `Enrollment` por cada ascendiente de la línea de patrocinio, hasta 10 niveles (`GenealogyUpline.EnrollmentLevels`). Ojo: esto ocurre **antes del pago**.
5. **Después del guardado**: aviso push `DOWNLINE_ENROLLED` a esos mismos 10 niveles (sin esperar), y creación del usuario de Identity con `IsActive=false`, `EmailConfirmed=false`, más su rol. `SignupAmbassadorHandler.cs:356-394`.
6. Errores del árbol: candado ocupado → `409 SIGNUP_SPONSOR_BUSY`; patrocinador sin `Node` → `503 SIGNUP_SPONSOR_NOT_READY`. `MLMConquerorGlobalEdition.SignupAPI/Services/SignupGenealogyErrors.cs:11-25`, `SignupsController.cs:91-100`.

#### Fase 2: elegir productos (`SelectProductsHandler`)

- Solo sobre pedidos `Pending`. Si el pedido del alta ya está `Completed` → `409 SIGNUP_ALREADY_SETTLED`; si no existe → `SIGNUP_NOT_FOUND`. `MLMConquerorGlobalEdition.SignupAPI/Features/Signups/Commands/SelectProducts/SelectProductsHandler.cs:29-40`.
- Si el país del miembro tiene filas activas en `CountryProducts`, solo se admiten esos productos (`PRODUCT_NOT_ALLOWED_IN_COUNTRY`). Sin filas, cualquier producto activo. `:49-79`.
- Reemplaza las líneas del pedido: `UnitPrice = SetupFee + MonthlyFee`, cantidad 1; `Orders.TotalAmount` = suma. `:91-110`.
- Guarda `MemberProfiles.SignupMembershipLevelId` = nivel más alto del primer pedido con productos de membresía. `:116-117`, `MLMConquerorGlobalEdition.Repository/Queries/SignupMembershipLevel.cs:12-29`.
- La pantalla elige productos una sola vez; tras la fase 1 los campos de esa fase quedan bloqueados (`CamposDeLaFase1BloqueadosTests`).

#### Fase 3: completar (`CompleteSignupHandler`)

Orden real de las comprobaciones (`MLMConquerorGlobalEdition.SignupAPI/Features/Signups/Commands/CompleteSignup/CompleteSignupHandler.cs`):

1. **Lista de métodos admitidos** antes de leer nada (`:181-193`): `Token`, `Crypto`, `Entrax` siempre; `CreditCard` solo con `Signup:CardEnabled`; `DiscountCode` → `DISCOUNT_CODES_DISABLED`; cualquier otro → `PAYMENT_METHOD_NOT_SUPPORTED`.
2. **Cripto**: la moneda debe estar en `BTC`, `ETH`, `USDT` y tener dirección configurada en `GlobalParameters` (`Crypto.DepositAddress.{MONEDA}`) (`:199-210`).
3. Pedido `Pending`; si no, se explica por qué (`SIGNUP_ALREADY_SETTLED`, `ENTRAX_QR_ALREADY_ACTIVE`, `ENTRAX_PAYMENT_CONFIRMING` o `SIGNUP_NOT_FOUND`) (`:105-130`, `:212-216`).
4. Si el catálogo tiene productos activos, el pedido debe tener líneas (`NO_PRODUCTS_SELECTED`) (`:218-226`); miembro, suscripción `Pending` y usuario inactivo deben existir (`:228-244`).
5. Entrax solo para los países de `Entrax:Countries` y si está encendido (`ENTRAX_NOT_AVAILABLE`) (`:248-251`).
6. Captura de pantalla opcional a S3 (`signups/screenshots/{MemberId}_{fecha}.{ext}`) antes del canje (`:255-264`).
7. **Token**: se toma el candado de fondos del dueño del código (`member-funds:{id}`); ocupado → `409 TOKEN_BUSY`. `TokenRedemptionService` valida (tipo, productos cubiertos, vigencia), marca la instancia `Used`, añade una fila de libro mayor y resta el saldo del dueño (`:271-316`; `MLMConquerorGlobalEdition.SignupAPI/Services/TokenRedemptionService.cs:24-145`).
8. **Tarjeta** (si encendida): guarda `CreditCards` con los tokens de la pasarela, sin CVV (`:318-339`).
9. Crea la fila de `MemberStatistics` del nuevo con puntos a 0 si no existe (`:357-367`).
10. **Entrax**: `EntraxSignupCheckout.StartAsync` pasa el pedido a `Processing`, guarda `EntraxPayments` y pide el QR; devuelve los datos del QR (`:369-386`).
11. **Cripto**: pedido a `Processing`, miembro y suscripción siguen `Pending`, fila `CryptoPaymentConfirmations` en `AwaitingPayment`; sin tokens de sesión (`:388-436`).
12. **Token / tarjeta**: en una transacción, `SignupOrderClaim.TryCompleteFromPendingAsync` (UPDATE condicional `Pending → Completed`); si otro pago ganó → `409 SIGNUP_ALREADY_SETTLED`. Luego `ActivateAsync` y `SaveChanges` (`:441-474`).
13. Usuario activo y correo confirmado, tokens JWT y refresh (hash SHA-256 guardado) (`:486-507`).

#### La activación (`SignupActivationService`)

`MLMConquerorGlobalEdition.SignupAPI/Services/SignupActivationService.cs:36-107`:

| Paso | Qué escribe | Línea |
|---|---|---|
| Pedido `Completed`, miembro `Active`, nivel de alta recalculado | `Orders`, `MemberProfiles` | `:45-53` |
| Suscripción `Active`, `StartDate = ahora`, `EndDate` y `RenewalDate = ahora + 1 mes` | `MembershipSubscriptions` | `:58-64` |
| Una fila `SponsorLine` sobre el patrocinador: `EnrollmentTeamSizeDelta = 1`, `QualifiedSponsoredMembersDelta = 1` | `MemberStatisticDeltas` | `:79-90` |
| Member Bonus + Builder Bonus diferencial | `CommissionEarnings` | `:96-98` |
| Fast Start Bonus (mitad ahora, mitad retenida) | `CommissionEarnings`, `CommissionCountDowns` | `:100-102` |
| Alta en cobro recurrente (guarda por su cuenta) | `SubscriptionBillingStates` | `:106` |
| Puntos del producto a `PersonalPoints`, línea de patrocinio y piernas del binario (interceptor al guardar) | `MemberStatistics`, `MemberStatisticDeltas`, `DualLegDeltas` | `MLMConquerorGlobalEdition.Repository/Services/Teams/MembershipPointsDeltas.cs:13-61` |
| Historial de estados (interceptor) | `MemberStatusHistories`, `MembershipStatusHistories` | `MLMConquerorGlobalEdition.Repository/Interceptors/StatusHistoryInterceptor.cs:9-37` |

La vía diferida (cripto y Entrax) usa `ActivatePendingSignupAsync`, que reclama el pedido con `TryCompleteAsync` (`Pending` o `Processing → Completed`) dentro de la transacción del llamante y luego llama a `ActivateAsync` (`:109-136`). Después, `SignupUserActivation.ActivateAsync` activa la cuenta (`MLMConquerorGlobalEdition.SignupAPI/Services/SignupUserActivation.cs:11-23`).

#### Lo que pasa después (fuera de la petición)

| Qué | Quién | Cuándo |
|---|---|---|
| `MemberStatisticDeltas` → `MemberStatistics` (tamaño de equipo, patrocinados, EnrollmentPoints) y cola de rango hasta 10 niveles | `ApplyMemberStatisticDeltasJob` (SignupAPI, cola `signups`) | cada minuto |
| `DualLegDeltas` → piernas del binario | `ApplyDualLegDeltasJob` (BizCenter, cola `bizcenter`) | cada minuto |
| Evaluación de rango de la cola | `ProcessRankQueueJob` (RankEngine, cola `rank`) | cada 5 min |
| FSB que el alta no pagó | `FastStartBonusSweepJob` | cada 5 min |
| Member / Builder Bonus que faltan | `BuilderBonusSweepJob` | cada 10 min |
| Puntos de concurso | `ContestPointsSweepJob` | cada 10 min |
| Colocación en el binario de quien venció sus 30 días | `AutoPlacementJob` (BizCenter) | cada 6 h |
| Pagos de Entrax sin liquidar | `EntraxSignupSweepJob` | cada 2 min |

Otras comisiones (Boost, Car, Daily Residual) **no** se disparan desde el alta: el motor de comisiones lee estas mismas tablas en sus propios periodos (por ejemplo `MLMConquerorGlobalEdition.Repository/Services/Commissions/BoostCreditos.cs`). Quedan fuera de este documento.

---

## 2. Relación de proyectos

```mermaid
flowchart LR
    subgraph Front["Front del alta"]
        S["Signups<br/>(host Blazor, puerto 7147)"]
        SC["Signups.Client<br/>(WASM: Signup.razor, MemberJoin.razor)"]
    end
    subgraph APIs
        SA["SignupAPI<br/>(7005, Hangfire cola signups)"]
        AA["AdminAPI"]
        BZ["BizCenter API<br/>(Hangfire cola bizcenter)"]
        RE["RankEngine<br/>(Hangfire cola rank)"]
        CE["CommissionEngine"]
    end
    subgraph Libs["Bibliotecas"]
        REP["Repository<br/>(AppDbContext, interceptores,<br/>GenealogyNodes, jobs compartidos)"]
        BIL["Billing<br/>(RecurringBillingEnrollmentService,<br/>SpreedlyCardGatewayService stub)"]
        DOM["Domain"]
        SK["SharedKernel / SharedKernel.Server"]
        AUTH["Authn (JWT, 2FA)"]
    end
    AW["AdminWeb"]
    EX["Entrax (externo)"]
    S3["AWS S3"]
    DB[("SQL Server<br/>MLMConquerorGlobalEditionDb")]

    SC -- HTTP JSON --> SA
    S -- prerender HTTP --> SA
    S -. navegación de rebote .-> BZ
    AW --> AA
    AA -- "HTTP reenvía Bearer<br/>confirm-crypto-payment / entrax recheck" --> SA
    SA -- HTTP --> EX
    EX -- callback firmado --> SA
    SA --> S3
    SA --> REP
    SA --> BIL
    REP --> DB
    BZ --> DB
    RE --> DB
    CE --> DB
    AA --> DB
    SA -. "tablas compartidas: MemberStatisticDeltas,<br/>DualLegDeltas, RankEvaluationQueue" .-> BZ
    SA -.-> RE
```

| Proyecto | Papel en el alta |
|---|---|
| `MLMConquerorGlobalEdition.Signups` | Host Blazor del asistente. `PortalSessionBounceMiddleware` mata cualquier sesión de los portales al cargar `/ambassador-join` o `/member-join` (`MLMConquerorGlobalEdition.Signups/Middleware/PortalSessionBounceMiddleware.cs`). `ServerSideCardTokenizationGuard` impide tokenizar tarjetas en el servidor (PCI). Lee `SignupApiBaseUrl` (`MLMConquerorGlobalEdition.Signups/appsettings.json:36`). |
| `MLMConquerorGlobalEdition.Signups.Client` | Páginas `Pages/Signup.razor` (ambassador) y `Pages/MemberJoin.razor` (cliente), flujo de QR `Payments/EntraxSignupFlow.razor`. Llama a SignupAPI con el cliente HTTP `SignupsInternal`. |
| `MLMConquerorGlobalEdition.SignupAPI` | Toda la lógica del alta: controladores, handlers MediatR, servicios de activación y bonos, Entrax, jobs Hangfire de la cola `signups`. También login/2FA (`AuthController`), fuera de este documento. |
| `MLMConquerorGlobalEdition.Repository` | `AppDbContext`, configuraciones EF, interceptores (`AuditInterceptor`, `StatusHistoryInterceptor`, `QualifiedTeamCountsInterceptor` → `MembershipPointsDeltas`), consultas de árboles (`GenealogyNodes`, `GenealogyChildrenGate`, `DualTeamNodes`, `PendingPlacements`), `ApplyMemberStatisticDeltasJob`, `ApplyDualLegDeltasJob`, `QualificationService`, `RebillHolds`, Entrax (`EntraxClient`, `EntraxOptions`). |
| `MLMConquerorGlobalEdition.Billing` | `RecurringBillingEnrollmentService` (crea `SubscriptionBillingStates` al activar). `SpreedlyCardGatewayService` es un stub: por eso la tarjeta del alta va apagada. |
| `MLMConquerorGlobalEdition.Domain` | Entidades (`MemberProfile`, `Orders`, `MembershipSubscription`, `GenealogyEntity`, `DualTeamEntity`, `CommissionEarning`, `EntraxPayment`, …), `GenealogyUpline`, `TokenInstanceSignupValidator`. |
| `MLMConquerorGlobalEdition.AdminAPI` / `AdminWeb` | Pantallas de altas pendientes, altas en cripto (confirmar) y altas Entrax (Re-check). AdminAPI reenvía a SignupAPI con el Bearer del administrador. |
| `MLMConquerorGlobalEdition.BizCenter` | Colocación manual y `AutoPlacementJob`; `ApplyDualLegDeltasJob` se ejecuta en su cola. |
| `MLMConquerorGlobalEdition.RankEngine` | `ProcessRankQueueJob` consume `RankEvaluationQueue`. |

Comunicación: solo **HTTP** entre front y SignupAPI, entre AdminAPI y SignupAPI, y con Entrax. No hay bus de mensajes: los "eventos" son **filas en tablas compartidas** (`MemberStatisticDeltas`, `DualLegDeltas`, `RankEvaluationQueue`) que consumen jobs de Hangfire de otros servicios. Hangfire usa la misma base (`ConnectionStrings:HangFire` o `DefaultConnection`), esquema `HangFire`; cada servicio escucha solo su cola (`MLMConquerorGlobalEdition.SignupAPI/Program.cs:266-279`).

---

## 3. API

Base: SignupAPI (`https://localhost:7005` en local, `MLMConquerorGlobalEdition.SignupAPI/Properties/launchSettings.json:17`). Todas las respuestas usan el sobre `ApiResponse<T>` (`success`, `data`, `errorCode`, `message`, `traceId`). Los controladores son cerrados por defecto (`[Authorize]`); lo anónimo se declara con `[AllowAnonymous]`.

### 3.1 Alta (`SignupsController`, `MLMConquerorGlobalEdition.SignupAPI/Controllers/SignupsController.cs`)

| Método | Ruta | Línea | MediatR | Autorización | Qué hace |
|---|---|---|---|---|---|
| POST | `api/v1/signups/ambassador` | `:47` | `SignupAmbassadorCommand` | Anónimo | Fase 1 ambassador (antifraude antes). 400 / 409 `SIGNUP_SPONSOR_BUSY` / 503 `SIGNUP_SPONSOR_NOT_READY`. |
| POST | `api/v1/signups/member` | `:67` | `SignupMemberCommand` | Anónimo | Fase 1 cliente. Mismos códigos. |
| POST | `api/v1/signups/{signupId}/select-products` | `:111` | `SelectProductsCommand` | Anónimo | Fase 2. 409 si ya está pagada. |
| POST | `api/v1/signups/{signupId}/complete` | `:126` | `CompleteSignupCommand` | Anónimo | Fase 3. 400 método no admitido; 409 `TOKEN_BUSY`, `SIGNUP_ALREADY_SETTLED`, Entrax en curso; 502 Entrax sin QR. |
| POST | `api/v1/signups/{signupId}/confirm-crypto-payment` | `:167` | `ConfirmCryptoPaymentCommand` | Roles `Admin, SuperAdmin, SupportLevel3, BillingManager` (`AppRoles.CryptoPaymentApprovers`) | Confirma el cobro cripto y activa. Quién aprueba sale del token. 404 / 409 / 400. |
| POST | `api/v1/signups/validate-replicate-site` | `:202` | `ValidateReplicateSiteQuery` | Anónimo | 409 `SLUG_TAKEN` si el sitio existe. |
| POST | `api/v1/signups/validate-sponsor` | `:213` | `ValidateSponsorQuery` | Anónimo | Datos públicos del patrocinador por `MemberId` o slug. 404 si no existe. |
| POST | `api/v1/signups/validate-token` | `:228` | `ValidateTokenQuery` | Anónimo | Siempre 200 con `valid` y mensaje (no deja enumerar). Registra huella. |
| GET | `api/v1/signups/membership-levels` | `:260` | `GetMembershipLevelsQuery` | Anónimo | Niveles activos (caché). |
| GET | `api/v1/signups/products?countryIso2=` | `:268` | `GetProductsQuery` | Anónimo | Productos del país (`CountryProducts`) o, sin filas, los de la página de alta. Caché 1 h. |
| GET | `api/v1/signups/countries` | `:280` | `GetCountriesQuery` | Anónimo | Países. |
| GET | `api/v1/signups/crypto-deposit-addresses` | `:297` | (lector directo) | Anónimo | Monedas con dirección; caché en memoria 60 s. |

### 3.2 Entrax (`EntraxSignupsController`, `MLMConquerorGlobalEdition.SignupAPI/Controllers/EntraxSignupsController.cs`)

| Método | Ruta | Línea | Servicio | Autorización | Qué hace |
|---|---|---|---|---|---|
| GET | `api/v1/signups/payment-options` | `:48` | `EntraxSignupStatusService.GetPaymentOptions` | Anónimo | Países con rublos y si la tarjeta está encendida. |
| GET | `api/v1/signups/{signupId}/entrax-status?ref=` | `:57` | `EntraxSignupStatusService.GetAsync` | Anónimo | Estado del QR para la pantalla (consulta a Entrax como mucho cada 15 s). |
| POST | `api/v1/signups/entrax/callback` | `:73` | `EntraxCallbackProcessor` → `EntraxSignupSettlement` | Anónimo, firma `X-Signature` | Aviso de Entrax; tope 64 KB. 2xx solo si quedó procesado. |
| POST | `api/v1/signups/entrax/{entraxPaymentId}/recheck` | `:123` | `EntraxSignupSettlement.SettleAsync(Admin)` | `CryptoPaymentApprovers` | Re-check desde el admin. |

### 3.3 Colocación y membresía (autoservicio)

| Método | Ruta | Controlador:línea | MediatR | Autorización | Qué hace |
|---|---|---|---|---|---|
| POST | `api/v1/members/{memberId}/placement` | `PlacementController.cs:36` | `PlaceMemberCommand` | Sesión; el `memberId` debe ser el del token o el llamante personal | Coloca en el binario (plazo 30 días desde el alta). |
| DELETE | `api/v1/members/{memberId}/placement` | `PlacementController.cs:47` | `UnplaceMemberCommand` | Igual | Saca del binario (máx. 2 veces, dentro de 72 h de la primera colocación, sin downline). |
| POST | `api/v1/members/{memberId}/placement/validate` | `PlacementController.cs:59` | `ValidatePlacementQuery` | Igual | Comprueba que el hueco está libre. |
| POST | `api/v1/members/{memberId}/membership/upgrade` | `MembershipController.cs:37` | `UpgradeMembershipCommand` | Igual | Apagado por `Membership:UpgradeEnabled` (400 `UPGRADE_DISABLED`). |
| POST | `api/v1/members/{memberId}/membership/downgrade` | `MembershipController.cs:48` | `DowngradeMembershipCommand` | Igual | Baja de nivel. |
| POST | `api/v1/members/{memberId}/membership/cancel` | `MembershipController.cs:59` | `CancelMembershipCommand` | Igual | Cancela; revierte Member/Builder Bonus si el pedido de alta tiene 14 días o menos. |

### 3.4 Administración y desarrollo

| Método | Ruta | Dónde | Autorización | Qué hace |
|---|---|---|---|---|
| POST | `api/v1/signups/admin/jobs/contest-points-sweep` | `MLMConquerorGlobalEdition.SignupAPI/Controllers/AdminJobsController.cs:24` | `SuperAdmin,Admin` | Corre el barrido de concursos en el proceso. |
| POST | `api/v1/signups/admin/jobs/builder-bonus-sweep` | `AdminJobsController.cs:35` | `SuperAdmin,Admin` | Corre el barrido del Builder Bonus en el proceso. |
| GET | `api/v1/admin/signups/pending` | `MLMConquerorGlobalEdition.AdminAPI/Controllers/AdminSignupsController.cs:28` | `SuperAdmin,Admin` | Altas atascadas en `Pending`. |
| POST | `api/v1/admin/signups/{orderId}/retry-complete` | `AdminSignupsController.cs:62` | `SuperAdmin,Admin` | Retirado: 410 `SIGNUP_RETRY_RETIRED`. |
| GET / POST | `api/v1/admin/crypto-signups/pending`, `/confirmed`, `/{orderId}/confirm` | `MLMConquerorGlobalEdition.AdminAPI/Controllers/AdminCryptoSignupsController.cs:42,73,111` | `CryptoPaymentApprovers` | Lista y confirma (reenvía a SignupAPI). |
| GET / POST | `api/v1/admin/entrax-signups`, `/{id}/recheck` | `MLMConquerorGlobalEdition.AdminAPI/Controllers/AdminEntraxSignupsController.cs:79,153` | `CryptoPaymentApprovers` | Lista y Re-check (reenvía a SignupAPI; deja fila en `AuditTracking`). |
| POST | `/api/v1/dev/drain-deltas` | `MLMConquerorGlobalEdition.SignupAPI/Program.cs:501` | Solo Development | Vacía la cola de estadísticas. |
| POST | `/api/v1/dev/entrax/{paymentId}/{paid,underpaid,failed,expired}`, `/api/v1/dev/entrax/sweep` | `Program.cs:513,527` | Solo Development con `Entrax:UseFake` | Simula Entrax. |
| GET | `/health`, `/health/cache`, `/hangfire` | `Program.cs:535,551,445` | Anónimo (el panel de Hangfire con su filtro por defecto) | Salud de base y caché; panel de jobs. |

Límites por IP (`MLMConquerorGlobalEdition.SignupAPI/appsettings.json:42-108`): `signups/ambassador` y `signups/member` 5/min, `validate-token` 10/min, `entrax-status` 30/min, resto 60/min.

---

## 4. Tablas

"Escribe" indica el proyecto que escribe la fila en el flujo del alta. Todas viven en `MLMConquerorGlobalEditionDb` (esquema `dbo`). Índices tomados de la base local.

### 4.1 Núcleo del alta

| Tabla | Columnas clave | Índices relevantes | Escribe | Cuándo |
|---|---|---|---|---|
| `MemberProfiles` | `MemberId` (AMB-/MBR-), `UserId` (Guid), `Email`, `MemberType`, `Status`, `SponsorMemberId`, `ReplicateSiteSlug`, `EnrollDate`, `SignupMembershipLevelId`, `SsnEncrypted`, `EinEncrypted`, `Country` (ISO2) | `AK_MemberProfiles_MemberId` único; `IX_MemberProfiles_ReplicateSiteSlug` único filtrado `IS NOT NULL`; `IX_MemberProfiles_UserId` único; `IX_MemberProfiles_SponsorMemberId_EnrollDate`; `IX_MemberProfiles_Email` (no único) | SignupAPI | Fase 1 (`Pending`), activación (`Active`) |
| `AspNetUsers` / `AspNetUserRoles` | `Email`, `MemberProfileId`, `IsActive`, `EmailConfirmed`, `RefreshToken` (hash) | `EmailIndex`, `UserNameIndex` único | SignupAPI (Identity) | Fase 1 (inactivo), activación |
| `Orders` | `Id` (= `signupId`), `MemberId`, `OrderNo`, `Status`, `TotalAmount`, `MembershipSubscriptionId`, `CheckoutScreenshotUrl` | `IX_Orders_OrderNo` único filtrado; `IX_Orders_MemberId_OrderDate` | SignupAPI | Fase 1, 2, 3 |
| `OrderDetails` | `OrderId`, `ProductId`, `UnitPrice`, `Quantity` | `IX_OrderDetails_OrderId` | SignupAPI | Fase 2 |
| `MembershipSubscriptions` | `MemberId`, `MembershipLevelId`, `SubscriptionStatus`, `ChangeReason`, `StartDate`, `EndDate`, `RenewalDate`, `LastOrderId`, aporte de puntos | `IX_MembershipSubscriptions_Activas` filtrado `Status=1`; `IX_..._LastOrderId`; `IX_..._Status_EndDate` | SignupAPI | Fase 1 (`Pending`), activación (`Active`) |
| `GenealogyTree` (Enrollment Tree) | `MemberId`, `ParentMemberId`, `Node`, `HierarchyPath` (`/A/B/C/`), `Level` | `UX_GenealogyTree_MemberId_Vivo` único filtrado; `IX_GenealogyTree_Node` único | SignupAPI | Fase 1 |
| `DualTeamTree` (binario) | `MemberId`, `ParentMemberId`, `Side`, `BinaryPath`, piernas | `IX_DualTeamTree_MemberId` único filtrado; `UX_DualTeamTree_ParentMemberId_Side` único; `UX_DualTeamTree_BinaryPath` único | SignupAPI (raíz sin patrocinador; `PlaceMember`), BizCenter (`AutoPlacementJob`, colocación manual), AdminAPI | Fase 1 solo raíces; después, colocación |
| `PlacementLogs` | conteo de recolocaciones, fecha de la primera colocación | PK | SignupAPI / BizCenter | Colocación y baja |
| `CommissionCountDowns` | `MemberId` (**Guid = `MemberProfiles.UserId`**), ventanas `FastStartBonus1..3 Start/End` y extendida | solo `IX_CommissionCountDowns_MemberId1` (otra columna); **sin índice en `MemberId`** | SignupAPI | Fase 1 (ambassador), FSB |
| `Wallets` | `MemberId`, `WalletType`, `Status=Pending`, `IsPreferred` | PK | SignupAPI | Fase 1 (ambassador, si el país tiene default) |
| `CreditCards` | `MemberId`, `Last4`, `First6`, `EncryptedExpiry`, `Gateway`, `GatewayToken`, `CardToken` | PK | SignupAPI | Fase 3 con tarjeta |

### 4.2 Pagos

| Tabla | Columnas clave | Índices relevantes | Escribe |
|---|---|---|---|
| `TokenTransactions` | `ReferenceId` (código canjeable), `MemberId` (dueño), `Status`, `UsedByMemberId`, `UsedOnOrderId`, `TransactionType` | `IX_TokenTransactions_ReferenceId` único filtrado | SignupAPI (canje); Billing/BizCenter (compra, distribución) |
| `TokenBalances` | `MemberId`, `TokenTypeId`, `Balance` | — | SignupAPI (resta 1) |
| `TokenTypes`, `TokenTypeProducts` | productos que cubre cada tipo | — | Admin (lectura en el alta) |
| `CryptoPaymentConfirmations` | `OrderId`, `Purpose` (Signup/compra), `Status`, `CryptoCurrency`, `AmountDue`, `CryptoTransactionId`, `ConfirmedByEmail`, `RowVersion` | `IX_..._OrderId` único; `IX_..._Purpose_Status_CreationDate` | SignupAPI |
| `EntraxPayments` | `OrderId`, `ExternalOrderId` (`SIGNUP-{pedido}-{n}`), `ExternalPaymentId`, `Status`, `AmountUsd`, `AmountRub`, `ExpiresAt`, `LastCheckedAt`, `Consumed` | `IX_EntraxPayments_ExternalOrderId` único; `IX_..._ExternalPaymentId` único filtrado; `UX_EntraxPayments_OrderId_Consumed` único filtrado `Consumed=1` | SignupAPI |
| `EntraxApiCalls` | bitácora de llamadas a Entrax (sin cuerpos) | `IX_..._CreationDate`, `IX_..._ExternalPaymentId` | SignupAPI |
| `PaymentHistories` | pago Entrax registrado con gateway "Entrax" | `IX_PaymentHistories_OrderId` | SignupAPI (Entrax) |
| `SubscriptionBillingStates` | `MembershipSubscriptionId`, `NextBillingDate`, `Status` | `IX_..._MembershipSubscriptionId` único filtrado | SignupAPI vía Billing (`RecurringBillingEnrollmentService`) |
| `GlobalParameters` | `Crypto.DepositAddress.{MONEDA}`, `Crypto.DepositNetwork.{MONEDA}` | — | Admin (lectura en el alta) |

### 4.3 Puntos, estadísticas y rango

| Tabla | Columnas clave | Índices relevantes | Escribe | Consume |
|---|---|---|---|---|
| `MemberStatistics` | `MemberId`, `PersonalPoints`, `EnrollmentPoints`, `EnrollmentTeamSize`, `QualifiedSponsoredMembers` | `IX_MemberStatistics_MemberId` (no único) | SignupAPI (fila del nuevo, `PersonalPoints` por interceptor) | Rangos, pantallas |
| `MemberStatisticDeltas` | `MemberId`, `Scope` (`Member`/`SponsorLine`/`AncestorsOf`), deltas, `IsApplied` | `IX_..._IsApplied_CreationDate`, `IX_..._MemberId_IsApplied` | SignupAPI (activación e interceptor) | `ApplyMemberStatisticDeltasJob` |
| `DualLegDeltas` / `DualLegDeltaDeadLetters` | delta de puntos de pierna desde `StartMemberId` / los que no se pudieron aplicar | `IX_DualLegDeltas_StartMemberId_Id` | Interceptor (`MembershipPointsDeltas`) | `ApplyDualLegDeltasJob` (BizCenter) |
| `RankEvaluationQueue` | `TriggerMemberId`, `EvaluateMemberId`, `TriggerEvent`, `IsProcessed` | `IX_..._IsProcessed_TriggerDate` | SignupAPI (fase 1), `ApplyMemberStatisticDeltasJob` | `ProcessRankQueueJob` (RankEngine) |
| `MemberRankHistories`, `RankDefinitions` | rango de por vida (`SortOrder`) | — | RankEngine | Lectura para el Builder Bonus |
| `MemberStatusHistories`, `MembershipStatusHistories` | cambio de estado, motivo, autor | `IX_..._MemberId_ChangedAt` | Interceptor `StatusHistoryInterceptor` | Auditoría, Car |

No hay tabla `QualifiedTeamDeltas`: los deltas de calificados viajan como `MemberStatisticDeltas` con `Scope = AncestorsOf`.

### 4.4 Comisiones del alta

| Tabla | Columnas clave | Índices relevantes | Escribe |
|---|---|---|---|
| `CommissionEarnings` | `BeneficiaryMemberId`, `SourceMemberId`, `SourceOrderId`, `CommissionTypeId`, `Amount`, `Status` (Pending, OnHold…), `PaymentDate`, `RebillDeadline` | **`IX_CommissionEarnings_SourceOrderId_CommissionTypeId` único filtrado `SourceOrderId IS NOT NULL`**; `IX_..._OnHold_Deadline` | SignupAPI (alta y barridos) |
| `CommissionTypes` | `CommissionCategoryId` (1 Member, 2 FSB, 6/7 Builder), `LevelNo`, `LifeTimeRank`, `Amount`, `AmountPromo`, `Percentage`, `IsActive`, `IsSponsorBonus`, `IsPaidOnSignup`, `TriggerOrder`, `PaymentDelayDays`, `ReverseId` | — | Admin (lectura) |
| `CorporatePromos`, `ProductCommissionPromos` | promociones vigentes y multiplicadores | — | Admin (lectura) |
| `CorporateContests`, `CorporateContestEarnings` | concursos; puntos por alta | `IX_CorporateContestEarnings_ContestId_SourceOrderId_BeneficiaryMemberId` único | SignupAPI (`ContestPointsSweepJob`) |

Las segundas mitades del FSB (`RebillHolds`) van **sin** `SourceOrderId` precisamente para no chocar con el índice único (`MLMConquerorGlobalEdition.Repository/Services/Commissions/RebillHolds.cs:36-41`).

### 4.5 Catálogo y configuración que el alta lee

`Products` (`SetupFee`, `MonthlyFee`, `QualificationPoins`, `MembershipLevelId`, `JoinPageMembership`, `CorporateFee`), `MembershipLevels`, `CountryProducts` (índice único `CountryId, ProductId`), `Countries`, `CountryPayoutDefaults`, `CompanyInfo`, `RecurringBillingPlans` / `RecurringBillingPlanProducts`.

### 4.6 Bitácoras y errores

| Tabla | Qué guarda | Quién |
|---|---|---|
| `ErrorLogs` | Excepciones no controladas de un handler (`ErrorCode = INTERNAL_ERROR`, `CodeSection` = nombre del comando, `TraceId`, excepción completa) y `DomainException` del middleware (422) | `ErrorHandlingBehavior` (`MLMConquerorGlobalEdition.SharedKernel.Server/Behaviors/ErrorHandlingBehavior.cs:35-94`), `DomainExceptionMiddleware` |
| `SignupRiskFingerprints` | Cada intento de alta y validación de token: huella, IP, UA, `IsFlagged`, `FlagReason`, `Cleared` | `FraudFingerprintService` |
| `EntraxApiCalls` | Llamadas a Entrax | `EntraxCallLog` |
| `AuditTracking` | Re-check de Entrax desde el admin | AdminAPI |
| `MemberStatusHistories`, `MembershipStatusHistories` | Cambios de estado | Interceptor |
| `DualLegDeltaDeadLetters` | Deltas de pierna apartados | `LegPointMaintenance` |
| `HangFire.*` (`Job`, `State`, `Hash`…) | Ejecuciones, fallos y reintentos de jobs | Hangfire |

---

## 5. Procesos recurrentes

Todos se registran al arrancar el servicio con `RecurringJob.AddOrUpdate`, con zona horaria **America/New_York** (`TimeZone = HoraNuevaYork.Zona`, con horario de verano). Las ventanas de los jobs salen de `IDateTimeProvider.Now`, que también es hora de Nueva York sin depender de la zona del servidor (`MLMConquerorGlobalEdition.SharedKernel/HoraNuevaYork.cs`). Antes los crons iban en UTC y las ventanas en la hora del servidor.

| Job | Servicio / cola | Cron (America/New_York) | Registro | Qué hace | Idempotencia y concurrencia |
|---|---|---|---|---|---|
| `ProcessScheduledCancellationsJob` (`process-scheduled-cancellations`) | SignupAPI / `signups` | `0 1 * * *` (01:00) | `MLMConquerorGlobalEdition.SignupAPI/Program.cs:446` | Suscripciones con `CancellationDate` de hoy o antes (NY) → `Cancelled`, miembro `Inactive`, resta tamaño de equipo y patrocinados en la línea, para el cobro recurrente y revierte Member/Builder Bonus si el pedido de alta tiene ≤ 14 días. | Filtra las que no están ya `Cancelled`/`Expired`; la reversión no duplica (mira si existe la fila inversa). `MLMConquerorGlobalEdition.SignupAPI/Jobs/ProcessScheduledCancellationsJob.cs:33-178` |
| `FastStartBonusSweepJob` (`fsb-sweep`) | SignupAPI / `signups` | `*/5 * * * *` | `Program.cs:452` | Paga FSB W1/W2/W3 a patrocinadores con 2 reclutas Elite/Turbo activos dentro de una ventana abierta; mitad ahora y mitad retenida; abre la siguiente ventana; repara fechas de W3. | `DisableConcurrentExecution(600)`; salta lo ya ganado (no cancelado). `MLMConquerorGlobalEdition.SignupAPI/Jobs/FastStartBonusSweepJob.cs:24-148` |
| `BuilderBonusSweepJob` (`builder-bonus-sweep`) | SignupAPI / `signups` | `*/10 * * * *` | `Program.cs:464` | Revisa pedidos `Completed` de los últimos 7 días con nivel 2-4 y patrocinador; añade Member Bonus y Builder Bonus diferencial que falten; multiplicadores de `CorporatePromos`. | `DisableConcurrentExecution(600)`; conjunto de lo existente por pedido+tipo+beneficiario y el índice único. `MLMConquerorGlobalEdition.SignupAPI/Jobs/BuilderBonusSweepJob.cs:23-246` |
| `ContestPointsSweepJob` (`contest-points-sweep`) | SignupAPI / `signups` | `*/10 * * * *` | `Program.cs:470` | Puntos de concurso (VIP 1, Elite 6, Turbo 6) al patrocinador y toda su línea por pedidos completados de los últimos 7 días dentro de la ventana del concurso. | Índice único `(ContestId, SourceOrderId, BeneficiaryMemberId)`; un choque se registra como aviso. `MLMConquerorGlobalEdition.SignupAPI/Jobs/ContestPointsSweepJob.cs:25-202` |
| `EntraxSignupSweepJob` (`entrax-signup-sweep`) | SignupAPI / `signups` | `*/2 * * * *` | `Program.cs:478`, cron en `MLMConquerorGlobalEdition.SignupAPI/Jobs/EntraxSignupSweepJob.cs:28` | Liquida pagos `AwaitingPayment` y re-mira los `Expired`/`Superseded` de las últimas `LatePaymentWindowMinutes`; como mucho `SweepBatchSize` por pasada. Corre aunque Entrax esté apagado (log `Critical` si hay pagos esperando). | `DisableConcurrentExecution(300)`; cada pago en su propio scope; la liquidación es idempotente (reclamo condicional). |
| `ApplyMemberStatisticDeltasJob` (`apply-member-statistic-deltas`) | SignupAPI / `signups` (clase en Repository) | `* * * * *` | `Program.cs:489` | Aplica `MemberStatisticDeltas` a `MemberStatistics` con MERGE por conjuntos y encola rango hasta 10 niveles. | Marca `IsApplied`; candado `member-statistic-deltas`. `MLMConquerorGlobalEdition.Repository/Jobs/ApplyMemberStatisticDeltasJob.cs:15-51` |
| `ApplyDualLegDeltasJob` (`apply-dual-leg-deltas`) | BizCenter / `bizcenter` | `* * * * *` | `MLMConquerorGlobalEdition.BizCenter/Program.cs:524` | Aplica `DualLegDeltas` a las piernas del binario. | Candado de ejecución con espera 0; apartados a `DualLegDeltaDeadLetters`. |
| `AutoPlacementJob` (`auto-placement`) | BizCenter / `bizcenter` | `0 */6 * * *` (00, 06, 12 y 18 NY) | `MLMConquerorGlobalEdition.BizCenter/Program.cs:517` | Coloca en el binario a los pendientes (`PendingPlacements`) con más de 30 días desde el alta. | `PlacementService.PlaceBulkAsync`, uno a uno bajo candado. `MLMConquerorGlobalEdition.BizCenter/Jobs/AutoPlacementJob.cs:13-80` |
| `ProcessRankQueueJob` (`process-rank-queue`) | RankEngine / `rank` | `*/5 * * * *` | `MLMConquerorGlobalEdition.RankEngine/Program.cs:252` | Evalúa los rangos encolados. | Fuera del alcance de este documento. |
| `RankEvaluationSweepJob` (`rank-evaluation-sweep`) | RankEngine / `rank` | `30 3 * * *` (03:30) | `MLMConquerorGlobalEdition.RankEngine/Program.cs:261` | Evalúa a todos (más allá de 10 niveles). | — |

Lanzamiento manual: `api/v1/signups/admin/jobs/*` (sección 3.4) para concursos y Builder; `/api/v1/dev/drain-deltas` y `/api/v1/dev/entrax/sweep` solo en Development; el panel `/hangfire` permite "Trigger now".

---

## 6. Reglas de negocio y parámetros

### 6.1 Dónde vive cada regla

| Regla | Valor actual | Dónde vive | Cómo se cambia |
|---|---|---|---|
| Edad mínima ambassador | 18 años (validador: 18-120) | Código: `SignupAmbassadorHandler.cs:56-59`, `AmbassadorSignupRequestValidator.cs:133-141` | Código + pruebas |
| Contraseña | mín. `PasswordMinLength`, dígito, mayúscula, minúscula y especial (validador); Identity: 8, dígito, mayúscula | `MLMConquerorGlobalEdition.SignupAPI/DTOs/Validation/ValidationPatterns.cs`; `Program.cs:52-61` | Código |
| SSN obligatorio | País `US` | `AmbassadorSignupRequestValidator.cs:93-104`, `MemberSignupRequestValidator.cs` | Código |
| Patrocinador | Debe existir y estar `Active` (por slug o `MemberId`); sin patrocinador = raíz nueva | `SignupAmbassadorHandler.cs:89-102` | Código |
| Formato de `MemberId` | `AMB-` / `MBR-` + 6 dígitos al azar, 100 intentos | `SignupAmbassadorHandler.cs:423-433`, `SignupMemberHandler.cs:297-307` | Código |
| Productos por país | Filas activas de `CountryProducts`; sin filas, todos | Base: `CountryProducts` | Admin / base |
| Precio de la línea y total del pedido | `SetupFee + MonthlyFee` por producto | `SelectProductsHandler.cs:101,108`; base: `Products` | Base (precios) o código (fórmula) |
| Nivel del pedido | El más alto de sus productos | `MLMConquerorGlobalEdition.Repository/Queries/OrderMembershipLevelQueries.cs:37-48` | Código |
| Duración del primer periodo | 1 mes desde la activación | `SignupActivationService.cs:60-62` | Código |
| Antifraude | 3 intentos en 24 h por `VisitorId` | `appsettings`: `FraudGuard:DuplicateThreshold`, `FraudGuard:WindowHours` (no están en `appsettings.json`; valen los defaults de `FraudFingerprintService.cs:30-31`) | Configuración; desbloquear marcando `Cleared` |
| Métodos de pago admitidos | Token, Crypto, Entrax; tarjeta con interruptor; descuento nunca | `CompleteSignupHandler.cs:181-193` | Código |
| Tarjeta en el alta | **Apagada** | `appsettings`: `Signup:CardEnabled` (`MLMConquerorGlobalEdition.SignupAPI/appsettings.json:128`), lectura en `SignupCardPayments.cs:14` (falla cerrado, se lee en cada llamada) | Configuración. No encender en producción sin cobro real con 3DS. |
| Subida de nivel autoservicio | **Apagada** | `appsettings`: `Membership:UpgradeEnabled` (`appsettings.json:132`) | Configuración |
| Monedas cripto | BTC, ETH, USDT | `MLMConquerorGlobalEdition.SharedKernel/Billing/TokenPurchaseContracts.cs:19` | Código |
| Direcciones cripto | por moneda | Base: `GlobalParameters` `Crypto.DepositAddress.*` / `Crypto.DepositNetwork.*` (Admin → Global Parameters) | Admin |
| Entrax | apagado; países `RU`; tolerancia de callback 60 min; ventana de pago tardío 120 min; gracia de caducidad local 10 min; consulta a Entrax cada 15 s; 50 pagos por barrido | `appsettings`: sección `Entrax` (`appsettings.json:134-146`), defaults en `MLMConquerorGlobalEdition.Repository/Services/Entrax/EntraxOptions.cs:14-50`. `KeyId`/`Secret` por variables de entorno o Secrets Manager | Configuración. Apagar = `Enabled=false`, nunca quitar credenciales. |
| Línea que recibe aviso y rango inmediato | 10 niveles | `MLMConquerorGlobalEdition.Domain/Services/GenealogyUpline.cs:9` | Código |
| Candado del patrocinador | 15 s | `GenealogyChildrenGate.cs:24` | Código |
| Plazo de colocación manual | 30 días desde el alta | `MLMConquerorGlobalEdition.SignupAPI/Features/Placement/Commands/PlaceMember/PlaceMemberHandler.cs:58`; `AutoPlacementJob.cs:29` | Código (dos sitios) |
| Recolocación | máx. 2, dentro de 72 h de la primera colocación | `MLMConquerorGlobalEdition.SignupAPI/Features/Placement/Commands/UnplaceMember/UnplaceMemberHandler.cs:39,43` | Código |
| Ventana de reversión por cancelación | 14 días desde el pedido de alta | `MLMConquerorGlobalEdition.SignupAPI/Features/Membership/Commands/CancelMembership/CancelMembershipHandler.cs:110`; `ProcessScheduledCancellationsJob.cs:169` | Código (dos sitios) |
| Rol que confirma cripto y Re-check | Admin, SuperAdmin, SupportLevel3, BillingManager | `MLMConquerorGlobalEdition.SharedKernel/Constants/AppRoles.cs:36` | Código |
| Vida de tokens JWT | acceso 15 min, refresh 30 min | `appsettings`: `Jwt:AccessTokenExpiryMinutes`, `Jwt:RefreshTokenExpiryMinutes` | Configuración |

### 6.2 Comisiones que nacen del alta

**Regla fija: una comisión se enciende o se apaga solo con `CommissionTypes.IsActive` (en la base o desde el admin), nunca con `appsettings`.** Todos los cálculos de abajo filtran por `IsActive`.

| Comisión | Cuándo | Quién cobra | Importe | Dónde |
|---|---|---|---|---|
| **Member Bonus** (categoría 1) | Activación del alta con nivel ≥ 2 | Patrocinador directo | `Amount` (o `AmountPromo` si hay promo de producto con `TriggerSponsorBonus`), si no `Percentage` del total; tipo con `LevelNo` = nivel del pedido | `MLMConquerorGlobalEdition.SignupAPI/Services/SponsorBonusService.cs:33-90` |
| **Builder Bonus** (categorías 6 y 7) | Igual | Línea de patrocinio, del más cercano al más lejano, **solo calificados** | Tramo por rango de por vida menos lo ya pagado debajo (diferencial); un no calificado no cobra y su tramo sube | `SponsorBonusService.cs:95-156`; calificado en `MLMConquerorGlobalEdition.Repository/Services/Teams/QualificationService.cs:3-12` (membresía actual activa y alta < 12 meses, anualidad pagada o `KeepQualified`) |
| **Fast Start Bonus** (categoría 2, `TriggerOrder` 1-3) | Activación de un recluta Elite/Turbo (nivel 3 o 4) cuando ya hay otro Elite/Turbo activo en la misma ventana abierta del patrocinador | Patrocinador directo | `ActiveAmount / 2` ahora; la otra mitad en partes `OnHold` por recluta, hasta la recompra del mes siguiente + 14 días | `MLMConquerorGlobalEdition.SignupAPI/Services/FastStartBonusService.cs:13,19-192`; `RebillHolds.cs:14-22` |
| **Puntos de concurso** | Barrido, pedidos completados en la ventana del concurso | Patrocinador y toda su línea | VIP 1, Elite 6, Turbo 6 | `ContestPointsSweepJob.cs:36-41` |

Valores de la base local el 29-nov-2026 (pueden diferir en otros entornos): Member Bonus VIP 20, Elite 40, Turbo 40; FSB W1/W2/W3 150 cada uno (se paga 75 + 75 retenido); Builder Elite 60 base y 10-125 por rango; Builder Turbo (cat. 7) 60 base y 10-125 por rango; `PaymentDelayDays = 4`. Inactivos: `Builder Bonus – Turbo` (cat. 6 nivel 4), `Builder Bonus Turbo – VIP` y `– Elite`.

Idempotencia: el índice único `(SourceOrderId, CommissionTypeId)` en `CommissionEarnings` y la lectura de lo ya pagado antes de insertar. La reversión (`SponsorBonusService.TryReverseAsync`, `:159-231`) cancela las `Pending` y, para las `Paid`, crea la inversa con `CommissionTypes.ReverseId`. **Solo revierte tipos `IsSponsorBonus`**: el FSB no se revierte por cancelación.

---

## 7. Dónde revisar si hay un error

Primero, siempre: el `traceId` de la respuesta (`ApiResponse`) y buscarlo en `ErrorLogs.TraceId` y en los logs del contenedor de SignupAPI.

| Síntoma | Dónde mirar |
|---|---|
| `400 SIGNUP_BLOCKED` al crear el alta | `SignupRiskFingerprints` por `VisitorId` / `IpAddress`, `IsFlagged=1`, `FlagReason = DUP_VISITOR_3_IN_24H`. Marcar `Cleared=1` libera. Log `Fingerprint flagged`. |
| `400 SPONSOR_NOT_FOUND` aunque la pantalla mostró al patrocinador | `validate-sponsor` no mira el estado; la fase 1 exige `MemberProfiles.Status = Active` (1). Revisar el estado del patrocinador. |
| `400 EMAIL_TAKEN` y la persona dice que nunca terminó | Existe un `AspNetUsers` con ese correo de una fase 1 anterior. Ver `api/v1/admin/signups/pending` y `Orders` en `Pending` del `MemberProfiles` con ese `Email`. |
| `400 INTERNAL_ERROR` "An unexpected error occurred" en la fase 1 | `ErrorLogs` con `CodeSection = SignupAmbassadorCommand` o `SignupMemberCommand`. Causa típica: sitio replicado ya tomado (`DuplicateReplicateSiteException`, la atrapa `ErrorHandlingBehavior` antes que el middleware de dominio), o `DbUpdateException` tras agotar 5 reintentos. |
| `400 IDENTITY_CREATE_FAILED` | El perfil, pedido y nodo **ya se guardaron**; falló Identity. Buscar `MemberProfiles` con ese correo sin `AspNetUsers` (huérfano). |
| `409 SIGNUP_SPONSOR_BUSY` / `503 SIGNUP_SPONSOR_NOT_READY` | Candado `genealogy-children:{patrocinador}` ocupado más de 15 s, o el nodo vigente del patrocinador en `GenealogyTree` sin `Node`. |
| `400 PRODUCT_NOT_ALLOWED_IN_COUNTRY` / `NO_VALID_PRODUCTS` | `CountryProducts` del país (`Countries.Iso2 = MemberProfiles.Country`) y `Products.IsActive`. |
| `400 NO_PRODUCTS_SELECTED` | `OrderDetails` del `signupId` vacío; la fase 2 falló o no se llamó. |
| `400 CARD_PAYMENTS_DISABLED` | `Signup:CardEnabled` no es `true`. Esperado. |
| `400 CRYPTO_ADDRESS_NOT_CONFIGURED` | `GlobalParameters` `Crypto.DepositAddress.{MONEDA}` vacío. La pantalla usa una caché de 60 s. |
| `400 TOKEN_NOT_VALID` / `TOKEN_PRODUCT_MISMATCH` / `409 TOKEN_BUSY` | `TokenTransactions` por `ReferenceId` (estado, dueño, `UsedOnOrderId`); `TokenTypeProducts` del tipo. Log de `TokenRedemptionService` con el motivo. `TOKEN_BUSY`: otra operación de fondos del dueño en curso, reintentar. |
| Alta con cripto que nunca se activa | `CryptoPaymentConfirmations` (`Status = 1 AwaitingPayment`) y `Orders.Status = 3`; pantalla de altas en cripto del admin. |
| `409 CRYPTO_PAYMENT_CANCELLED` | El alta se pagó con Entrax; la confirmación quedó `Cancelled`. No aplicar la transferencia. |
| Entrax: el QR no sale (`502 ENTRAX_UNAVAILABLE`) | `EntraxApiCalls` del intento, log de `EntraxSignupCheckout` (`QR_AMOUNT_MISMATCH`, `PROVIDER_MISMATCH`), configuración `Entrax:*`. |
| Entrax: pagó y no se activó | `EntraxPayments` del pedido (`Status`, `LastCheckedAt`, `ExternalPaymentId`); log `Critical` de `EntraxSignupSettlement` si pasó a `ToReview` (importe, moneda o pedido ya activado); job `entrax-signup-sweep` en `/hangfire`; Re-check desde el admin. Callback rechazado: log del controlador (401 firma, 400 `STALE_CALLBACK`). |
| Pagó pero no puede entrar al portal | `AspNetUsers.IsActive` / `EmailConfirmed`. Un Re-check de un pago ya `Paid` repara el usuario (`SignupUserActivation`). |
| Activo pero el patrocinador no ve el tamaño de equipo | `MemberStatisticDeltas` con `IsApplied = 0` del patrocinador; job `apply-member-statistic-deltas` en `/hangfire` (cola `signups`, solo lo ejecuta SignupAPI). |
| Activo pero sin puntos en piernas | `DualLegDeltas` pendientes y `DualLegDeltaDeadLetters`; job `apply-dual-leg-deltas` (BizCenter). Si el miembro no está colocado, sus puntos esperan a la colocación. |
| No aparece en el árbol binario | Normal hasta su colocación: `DualTeamTree` sin fila. `PendingPlacements` / pantalla de colocaciones pendientes; `AutoPlacementJob` corre cada 6 h y solo coloca tras 30 días. |
| Rango no se actualiza | `RankEvaluationQueue` (`IsProcessed`), job `process-rank-queue` (RankEngine). |
| Falta el Member/Builder Bonus | `CommissionEarnings` por `SourceOrderId`; `CommissionTypes.IsActive`; calificación del upline (`QualificationService`); nivel del pedido (≥ 2). El barrido `builder-bonus-sweep` repone en 7 días. Log `Builder Bonus sweep: error processing order`. |
| Falta el FSB | `CommissionCountDowns` del patrocinador (por `UserId`), ventanas y nivel 3/4 de ambos reclutas activos; job `fsb-sweep`. Mitades retenidas: `CommissionEarnings.Status = OnHold` con `RebillDeadline`. |
| Comisión duplicada (raro) | El índice único lo impide para la primera mitad; buscar en `ErrorLogs` choques de `IX_CommissionEarnings_SourceOrderId_CommissionTypeId`. |
| Un job "no corre" | `/hangfire`: el job debe estar en la cola del servicio que lo ejecuta (`signups`, `bizcenter`, `rank`). Sin `QueueName` el job se queda en `default` sin trabajador (`Program.cs:458-463`). |
| La página de alta tarda o se ve sin datos al primer pintado | `SignupApiBaseUrl` del host `Signups`; `/health/cache` de SignupAPI (`memoryFallback = true` → Redis caído). |

---

## 8. Dónde modificar

| Quiero cambiar… | Archivo o tabla | Pruebas a correr |
|---|---|---|
| Campos o validaciones del formulario | `MLMConquerorGlobalEdition.SignupAPI/DTOs/*Request.cs`, `DTOs/Validators/*`, `DTOs/Validation/ValidationPatterns.cs`; pantallas `Signups.Client/Pages/Signup.razor` y `MemberJoin.razor` | `Validators/*`, `CamposDeLaFase1BloqueadosTests`, `Features/Signups/SignupAmbassadorHandlerTests`, `SignupMemberHandlerTests` |
| Qué se crea en la fase 1 | `SignupAmbassadorHandler.cs`, `SignupMemberHandler.cs` | `SignupAmbassadorHandlerTests`, `SignupMemberHandlerTests`, `NombreDeSitioVacioTests`, `AltaSinNodoOCandadoOcupadoTests`, `SqlServerAltasConcurrentesTests` |
| Edad mínima | `SignupAmbassadorHandler.cs:58` y `AmbassadorSignupRequestValidator.cs:140` (los dos) | `AmbassadorSignupRequestValidatorTests`, `SignupAmbassadorHandlerTests` |
| Ventanas del FSB | `SignupAmbassadorHandler.cs:253-268` (iniciales), `FastStartBonusService.cs:177-191` y `FastStartBonusSweepJob.cs:266-284` (avance) | `Services/FastStartBonusServiceTests`, `Jobs/FastStartBonusSweepJobTests` |
| Niveles que dan FSB | `FastStartBonusService.cs:13` y `FastStartBonusSweepJob.cs:28` (los dos) | Las mismas |
| Importe de cualquier bono | `CommissionTypes.Amount` / `AmountPromo` / `Percentage` en la base o admin | `SponsorBonusServiceTests`, `FastStartBonusServiceTests` |
| Encender o apagar un bono | **Solo `CommissionTypes.IsActive`** | — |
| Regla del diferencial o de calificado del Builder | `SponsorBonusService.cs:95-156` **y** `BuilderBonusSweepJob.cs:248-330` (misma regla en dos sitios); `QualificationService.cs` | `SponsorBonusServiceTests`, `BuilderBonusSoloCalificadosTests` |
| Productos por país | Tabla `CountryProducts` | `SelectProductsHandlerTests` |
| Precio o puntos de un producto | Tabla `Products` (`SetupFee`, `MonthlyFee`, `QualificationPoins`) | — |
| Fórmula del total del pedido | `SelectProductsHandler.cs:101,108` (y revisar `GetProductsHandler.cs:76,103`, que muestra otro precio) | `SelectProductsHandlerTests` |
| Métodos de pago admitidos | `CompleteSignupHandler.cs:181-193`, `DTOs/PaymentMethodType.cs`; pestañas en `Signups.Client` | `MetodosAdmitidosEnElAltaTests`, `TarjetaApagadaEnElAltaTests`, `DescuentoCerradoEnElAltaTests`, `Entrax/PestanaDeTarjetaDelAltaTests`, `Entrax/OpcionesDePagoDelAltaTests` |
| Encender la tarjeta | `Signup:CardEnabled` (solo con cobro real 3DS) | `TarjetaApagadaEnElAltaTests`, `Billing/TokenizacionDeTarjetaTests` |
| Monedas cripto | `TokenPurchaseContracts.cs:19` (compartido con Billing) y direcciones en `GlobalParameters` | `AltaPorCriptoTests`, `CriptoDeTokensNoEsUnAltaTests` |
| Quién confirma cripto o hace Re-check | `AppRoles.CryptoPaymentApprovers` | `ConfirmarCobroEnCriptoRolesTests`, `Entrax/EntraxSignupsControllerTests` |
| Qué hace la activación | `SignupActivationService.cs` (único sitio para las tres vías) | `ActivacionUnDeltaPorAltaTests`, `SignupRankInputsTests`, `NivelDeAltaGuardadoTests`, `Entrax/ActivarAltaPendienteTests`, `Entrax/UnPedidoSeActivaUnaVezTests`, `CompleteSignupHandlerTests` |
| Duración del primer periodo | `SignupActivationService.cs:60-62` | `CompleteSignupHandlerTests` |
| Puntos por membresía activa | `MLMConquerorGlobalEdition.Repository/Services/Teams/MembershipPointsDeltas.cs` | `Features/Membership/Puntos*Tests`, `SqlServerCandadoDePuntosTests` |
| Entrax (países, tiempos, lote) | `appsettings` sección `Entrax` | `Entrax/EntraxOptionsTests`, `EntraxConfiguracionTests`, `EntraxSignupSweepJobTests` |
| Lógica de liquidación Entrax | `MLMConquerorGlobalEdition.SignupAPI/Services/Entrax/EntraxSignupSettlement.cs` | `Entrax/EntraxSignupSettlementTests`, `LiquidacionSimultaneaTests`, `SqlServerEntraxSettlementTests`, `QrSustituidoTests` |
| Antifraude | `FraudGuard:*` en configuración o `FraudFingerprintService.cs` | `Services/FraudFingerprintServiceTests` |
| Plazo de colocación | `PlaceMemberHandler.cs:58` **y** `AutoPlacementJob.cs:29` | `Features/Placement/PlaceMemberHandlerTests`; BizCenter.Tests `Binario/*`; AdminAPI.Tests `Features/Placement/*` |
| Ventana de reversión de 14 días | `CancelMembershipHandler.cs:110` **y** `ProcessScheduledCancellationsJob.cs:169` | `Features/Membership/CancelMembershipHandlerTests` |
| Frecuencia de un job | `MLMConquerorGlobalEdition.SignupAPI/Program.cs:446-493` (o el `Program.cs` del servicio dueño); zona `HoraNuevaYork.Zona` | — |
| Puntos de concurso por nivel | `ContestPointsSweepJob.cs:36-41` | No encontré pruebas de este job |

---

## 9. Pruebas

### 9.1 Cómo correrlas

```bash
# Todo el proyecto de pruebas del alta
dotnet test MLMConquerorGlobalEdition.Signups.Tests

# Solo un área
dotnet test MLMConquerorGlobalEdition.Signups.Tests --filter "FullyQualifiedName~Features.Signups"
dotnet test MLMConquerorGlobalEdition.Signups.Tests --filter "FullyQualifiedName~Entrax"
dotnet test MLMConquerorGlobalEdition.Signups.Tests --filter "FullyQualifiedName~SponsorBonusService|FullyQualifiedName~FastStartBonus"
```

- La mayoría usa EF InMemory (`Helpers/InMemoryDbHelper.cs`), Moq y FluentAssertions.
- Las marcadas `[SqlServerFact]` corren contra la base local `MLMConquerorGlobalEditionDb` (o la de la variable `MLM_TEST_SQLSERVER`), escriben datos sintéticos y los borran; si no hay SQL Server o la base no tiene la migración del binario, se **saltan** (no fallan). `MLMConquerorGlobalEdition.Signups.Tests/Helpers/SqlServerPrueba.cs:11-50`.
- InMemory no tiene UPDATE condicional ni `sp_getapplock`: la exclusión real (reclamo del pedido, candado del patrocinador) solo la prueban las `SqlServer*`.

### 9.2 Qué cubre cada grupo (`MLMConquerorGlobalEdition.Signups.Tests`)

| Carpeta / archivo | Cubre |
|---|---|
| `Features/Signups/SignupAmbassadorHandlerTests`, `SignupMemberHandlerTests`, `NombreDeSitioVacioTests` | Fase 1: edad, correo, patrocinador, nivel, sitio replicado vacío y duplicado, nodos. |
| `Features/Signups/AltaSinNodoOCandadoOcupadoTests`, `SqlServerAltasConcurrentesTests` | 409/503 del árbol; diez altas simultáneas bajo un patrocinador (SQL Server). |
| `Features/Signups/SelectProductsHandlerTests`, `NivelDeAltaGuardadoTests` | Fase 2, restricción por país, nivel de alta. |
| `Features/Signups/CompleteSignupHandlerTests`, `MetodosAdmitidosEnElAltaTests`, `TarjetaApagadaEnElAltaTests`, `DescuentoCerradoEnElAltaTests`, `CanjeDeTokenEnElAltaTests`, `AltaPorCriptoTests`, `CriptoDeTokensNoEsUnAltaTests`, `ConfirmarCobroEnCriptoRolesTests` | Fase 3 por método, interruptores, canje, cripto y roles. |
| `Features/Signups/ActivacionUnDeltaPorAltaTests`, `SignupRankInputsTests` | Lo que deja la activación para estadísticas y rango. |
| `Features/Signups/ValidateSponsorHandlerTests`, `ValidateReplicateSiteHandlerTests`, `GetMembershipLevelsHandlerTests`, `Features/Tokens/ValidateTokenHandlerTests` | Consultas de apoyo. |
| `Entrax/*` (30 archivos) | Checkout, callback y firma, liquidación (también simultánea y en SQL Server), barrido, QR sustituido, caducidad local, reparación del usuario, opciones de pago, flujo de pantalla. |
| `Services/SponsorBonusServiceTests`, `BuilderBonusSoloCalificadosTests`, `FastStartBonusServiceTests`, `TokenRedemptionServiceTests`, `FraudFingerprintServiceTests` | Bonos, calificados, canje, antifraude. |
| `Jobs/FastStartBonusSweepJobTests`, `Jobs/ApplyMemberStatisticDeltasJobTests` | Barrido FSB y vaciado de estadísticas. |
| `Features/Placement/*` | Colocación, baja, validación, concurrencia (SQL Server). |
| `Features/Membership/*` | Cancelación, subida apagada, bajada, puntos por membresía, cambios concurrentes. |
| `Validators/*` | Validadores de DTO. |
| `CamposDeLaFase1BloqueadosTests`, `Billing/*`, `Middleware/RebotePortalSessionBounceTests`, `Middleware/ConfiguracionDelClienteTests`, `SignupsClientLigeroTests` | Pantallas: campos bloqueados, tokenización en el navegador, rebote de sesión, configuración del cliente. |
| `Webhooks/*` | Devolución o contracargo de la pasarela cancela la membresía. |

Otras pruebas relacionadas: `MLMConquerorGlobalEdition.BizCenter.Tests/Binario/*` (colocación y autocolocación), `MLMConquerorGlobalEdition.AdminAPI.Tests/Features/Placement/*`, `MLMConquerorGlobalEdition.Billing.Tests` (Spreedly, cobro recurrente).

No encontré pruebas de `BuilderBonusSweepJob` (más allá de la regla de calificados compartida), de `ContestPointsSweepJob` ni de `ProcessScheduledCancellationsJob`.

---

## 10. Riesgos y puntos dudosos detectados

Ninguno se ha corregido; se dejan anotados para decidir.

1. **Precio en pantalla distinto del total cobrado.** `GetProductsHandler` muestra `SetupFee` si es mayor que 0 (si no, `MonthlyFee`) (`MLMConquerorGlobalEdition.SignupAPI/Features/Signups/Queries/GetProducts/GetProductsHandler.cs:76,103`), pero el pedido suma `SetupFee + MonthlyFee` (`SelectProductsHandler.cs:101,108`). Con los datos locales, Elite se muestra en 239,97 y el pedido suma 359,94 (Turbo 489,94 frente a 609,91). El QR de Entrax y el `AmountDue` de cripto usan el total del pedido. Hay que confirmar cuál es el correcto.
2. **Huérfanos si falla Identity.** Perfil, pedido, suscripción y nodo se guardan antes de crear el usuario de Identity (`SignupAmbassadorHandler.cs:334` frente a `:387`). Si `CreateAsync` falla (por ejemplo, dos altas simultáneas con el mismo correo: `EMAIL_TAKEN` solo mira Identity y `MemberProfiles.Email` no es único), queda un `MemberProfiles` `Pending` con su nodo en el Enrollment Tree y sin usuario. El aviso push a la línea ya salió.
3. **Sitio replicado duplicado = error genérico.** `DuplicateReplicateSiteException` la atrapa `ErrorHandlingBehavior` (devuelve `INTERNAL_ERROR` y escribe `ErrorLogs`) antes de que llegue a `DomainExceptionMiddleware`. La prueba del handler solo comprueba que lanza. La pantalla valida antes con `validate-replicate-site`, así que solo pasa en carreras.
4. **`validate-sponsor` no mira el estado**, la fase 1 sí exige `Active` (`MLMConquerorGlobalEdition.SignupAPI/Features/Signups/Queries/ValidateSponsor/ValidateSponsorHandler.cs:18-20` frente a `SignupAmbassadorHandler.cs:95`).
5. **Alta sin patrocinador crea una raíz nueva** en los dos árboles, por una ruta anónima (`/ambassador-join` sin slug). No encontré ninguna regla que lo restrinja.
6. **Nivel de la suscripción sin validar contra los productos.** La suscripción toma `MembershipLevelId` del cuerpo de la fase 1; la fase 2 no lo contrasta con los productos elegidos. Los bonos usan el nivel de los productos del pedido; la suscripción, el del cuerpo.
7. **`BuilderBonusSweepJob` mira todos los pedidos `Completed` de 7 días con nivel 2-4**, no solo los de alta (`BuilderBonusSweepJob.cs:85-109`). Si un pedido de renovación lleva un producto de membresía, el barrido podría pagarle Member/Builder Bonus. No lo verifiqué contra los pedidos que genera el cobro recurrente.
8. **Promociones distintas en el alta y en el barrido.** El alta usa `ProductCommissionPromos` (`AmountPromo` por categoría) y el barrido usa multiplicadores de `CorporatePromos`. Como el alta escribe primero, el barrido no corrige; pero si el alta falla y repone el barrido, el importe puede ser otro.
9. **La cancelación en 14 días no revierte el FSB** (`TryReverseAsync` solo toca `IsSponsorBonus`).
10. **`RankEvaluationQueue` se llena en la fase 1, antes del pago**, para 10 niveles. Inofensivo (re-evalúa), pero carga la cola con altas que pueden no pagarse.
11. **`CommissionCountDowns.MemberId` sin índice** (solo existe en `MemberId1`): la búsqueda del contador en `FastStartBonusService` recorre la tabla (119.443 filas en local) en cada activación de un recluta Elite/Turbo.
12. **`PendingPlacements` no filtra por tipo ni estado**: incluye clientes (`ExternalMember`) y altas `Pending` sin pagar con patrocinador; `AutoPlacementJob` los colocaría en el binario a los 30 días. No verifiqué si `PlacementService.PlaceBulkAsync` los descarta después.
13. **Reglas repetidas en dos sitios** (riesgo de que diverjan): niveles FSB, plazo de 30 días, ventana de 14 días y diferencial del Builder (ver sección 8).
14. **Tarjeta**: encender `Signup:CardEnabled` hoy activa membresía y comisiones **sin cobrar** (`SignupCardPayments.cs:3-11`). Bloqueante de producción.
