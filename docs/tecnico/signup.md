# Signup: alta de ambassadors y clientes

Alcance: el alta de punta a punta, desde las pantallas de `Signups` hasta la activación, la colocación en los árboles, los puntos, las comisiones que nacen del alta y los procesos recurrentes que la completan.

Última revisión: 29-nov-2026 (estado de `master` en 65d9ae4: correcciones del alta 28e8862, reverso único 23ce3cb, bonos con una sola regla 98bd329 y hora de Nueva York 2f367af)

Todas las rutas son relativas a la raíz del repositorio. Las citas `archivo:línea` se tomaron del código en `master` (65d9ae4) el día de la revisión; si el archivo cambió, busca el nombre del método citado.

---

## 1. Qué es y cómo funciona

### 1.1 En pocas palabras

El alta es un asistente de tres pasos contra `SignupAPI`:

1. **Fase 1, crear el alta** (`POST api/v1/signups/ambassador` o `.../member`). Se crean, en estado *pendiente* y **en una sola transacción**, el perfil del miembro, un pedido vacío, una suscripción, el nodo en el **Enrollment Tree** (árbol de patrocinio, tabla `GenealogyTree`) y el usuario de Identity **inactivo**; si algo falla (también Identity) no queda nada guardado. El id del pedido es el `signupId` de los pasos siguientes.
2. **Fase 2, elegir productos** (`POST api/v1/signups/{signupId}/select-products`). Se escriben las líneas del pedido y su total (cuota de alta + primera mensualidad), se alinea el nivel de la suscripción con el producto de nivel más alto y se calcula el nivel de membresía del alta.
3. **Fase 3, pagar y completar** (`POST api/v1/signups/{signupId}/complete`). Según el método de pago:
   - **Token**: se canjea el código y se **activa en el acto**.
   - **Tarjeta y Entrax se encienden en el admin** (Billing → Signup Payment Methods, 30-nov-2026, decisión de Nick: los cobros del alta se controlan desde el admin, no desde appsettings); la pantalla también muestra qué ofrece el alta de verdad (`GET api/v1/signups/payment-options/status`, solo SuperAdmin/Admin/BillingManager; guardar, solo SuperAdmin, con fila en `AuditTracking`).
   - **Tarjeta**: hacen falta dos llaves: `Signup.CardEnabled = true` en el admin (Billing → Signup Payment Methods, `GlobalParameters`; apagado por defecto) **y** una pasarela que cobre de verdad (`ISignupCardGateway.ChargesRealMoney`). Hoy la registrada es `StubSignupCardGateway`, que no cobra: con el interruptor encendido el alta con tarjeta se **rechaza** (`503 CARD_GATEWAY_NOT_CHARGING`, queda en `ErrorLogs`). Con una pasarela real se cobra el total antes de activar y un rechazo no activa (`402 CARD_DECLINED`). Las credenciales de Spreedly se cargan en el admin, Billing → API Credentials (30-nov-2026): fila `Spreedly` por ambiente con Environment key (`ApiKeyEncrypted`), Access secret (`SecretKeyEncrypted`) y SCA provider key para 3DS Global (`AdditionalSecretEncrypted`). Decisión de Nick (30-nov-2026): Spreedly reparte los cobros entre los gateways por dentro y los gateways nuevos se dan de alta en Spreedly, así que la pantalla ya no muestra filas por procesador (el API aún acepta su `SpreedlyGatewayTokenEncrypted`); el mapeo está en `Domain/Entities/Billing/CredencialesSpreedly.cs`. Quién elige el gateway se fija en el admin, Billing → Gateways (`GlobalParameters` `Billing.CardRouting`, migración `RuteoDeTarjetaPorSpreedly`): **Spreedly** (por defecto) manda todo cobro a Spreedly sin gateway token (`CardProcessor.SpreedlyWorkflow`, un paso en USD sin fallback; la compra iría a `POST /v1/transactions/purchase.json` con el *Workflow key* opcional de la fila `Spreedly`, guardado cifrado en `MerchantIdEncrypted`; vacío = Default Workflow del entorno) y **Rules** enciende el motor de ruteo propio (Routing Rules, Country Groups, Currency Policies), que se conserva como alternativa; esas pantallas muestran "Not in use" mientras manda Spreedly. `SpreedlyCardGatewayService` (aún stub) busca las filas por `ServiceKey` **y** ambiente: el de `Billing:Spreedly:Environment` (`Sandbox` por defecto solo en Development; fuera de Development es obligatorio con `Billing__Spreedly__Environment`, y sin él el cobro con tarjeta falla con `SPREEDLY_ENVIRONMENT_NOT_CONFIGURED`; no se valida al arrancar para no tumbar pagos ni tokens).
   - **Cripto**: el pedido queda en `Processing` y se espera a que alguien de la casa confirme a mano el cobro (`confirm-crypto-payment`).
   - **Entrax** (rublos por SBP): el pedido queda en `Processing`, se emite un QR y la activación llega cuando Entrax dice "paid" (callback, pantalla, barrido o Re-check del admin).
   - **Código de descuento**: siempre rechazado (no existe sistema de códigos).

**Activar** significa, siempre en el mismo sitio (`SignupActivationService.ActivateAsync`): pedido `Completed`, miembro `Active`, suscripción `Active` por un mes, una fila de estadísticas para la línea de patrocinio, la cola de rango de la línea (10 niveles), Member Bonus y Builder Bonus, Fast Start Bonus si aplica y alta en el cobro recurrente. Los **puntos** del producto suben solos por un interceptor de EF al pasar la suscripción a `Active`.

**Sin patrocinador** (enlace sin slug) el alta se asigna al **miembro corporativo** (`GlobalParameters` `Signup.CorporateSponsorMemberId` o, si falta, `ROOT001` de `RootAmbassadorSeeder`); si el corporativo no existe o no está activo, el alta falla cerrada con `503 CORPORATE_SPONSOR_NOT_CONFIGURED`. Ya no nace ninguna raíz nueva en los árboles.

La **colocación en el Dual Team** (árbol binario, `DualTeamTree`) no ocurre en el alta. El patrocinador o el propio miembro la hacen a mano en 30 días (`ReglasDelAlta.PlazoDeColocacionDias`); si no, la hace `AutoPlacementJob` (BizCenter) al vencer el plazo, solo para ambassadors activos.

### 1.2 Tipos de alta

| Alta | Endpoint | `MemberType` | Prefijo de `MemberId` | Rol de Identity | Diferencias |
|---|---|---|---|---|---|
| Ambassador | `POST api/v1/signups/ambassador` | `Ambassador` (0) | `AMB-######` | `Ambassador` | Exige 18 años; admite sitio replicado, EIN, WhatsApp, negocio; crea `CommissionCountDowns` (ventanas FSB) y la billetera por país. |
| Cliente ("member") | `POST api/v1/signups/member` | `ExternalMember` (1) | `MBR-######` | `Member` | Sin edad mínima en el handler; sin sitio replicado, sin contador FSB, sin billetera; nunca va al binario. |

Evidencia: `MLMConquerorGlobalEdition.SignupAPI/Features/Signups/Commands/SignupAmbassador/SignupAmbassadorHandler.cs:56-59` (edad), `:163` (tipo), `:381` (prefijo), `:304` (rol); `MLMConquerorGlobalEdition.SignupAPI/Features/Signups/Commands/SignupMember/SignupMemberHandler.cs:106`, `:267`, `:199`.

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
    API->>DB: una transacción: MemberProfiles, Orders, MembershipSubscriptions, GenealogyTree, CommissionCountDowns, Wallets, AspNetUsers (IsActive=false) + rol
    API-->>UI: signupId (= Orders.Id)
    UI->>API: POST signups/{id}/select-products (fase 2)
    API->>DB: OrderDetails, Orders.TotalAmount, MembershipSubscriptions.MembershipLevelId, MemberProfiles.SignupMembershipLevelId
    UI->>API: POST signups/{id}/complete (fase 3)
    alt Token o Tarjeta (solo con pasarela que cobra)
        API->>DB: canje de token / cobro + CreditCards, MemberStatistics
        API->>DB: Orders Pending→Completed (UPDATE condicional) + activación
        API->>DB: CommissionEarnings, MemberStatisticDeltas, RankEvaluationQueue, SubscriptionBillingStates, DualLegDeltas (interceptor)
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
    HF->>DB: auto-placement (6 h) coloca en DualTeamTree a los ambassadors activos que vencieron su plazo de 30 días
```

#### Fase 1: crear el alta (`SignupAmbassadorHandler` / `SignupMemberHandler`)

1. **Antifraude antes del handler.** El controlador registra la huella (`VisitorId`, IP, User-Agent) en `SignupRiskFingerprints`; si la misma huella aparece 3 veces en 24 h (configurable), responde `400 SIGNUP_BLOCKED` sin llegar al handler. `MLMConquerorGlobalEdition.SignupAPI/Controllers/SignupsController.cs:52-59`, `MLMConquerorGlobalEdition.SignupAPI/Services/FraudFingerprintService.cs:30-31,75`.
2. **Validación del DTO** (FluentValidation en el *model binding*): nombres, correo, contraseña (dígito, mayúscula, minúscula y especial), país ISO2 en mayúsculas, SSN obligatorio si el país es `US`, edad 18-120 en ambassador, `MembershipLevelId > 0`. `MLMConquerorGlobalEdition.SignupAPI/DTOs/Validators/AmbassadorSignupRequestValidator.cs:10-130`, `MemberSignupRequestValidator.cs`.
3. **Reglas del handler**: menor de 18 → `UNDERAGE`; correo ya en Identity → `EMAIL_TAKEN`; sitio replicado vacío o con espacios se guarda como `NULL`; sitio ocupado → `DuplicateReplicateSiteException` (excepción de dominio: `ErrorHandlingBehavior` la deja pasar y `DomainExceptionMiddleware` responde `422 DUPLICATE_REPLICATE_SITE`); patrocinador con `SignupSponsor.ResolveAsync`: por slug **o** `MemberId` y `Active` (si no, `SPONSOR_NOT_FOUND`), o sin referencia el corporativo (si no está activo, `CORPORATE_SPONSOR_NOT_CONFIGURED`); nivel inexistente o inactivo → `MEMBERSHIP_LEVEL_NOT_FOUND`. `SignupAmbassadorHandler.cs:56-99`; `MLMConquerorGlobalEdition.SignupAPI/Services/SignupSponsor.cs:43-65`.
4. **Construcción y guardado** en un bucle con reintento (hasta 5) ante choque de `MemberId`, de `Node` o de miembro vivo duplicado en el árbol (`SignupAmbassadorHandler.cs:114-323`):
   - `MemberProfiles` en `Pending`, `EnrollDate = ahora`, frecuencia de pago de `CompanyInfo.DefaultPayoutFrequency` (o semanal).
   - `Orders` en `Pending`, total 0, `OrderNo` de `OrderNumberHelper`.
   - `MembershipSubscriptions` en `Pending`, `ChangeReason = New`, `LastOrderId = pedido` (nivel provisional del cuerpo; la fase 2 lo alinea con los productos).
   - `GenealogyTree`: el nodo cuelga del nodo vigente del patrocinador; el cálculo del `Node` y el guardado van bajo el candado `genealogy-children:{patrocinador}` (`sp_getapplock`, 15 s), que abre la transacción del alta (`:224`). `MLMConquerorGlobalEdition.Repository/Queries/GenealogyChildrenGate.cs:22-60`.
   - Dentro de esa transacción, candado `signup-email:{CORREO}` (`sp_getapplock`, 15 s, dueño `Transaction`) y nueva comprobación del correo: dos altas con el mismo correo, aunque sea bajo patrocinadores distintos, dejan una y la otra recibe `EMAIL_TAKEN` (`:227-229`; `MLMConquerorGlobalEdition.SignupAPI/Services/SignupAccount.cs:37-48`).
   - Solo ambassador: `CommissionCountDowns` con las ventanas FSB de `ReglasDelAlta.VentanasIniciales` (W1 0-7 días, W1 extendida 0-14, W2 7-14, W3 14-21) (`:247-263`); billetera preferida `Pending` con el tipo de `CountryPayoutDefaults` del país (`:280-296`). Ninguna alta nace como raíz del binario.
   - La cola de rango **no** se llena aquí: la llena la activación (`:298`).
5. **Usuario de Identity en la misma transacción** (`:303-312`): `SignupAccount.CreateAsync` crea el usuario con `IsActive=false`, `EmailConfirmed=false` y su rol con el mismo `AppDbContext`. Si Identity falla (`EMAIL_TAKEN` por correo o usuario repetido, también por el índice único `UserNameIndex`; o `IDENTITY_CREATE_FAILED`), `SignupRollback.DiscardAsync` deshace todo (sin transacción, en InMemory, borra las filas guardadas) y no queda ningún huérfano. Solo tras confirmar sale el aviso push `DOWNLINE_ENROLLED` a la línea de patrocinio, 10 niveles, sin esperar (`:332-347`).
6. Errores del árbol y del correo: candado del patrocinador ocupado → `409 SIGNUP_SPONSOR_BUSY`; candado del correo ocupado → `409 SIGNUP_EMAIL_BUSY`; patrocinador sin `Node` → `503 SIGNUP_SPONSOR_NOT_READY`; corporativo sin configurar → `503 CORPORATE_SPONSOR_NOT_CONFIGURED`. `MLMConquerorGlobalEdition.SignupAPI/Services/SignupGenealogyErrors.cs:11-30`, `SignupsController.cs:94-101`.

`SignupMemberHandler` sigue los mismos pasos (patrocinador `:59`, candados `:165-168`, Identity `:198-199`) sin contador FSB ni billetera.

#### Fase 2: elegir productos (`SelectProductsHandler`)

- Solo sobre pedidos `Pending`. Si el pedido del alta ya está `Completed` → `409 SIGNUP_ALREADY_SETTLED`; si no existe → `SIGNUP_NOT_FOUND`. `MLMConquerorGlobalEdition.SignupAPI/Features/Signups/Commands/SelectProducts/SelectProductsHandler.cs:29-40`.
- Si el país del miembro tiene filas activas en `CountryProducts`, solo se admiten esos productos (`PRODUCT_NOT_ALLOWED_IN_COUNTRY`). Sin filas, cualquier producto activo. `:49-79`.
- Reemplaza las líneas del pedido: `UnitPrice = SetupFee + MonthlyFee`, cantidad 1; `Orders.TotalAmount` = suma (decisión de Nick: el alta cobra cuota de alta + primera mensualidad). `:91-110`.
- Alinea `MembershipSubscriptions.MembershipLevelId` (y `IsFree`, `IsAutoRenew`) con el nivel más alto de los productos elegidos; sin productos de membresía deja el de la fase 1; nivel inexistente → `MEMBERSHIP_LEVEL_NOT_FOUND`. `:115-133`.
- Guarda `MemberProfiles.SignupMembershipLevelId` = nivel más alto del primer pedido con productos de membresía. `:141-143`, `MLMConquerorGlobalEdition.Repository/Queries/SignupMembershipLevel.cs:12-29`.
- La pantalla elige productos una sola vez; tras la fase 1 los campos de esa fase quedan bloqueados (`CamposDeLaFase1BloqueadosTests`).

#### Fase 3: completar (`CompleteSignupHandler`)

Orden real de las comprobaciones (`MLMConquerorGlobalEdition.SignupAPI/Features/Signups/Commands/CompleteSignup/CompleteSignupHandler.cs`):

1. **Lista de métodos admitidos** antes de leer nada (`:206-221`): `Token`, `Crypto`, `Entrax` siempre; `CreditCard` solo si `SignupCardPayments.IsUsable` (interruptor **y** pasarela que cobra); con el interruptor encendido y la pasarela stub → `CARD_GATEWAY_NOT_CHARGING` y fila en `ErrorLogs` (`:134-148`); apagada → `CARD_PAYMENTS_DISABLED`; `DiscountCode` → `DISCOUNT_CODES_DISABLED`; cualquier otro → `PAYMENT_METHOD_NOT_SUPPORTED`.
2. **Cripto**: la moneda debe estar en `BTC`, `ETH`, `USDT` y tener dirección configurada en `GlobalParameters` (`Crypto.DepositAddress.{MONEDA}`) (`:226-238`).
3. Pedido `Pending`; si no, se explica por qué (`SIGNUP_ALREADY_SETTLED`, `ENTRAX_QR_ALREADY_ACTIVE`, `ENTRAX_PAYMENT_CONFIRMING` o `SIGNUP_NOT_FOUND`) (`:107-132`, `:240-244`).
4. Si el catálogo tiene productos activos, el pedido debe tener líneas (`NO_PRODUCTS_SELECTED`) (`:246-254`); miembro, suscripción `Pending` y usuario inactivo deben existir (`:256-272`).
5. Entrax solo si está encendido en el admin para el país (`Signup.EntraxEnabled`, `Signup.EntraxCountries`) y lo técnico está listo (`EntraxOptions.Listo`: credenciales y callback https, o el simulador) (`ENTRAX_NOT_AVAILABLE`) (`:276-279`).
6. Captura de pantalla opcional a S3 (`signups/screenshots/{MemberId}_{fecha}.{ext}`) antes del canje (`:283-292`).
7. **Token**: se toma el candado de fondos del dueño del código (`member-funds:{id}`); ocupado → `409 TOKEN_BUSY`. `TokenRedemptionService` valida (tipo, productos cubiertos, vigencia), marca la instancia `Used`, añade una fila de libro mayor y resta el saldo del dueño (`:299-344`; `MLMConquerorGlobalEdition.SignupAPI/Services/TokenRedemptionService.cs:24-145`).
8. **Tarjeta** (solo con pasarela que cobra): `ISignupCardGateway.ChargeAsync` cobra `Orders.TotalAmount` **antes** de guardar nada; rechazado → `402 CARD_DECLINED` y el pedido sigue `Pending`; aprobado → guarda `CreditCards` con los tokens de la pasarela, sin CVV (`:346-375`).
9. Crea la fila de `MemberStatistics` del nuevo con puntos a 0 si no existe (`:393-403`).
10. **Entrax**: `EntraxSignupCheckout.StartAsync` pasa el pedido a `Processing`, guarda `EntraxPayments` y pide el QR; devuelve los datos del QR (`:405-422`).
11. **Cripto**: pedido a `Processing`, miembro y suscripción siguen `Pending`, fila `CryptoPaymentConfirmations` en `AwaitingPayment`; sin tokens de sesión (`:424-472`).
12. **Token / tarjeta**: en una transacción, `SignupOrderClaim.TryCompleteFromPendingAsync` (UPDATE condicional `Pending → Completed`); si otro pago ganó → `409 SIGNUP_ALREADY_SETTLED`. Luego `ActivateAsync` y `SaveChanges` (`:477-499`).
13. Usuario activo y correo confirmado, tokens JWT y refresh (hash SHA-256 guardado) (`:522-531`).

#### La activación (`SignupActivationService`)

`MLMConquerorGlobalEdition.SignupAPI/Services/SignupActivationService.cs:39-125`:

| Paso | Qué escribe | Línea |
|---|---|---|
| Pedido `Completed`, miembro `Active`, nivel de alta recalculado | `Orders`, `MemberProfiles` | `:48-56` |
| Suscripción `Active`, `StartDate = ahora`, `EndDate` y `RenewalDate = ahora + 1 mes` | `MembershipSubscriptions` | `:61-67` |
| Una fila `SponsorLine` sobre el patrocinador: `EnrollmentTeamSizeDelta = 1`, `QualifiedSponsoredMembersDelta = 1` | `MemberStatisticDeltas` | `:82-93` |
| Una fila `Enrollment` por ascendiente de la línea de patrocinio, hasta 10 niveles (`GenealogyUpline.EnrollmentLevels`), ya con el alta pagada | `RankEvaluationQueue` | `:97-108` |
| Member Bonus + Builder Bonus diferencial (`BonoDePatrocinio`) | `CommissionEarnings` | `:114-116` |
| Fast Start Bonus (`FastStartReglas`: mitad ahora, mitad retenida) | `CommissionEarnings`, `CommissionCountDowns` | `:118-120` |
| Alta en cobro recurrente (guarda por su cuenta) | `SubscriptionBillingStates` | `:124` |
| Puntos del producto a `PersonalPoints`, línea de patrocinio y piernas del binario (interceptor al guardar) | `MemberStatistics`, `MemberStatisticDeltas`, `DualLegDeltas` | `MLMConquerorGlobalEdition.Repository/Services/Teams/MembershipPointsDeltas.cs:13-61` |
| Historial de estados (interceptor) | `MemberStatusHistories`, `MembershipStatusHistories` | `MLMConquerorGlobalEdition.Repository/Interceptors/StatusHistoryInterceptor.cs:9-37` |

La vía diferida (cripto y Entrax) usa `ActivatePendingSignupAsync`, que reclama el pedido con `TryCompleteAsync` (`Pending` o `Processing → Completed`) dentro de la transacción del llamante y luego llama a `ActivateAsync` (`:127-154`). Después, `SignupUserActivation.ActivateAsync` activa la cuenta (`MLMConquerorGlobalEdition.SignupAPI/Services/SignupUserActivation.cs:11-23`).

#### Lo que pasa después (fuera de la petición)

| Qué | Quién | Cuándo |
|---|---|---|
| `MemberStatisticDeltas` → `MemberStatistics` (tamaño de equipo, patrocinados, EnrollmentPoints) y cola de rango hasta 10 niveles | `ApplyMemberStatisticDeltasJob` (SignupAPI, cola `signups`) | cada minuto |
| `DualLegDeltas` → piernas del binario | `ApplyDualLegDeltasJob` (BizCenter, cola `bizcenter`) | cada minuto |
| Evaluación de rango de la cola | `ProcessRankQueueJob` (RankEngine, cola `rank`) | cada 5 min |
| FSB que el alta no pagó | `FastStartBonusSweepJob` | cada 5 min |
| Member / Builder Bonus que faltan (solo pedidos de alta, `PedidosDeAlta`) | `BuilderBonusSweepJob` | cada 10 min |
| Puntos de concurso | `ContestPointsSweepJob` | cada 10 min |
| Colocación en el binario de los ambassadors activos que vencieron sus 30 días | `AutoPlacementJob` (BizCenter) | cada 6 h |
| Pagos de Entrax sin liquidar | `EntraxSignupSweepJob` | cada 2 min |

Otras comisiones (Boost, Car, Daily Residual) **no** se disparan desde el alta: el motor de comisiones lee estas mismas tablas en sus propios periodos (por ejemplo `MLMConquerorGlobalEdition.Repository/Services/Commissions/BoostCreditos.cs`). Quedan fuera de este documento.

#### Reverso de las comisiones del alta (`SignupCommissionReversal`)

Una sola lógica, en `MLMConquerorGlobalEdition.Repository/Services/Commissions/SignupCommissionReversal.cs` (decisión de Nick), que no guarda: guarda quien la llama junto con el cambio que la disparó.

- **Ventana**: 14 días (`WindowDays`, `:58`) contados **desde el cobro** (`ChargedAtAsync`, `:95`): la activación `Pending → Active` de la suscripción; si no, el primer pago cobrado del pedido que no creó el webhook; si no, la fecha del pedido. Fuera de la ventana no se revierte nada (`OutsideWindow`).
- **Pedido del alta**: el primero del miembro por fecha (`FindSignupOrderAsync`, `:84`), no el `LastOrderId` de la suscripción, que pisa cada renovación. Con `orderId` (devolución, contracargo, ruta manual) solo actúa si ese pedido es el del alta (`NotSignupOrder`).
- **Qué revierte**: Member Bonus y Builder Bonus de todos los niveles (también los tipos por rango 47-84 con `ReverseId = 0`), el Fast Start en el que contó el miembro (primera mitad y todas sus partes retenidas) y, del Boost, la parte retenida del miembro y el bono entero si sin él ya no se llega a la meta del nivel pagado.
- **Cómo**: `Pending` y `OnHold` se cancelan en sitio; lo `Paid` recibe un contra-asiento negativo `Pending` con el tipo de `ReverseId` si está activo, o del mismo tipo y sin pedido si `ReverseId` es 0; un tipo de reverso apagado no crea el contra-asiento. Idempotente: lo cancelado no se toca y el contra-asiento cita la ganancia (marca `[signup-reversal]`).

| Disparador | Dónde |
|---|---|
| Cancelación inmediata | `MLMConquerorGlobalEdition.SignupAPI/Features/Membership/Commands/CancelMembership/CancelMembershipHandler.cs:76` |
| Cancelación programada | `MLMConquerorGlobalEdition.SignupAPI/Jobs/ProcessScheduledCancellationsJob.cs:145` |
| Devolución total desde el admin (solo pedido del alta) | `MLMConquerorGlobalEdition.Billing/Features/Refund/RefundHandler.cs:134` |
| Devolución o contracargo total avisados por la pasarela | `MLMConquerorGlobalEdition.SharedAPICenter/Features/ProcessRefundWebhook/ProcessRefundWebhookHandler.cs:104` |
| Suspensión o terminación desde el admin (volver a `Active` no devuelve nada) | `MLMConquerorGlobalEdition.AdminAPI/Features/Members/UpdateMemberStatus/UpdateMemberStatusHandler.cs:162` |
| Ruta manual del motor | `MLMConquerorGlobalEdition.CommissionEngine/Features/ReverseSponsorBonus/ReverseSponsorBonusHandler.cs:47` |

`SponsorBonusService.TryReverseAsync` (`MLMConquerorGlobalEdition.SignupAPI/Services/SponsorBonusService.cs:43-50`) delega en la misma lógica sin mirar la ventana.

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
        BIL["Billing<br/>(RecurringBillingEnrollmentService)"]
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
| `MLMConquerorGlobalEdition.Signups.Client` | Páginas `Pages/Signup.razor` (ambassador) y `Pages/MemberJoin.razor` (cliente), flujo de QR `Payments/EntraxSignupFlow.razor`. Muestran el total de hoy (alta + primera mensualidad, con su desglose) y el recurrente (mensualidad). Todos sus textos salen de recursos en los nueve idiomas (ver 2.1). Llama a SignupAPI con el cliente HTTP `SignupsInternal`. |
| `MLMConquerorGlobalEdition.SharedComponents.Lite` | Biblioteca ligera que descarga el navegador del alta (sin Syncfusion): `LanguageSwitcher` (el selector de idioma de los portales y del alta), `CryptoDepositPicker`, `EntraxQrPayment`, `LiteText`, `CulturaDelCliente` y los textos del alta en `Resources/LiteResources*.resx`. |
| `MLMConquerorGlobalEdition.SignupAPI` | Toda la lógica del alta: controladores, handlers MediatR, `SignupSponsor` (patrocinador y corporativo), `SignupAccount` (usuario de Identity en la transacción y candado del correo), `SignupCardPayments` / `ISignupCardGateway` (tarjeta, hoy `StubSignupCardGateway`), servicios de activación y bonos, Entrax, jobs Hangfire de la cola `signups`. También login/2FA (`AuthController`), fuera de este documento. |
| `MLMConquerorGlobalEdition.Repository` | `AppDbContext`, configuraciones EF, interceptores (`AuditInterceptor`, `StatusHistoryInterceptor`, `QualifiedTeamCountsInterceptor` → `MembershipPointsDeltas`), consultas de árboles (`GenealogyNodes`, `GenealogyChildrenGate`, `DualTeamNodes`, `PendingPlacements`), `ApplyMemberStatisticDeltasJob`, `ApplyDualLegDeltasJob`, `QualificationService`, `RebillHolds`, reglas únicas de comisiones del alta (`BonoDePatrocinio`, `FastStartReglas`, `SignupCommissionReversal`), consultas `PedidosDeAlta` y `CaminosVigentes`, Entrax (`EntraxClient`, `EntraxOptions`). |
| `MLMConquerorGlobalEdition.Billing` | `RecurringBillingEnrollmentService` (crea `SubscriptionBillingStates` al activar). La devolución total del pedido del alta desde el admin dispara el reverso (`RefundHandler`). |
| `MLMConquerorGlobalEdition.Domain` | Entidades (`MemberProfile`, `Orders`, `MembershipSubscription`, `GenealogyEntity`, `DualTeamEntity`, `CommissionEarning`, `EntraxPayment`, …), `GenealogyUpline`, `TokenInstanceSignupValidator`. |
| `MLMConquerorGlobalEdition.AdminAPI` / `AdminWeb` | Pantallas de altas pendientes, altas en cripto (confirmar) y altas Entrax (Re-check). AdminAPI reenvía a SignupAPI con el Bearer del administrador. Suspender o terminar a un miembro dispara el reverso de las comisiones del alta. |
| `MLMConquerorGlobalEdition.BizCenter` | Colocación manual y `AutoPlacementJob`; `ApplyDualLegDeltasJob` se ejecuta en su cola. |
| `MLMConquerorGlobalEdition.RankEngine` | `ProcessRankQueueJob` consume `RankEvaluationQueue`. |

### 2.1 Pantallas del alta y su idioma

Las páginas del alta (`/ambassador-join`, `/ambassador-join/{SponsorSlug}`, `/member-join`, `/member-join/{SponsorSlug}`) salen en los **nueve idiomas** de la aplicación (en, es, pt, fr, de, zh, it, ko, ka; los de `LanguageCodeMapper`). Se pintan en el servidor y se vuelven interactivas en WebAssembly (`InteractiveWebAssembly`, por PCI: el número de tarjeta no pasa por el servidor).

| Pieza | Dónde | Qué hace |
|---|---|---|
| Textos | `SharedComponents.Lite/Resources/LiteResources*.resx` (clase marcadora `LiteResources`), un archivo por idioma, ~250 claves `Signup.*` más `Lang.*` y `Language.Change` | Todo texto visible de `Signup.razor`, `MemberJoin.razor`, `EntraxSignupFlow`, `CryptoDepositPicker`/`EntraxQrPayment` (por parámetro) y los errores de la API. Están en la biblioteca ligera y no en `SharedResources` (la de los portales, +1.000 claves) para que el navegador del alta no descargue lo que no usa. |
| Idioma de la petición | `SharedKernel.Server/Hosting/IdiomaDeLaPagina.cs`, `UseRequestLocalization(IdiomaDeLaPagina.Opciones())` en `Signups/Program.cs` | Cookie de idioma (`.AspNetCore.Culture`, la misma de los portales) → idioma del navegador (`Accept-Language`, incluidas variantes regionales: `es-MX` → `es-ES`) si es uno de los nueve → inglés. |
| Selector | `LanguageSwitcher` (`SharedComponents.Lite`), el mismo de `HeaderArea` de los portales | Enlaces a `GET /culture?culture=..&redirectUri=..` (`MapCultureEndpoint`): solo nueve culturas, solo rutas locales, escribe `CookieDeIdioma` (movida a `SharedKernel.Server`) y vuelve a la página (con la marca del rebote de sesión, que no se repite). Desplegable de Bootstrap: `App.razor` carga `bootstrap.bundle`. |
| Idioma en WebAssembly | `ClientConfigurationMiddleware` + `Signups.Client/Program.cs` + `CulturaDelCliente` | La cookie es `HttpOnly`, el navegador no la lee: el servidor escribe la cultura en el `appsettings.json` que sirve al cliente (clave `Culture`, con `Vary: Cookie, Accept-Language`) y el cliente la aplica antes de construir el host. `BlazorWebAssemblyLoadAllGlobalizationData=true` (ICU completo, ~1,5 MB sin comprimir) para que el formato sea el del idioma elegido y no el del navegador. |
| Errores de la API | `Signups.Client/Localization/SignupMessages.cs` | Se traducen **por código** (`Signup.Error.{CODIGO}`: `EMAIL_TAKEN`, `CARD_DECLINED`, `CARD_GATEWAY_NOT_CHARGING`, `CORPORATE_SPONSOR_NOT_CONFIGURED`, `SIGNUP_EMAIL_BUSY`, `DUPLICATE_REPLICATE_SITE`, los `ENTRAX_*`, etc.). Un código sin traducción deja pasar el texto del servidor (inglés); `VALIDATION_ERROR` lleva el aviso traducido más el detalle del servidor. Los mensajes del token y de la tarjeta (`CardPayment.Validate`, sobrecarga con `CardInputProblem`) también. |
| Formatos | `NumeroCorto.MontoEnCultura` | Los importes van en dólares con los separadores y la posición del símbolo de la cultura (`$1,234.50`, `1.234,50 $`). Los portales siguen con `NumeroCorto.Monto` (invariante). |

**Descripción de los productos en cada idioma** (decisión de Nick, 30-nov-2026: quien no lee inglés tiene que saber qué compra; el nombre no se traduce):

| Pieza | Dónde | Qué hace |
|---|---|---|
| Tabla | `ProductTranslations` (`ProductId`, `LanguageCode` ISO 639-1: es, pt, fr, de, zh, it, ko, ka; `Description` HTML), índice único `ProductId, LanguageCode`. Entidad `Domain/Entities/Orders/ProductTranslation.cs` | Una fila por idioma. Sin fila, o en inglés, sale `Products.Description`. |
| Idiomas | `SharedKernel/IdiomasDeProducto.cs` | Los ocho traducibles y `Normalizar` (`es-MX` → `es`, `ko-KR` y `kr` → `ko`, `ka-GE` y `ge` → `ka`; inglés u otro → null). |
| Alta | `GET api/v1/signups/products?...&lang=` (`Signup.razor` y `MemberJoin.razor` mandan `CultureInfo.CurrentUICulture.Name`); `GetProductsHandler.TraducirAsync` | Cambia la descripción por la del idioma sobre **copias** (la lista de la caché no se toca). Las traducciones de todos los productos van en una sola clave de caché, `CacheKeys.SignupProductTranslations` (1 h). |
| Admin | Productos → botón Traducciones (`AdminProducts.razor`); `GET/PUT/DELETE api/v1/admin/products/{id}/translations/{lang}` (`ProductsController`) | Editor por idioma junto al original en inglés. Solo los ocho idiomas; HTML saneado como la descripción; vaciar un idioma borra la fila (vuelve el inglés). Guardar o borrar invalida la caché del alta. |
| Traducciones iniciales | Migración `20261130124620_TraduccionesDeProducto` + `Repository/Migrations/Infraestructura/TraduccionesInicialesDeProducto.cs` | Los seis productos en los ocho idiomas, **una sola vez** por base y solo si la descripción en inglés de esa base es exactamente la traducida (SHA-256 = `HASHBYTES('SHA2_256', Description)`); si un entorno la cambió, ese producto se queda sin traducción. Lo que el admin borre no vuelve. |

Pruebas: `Features/Signups/DescripcionTraducidaTests`, `Features/Signups/SqlServerTraduccionesInicialesTests` (el SQL de la migración en una transacción que se deshace), `Localizacion/PaginasDelAltaLocalizadasTests` (la página pide `lang`), `AdminAPI.Tests/Features/Products/ProductTranslationsTests`.

Lo que sigue sin traducirse porque es dato y no texto: los nombres de los productos (marca), los nombres de países (vienen de la base en inglés), la marca, las direcciones postales del pie y los formatos de ejemplo (`9XXXXXXXX`, `TOKEN-XXXX`). Si cambia la descripción en inglés de un producto, sus traducciones **no** se actualizan solas: hay que revisarlas en el admin.

Para añadir un texto: clave `Signup.*` en los nueve `LiteResources*.resx` (`RecursosDelAltaTests` exige las nueve, los mismos marcadores `{n}` y que ninguno quede en inglés) y `@L["Signup.Clave"]` en la página (`PaginasDelAltaLocalizadasTests` rechaza texto escrito a mano). Para un código de error nuevo de SignupAPI: `Signup.Error.{CODIGO}` y añadirlo a `RecursosDelAltaTests.CodigosDeError`.

Comunicación: solo **HTTP** entre front y SignupAPI, entre AdminAPI y SignupAPI, y con Entrax. No hay bus de mensajes: los "eventos" son **filas en tablas compartidas** (`MemberStatisticDeltas`, `DualLegDeltas`, `RankEvaluationQueue`) que consumen jobs de Hangfire de otros servicios. Hangfire usa la misma base (`ConnectionStrings:HangFire` o `DefaultConnection`), esquema `HangFire`; cada servicio escucha solo su cola (`MLMConquerorGlobalEdition.SignupAPI/Program.cs:270-283`).

---

## 3. API

Base: SignupAPI (`https://localhost:7005` en local, `MLMConquerorGlobalEdition.SignupAPI/Properties/launchSettings.json:17`). Todas las respuestas usan el sobre `ApiResponse<T>` (`success`, `data`, `errorCode`, `message`, `traceId`). Los controladores son cerrados por defecto (`[Authorize]`); lo anónimo se declara con `[AllowAnonymous]`.

### 3.1 Alta (`SignupsController`, `MLMConquerorGlobalEdition.SignupAPI/Controllers/SignupsController.cs`)

| Método | Ruta | Línea | MediatR | Autorización | Qué hace |
|---|---|---|---|---|---|
| POST | `api/v1/signups/ambassador` | `:47` | `SignupAmbassadorCommand` | Anónimo | Fase 1 ambassador (antifraude antes). 400 / 409 `SIGNUP_SPONSOR_BUSY`, `SIGNUP_EMAIL_BUSY` / 503 `SIGNUP_SPONSOR_NOT_READY`, `CORPORATE_SPONSOR_NOT_CONFIGURED` / 422 `DUPLICATE_REPLICATE_SITE` (middleware de dominio). |
| POST | `api/v1/signups/member` | `:67` | `SignupMemberCommand` | Anónimo | Fase 1 cliente. Mismos códigos. |
| POST | `api/v1/signups/{signupId}/select-products` | `:114` | `SelectProductsCommand` | Anónimo | Fase 2. 409 si ya está pagada. |
| POST | `api/v1/signups/{signupId}/complete` | `:129` | `CompleteSignupCommand` | Anónimo | Fase 3. 400 método no admitido; 402 `CARD_DECLINED`; 409 `TOKEN_BUSY`, `SIGNUP_ALREADY_SETTLED`, Entrax en curso; 502 Entrax sin QR; 503 `CARD_GATEWAY_NOT_CHARGING`. Mapa en `SignupsController.cs:143-155`. |
| POST | `api/v1/signups/{signupId}/confirm-crypto-payment` | `:173` | `ConfirmCryptoPaymentCommand` | Roles `Admin, SuperAdmin, SupportLevel3, BillingManager` (`AppRoles.CryptoPaymentApprovers`) | Confirma el cobro cripto y activa. Quién aprueba sale del token. 404 / 409 / 400. |
| POST | `api/v1/signups/validate-replicate-site` | `:208` | `ValidateReplicateSiteQuery` | Anónimo | 409 `SLUG_TAKEN` si el sitio existe. |
| POST | `api/v1/signups/validate-sponsor` | `:219` | `ValidateSponsorQuery` | Anónimo | Datos públicos del patrocinador por `MemberId` o slug, **solo si está `Active`** (la misma regla que la fase 1, `SignupSponsor.Eligible`). 404 `SPONSOR_NOT_FOUND` si no existe o no está activo. |
| POST | `api/v1/signups/validate-token` | `:234` | `ValidateTokenQuery` | Anónimo | Siempre 200 con `valid` y mensaje (no deja enumerar). Registra huella. |
| GET | `api/v1/signups/membership-levels` | `:266` | `GetMembershipLevelsQuery` | Anónimo | Niveles activos (caché). |
| GET | `api/v1/signups/products?countryIso2=&lang=` | `:274` | `GetProductsQuery` | Anónimo | Productos del país (`CountryProducts`) o, sin filas, los de la página de alta; la descripción en el idioma `lang` si está traducida (§2.1). `Price` = `SetupFee + MonthlyFee` (lo que se cobra hoy) y el desglose en `SetupFee` y `MonthlyFee`. Caché 1 h con la clave `CacheKeys.SignupProducts` (`signup:products:v2:{ISO2|all}`), la misma que invalida el admin. |
| GET | `api/v1/signups/countries` | `:286` | `GetCountriesQuery` | Anónimo | Países. |
| GET | `api/v1/signups/crypto-deposit-addresses` | `:303` | (lector directo) | Anónimo | Monedas con dirección; caché en memoria 60 s. |

### 3.2 Entrax (`EntraxSignupsController`, `MLMConquerorGlobalEdition.SignupAPI/Controllers/EntraxSignupsController.cs`)

| Método | Ruta | Línea | Servicio | Autorización | Qué hace |
|---|---|---|---|---|---|
| GET | `api/v1/signups/payment-options` | `:48` | `EntraxSignupStatusService.GetPaymentOptions` | Anónimo | Países con rublos y `cardEnabled`, que solo es `true` con el interruptor encendido **y** una pasarela que cobra (`SignupCardPayments.IsUsable`). |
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
| POST | `api/v1/members/{memberId}/membership/cancel` | `MembershipController.cs:59` | `CancelMembershipCommand` | Igual | Cancela; revierte todas las comisiones del alta (`SignupCommissionReversal`) si el cobro fue hace 14 días o menos. |

### 3.4 Administración y desarrollo

| Método | Ruta | Dónde | Autorización | Qué hace |
|---|---|---|---|---|
| POST | `api/v1/signups/admin/jobs/contest-points-sweep` | `MLMConquerorGlobalEdition.SignupAPI/Controllers/AdminJobsController.cs:24` | `SuperAdmin,Admin` | Corre el barrido de concursos en el proceso. |
| POST | `api/v1/signups/admin/jobs/builder-bonus-sweep` | `AdminJobsController.cs:35` | `SuperAdmin,Admin` | Corre el barrido del Builder Bonus en el proceso. |
| GET | `api/v1/admin/signups/pending` | `MLMConquerorGlobalEdition.AdminAPI/Controllers/AdminSignupsController.cs:28` | `SuperAdmin,Admin` | Altas atascadas en `Pending`. |
| POST | `api/v1/admin/signups/{orderId}/retry-complete` | `AdminSignupsController.cs:62` | `SuperAdmin,Admin` | Retirado: 410 `SIGNUP_RETRY_RETIRED`. |
| GET / POST | `api/v1/admin/crypto-signups/pending`, `/confirmed`, `/{orderId}/confirm` | `MLMConquerorGlobalEdition.AdminAPI/Controllers/AdminCryptoSignupsController.cs:42,73,111` | `CryptoPaymentApprovers` | Lista y confirma (reenvía a SignupAPI). |
| GET / POST | `api/v1/admin/entrax-signups`, `/{id}/recheck` | `MLMConquerorGlobalEdition.AdminAPI/Controllers/AdminEntraxSignupsController.cs:79,153` | `CryptoPaymentApprovers` | Lista y Re-check (reenvía a SignupAPI; deja fila en `AuditTracking`). |
| POST | `/api/v1/dev/drain-deltas` | `MLMConquerorGlobalEdition.SignupAPI/Program.cs:505` | Solo Development | Vacía la cola de estadísticas. |
| POST | `/api/v1/dev/entrax/{paymentId}/{paid,underpaid,failed,expired}`, `/api/v1/dev/entrax/sweep` | `Program.cs:517,531` | Solo Development con `Entrax:UseFake` | Simula Entrax. |
| GET | `/health`, `/health/cache`, `/hangfire` | `Program.cs:539,555,449` | Anónimo (el panel de Hangfire con su filtro por defecto) | Salud de base y caché; panel de jobs. |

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
| `DualTeamTree` (binario) | `MemberId`, `ParentMemberId`, `Side`, `BinaryPath`, piernas | `IX_DualTeamTree_MemberId` único filtrado; `UX_DualTeamTree_ParentMemberId_Side` único; `UX_DualTeamTree_BinaryPath` único | SignupAPI (`PlaceMember`), BizCenter (`AutoPlacementJob`, colocación manual), AdminAPI | Solo en la colocación (el alta ya no crea raíces) |
| `PlacementLogs` | conteo de recolocaciones, fecha de la primera colocación | PK | SignupAPI / BizCenter | Colocación y baja |
| `CommissionCountDowns` | `MemberId` (**Guid = `MemberProfiles.UserId`**), ventanas `FastStartBonus1..3 Start/End` y extendida | hoy en la base solo `IX_CommissionCountDowns_MemberId1` (otra columna). El índice en `MemberId` está en el modelo (`MLMConquerorGlobalEdition.Repository/Configurations/MemberCommissionCountDownConfiguration.cs`) y en la migración `20261129221235_IndiceContadoresPorMiembro`, **sin aplicar** | SignupAPI | Fase 1 (ambassador), FSB |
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
| `RankEvaluationQueue` | `TriggerMemberId`, `EvaluateMemberId`, `TriggerEvent`, `IsProcessed` | `IX_..._IsProcessed_TriggerDate` | SignupAPI (activación), `ApplyMemberStatisticDeltasJob` | `ProcessRankQueueJob` (RankEngine) |
| `MemberRankHistories`, `RankDefinitions` | rango de por vida (`SortOrder`) | — | RankEngine | Lectura para el Builder Bonus |
| `MemberStatusHistories`, `MembershipStatusHistories` | cambio de estado, motivo, autor | `IX_..._MemberId_ChangedAt` | Interceptor `StatusHistoryInterceptor` | Auditoría, Car |

No hay tabla `QualifiedTeamDeltas`: los deltas de calificados viajan como `MemberStatisticDeltas` con `Scope = AncestorsOf`.

### 4.4 Comisiones del alta

| Tabla | Columnas clave | Índices relevantes | Escribe |
|---|---|---|---|
| `CommissionEarnings` | `BeneficiaryMemberId`, `SourceMemberId`, `SourceOrderId`, `CommissionTypeId`, `Amount`, `Status` (Pending, OnHold…), `PaymentDate`, `RebillDeadline` | **`IX_CommissionEarnings_SourceOrderId_CommissionTypeId` único filtrado `SourceOrderId IS NOT NULL`**; `IX_..._OnHold_Deadline` | SignupAPI (alta y barridos); cancelaciones y contra-asientos del reverso (`SignupCommissionReversal`, desde SignupAPI, Billing, SharedAPICenter, AdminAPI y CommissionEngine) |
| `CommissionTypes` | `CommissionCategoryId` (1 Member, 2 FSB, 6/7 Builder), `LevelNo`, `LifeTimeRank`, `Amount`, `AmountPromo`, `Percentage`, `IsActive`, `IsSponsorBonus`, `IsPaidOnSignup`, `TriggerOrder`, `PaymentDelayDays`, `ReverseId` | — | Admin (lectura) |
| `CorporatePromos`, `ProductCommissionPromos` | promociones vigentes y multiplicadores | — | Admin (lectura) |
| `CorporateContests`, `CorporateContestEarnings` | concursos; puntos por alta | `IX_CorporateContestEarnings_ContestId_SourceOrderId_BeneficiaryMemberId` único | SignupAPI (`ContestPointsSweepJob`) |

Las segundas mitades del FSB (`RebillHolds`) van **sin** `SourceOrderId` precisamente para no chocar con el índice único (`MLMConquerorGlobalEdition.Repository/Services/Commissions/RebillHolds.cs:39-42`).

### 4.5 Catálogo y configuración que el alta lee

`Products` (`SetupFee`, `MonthlyFee`, `QualificationPoins`, `MembershipLevelId`, `JoinPageMembership`, `CorporateFee`), `ProductTranslations` (descripción por idioma, §2.1), `MembershipLevels`, `CountryProducts` (índice único `CountryId, ProductId`), `Countries`, `CountryPayoutDefaults`, `CompanyInfo`, `RecurringBillingPlans` / `RecurringBillingPlanProducts`, `GlobalParameters` `Signup.CorporateSponsorMemberId` (miembro corporativo para altas sin patrocinador; si falta, `ROOT001`).

### 4.6 Bitácoras y errores

| Tabla | Qué guarda | Quién |
|---|---|---|
| `ErrorLogs` | Excepciones no controladas de un handler (`ErrorCode = INTERNAL_ERROR`, `CodeSection` = nombre del comando, `TraceId`, excepción completa); las `DomainException` ya no pasan por aquí: `ErrorHandlingBehavior` las deja seguir (`DomainExceptionMarker`) y las registra y responde `DomainExceptionMiddleware` (422 con su código). También el alta con tarjeta rechazada por pasarela que no cobra (`CARD_GATEWAY_NOT_CHARGING`) | `ErrorHandlingBehavior` (`MLMConquerorGlobalEdition.SharedKernel.Server/Behaviors/ErrorHandlingBehavior.cs:55-94`), `DomainExceptionMiddleware` (`MLMConquerorGlobalEdition.SignupAPI/Middleware/DomainExceptionMiddleware.cs`), `CompleteSignupHandler.cs:134-148` |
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
| `ProcessScheduledCancellationsJob` (`process-scheduled-cancellations`) | SignupAPI / `signups` | `0 1 * * *` (01:00) | `MLMConquerorGlobalEdition.SignupAPI/Program.cs:450` | Suscripciones con `CancellationDate` de hoy o antes (NY) → `Cancelled`, miembro `Inactive`, resta tamaño de equipo y patrocinados en la línea, para el cobro recurrente y revierte todas las comisiones del alta con `SignupCommissionReversal` si el cobro fue hace ≤ 14 días. | Filtra las que no están ya `Cancelled`/`Expired`; el reverso es idempotente (lo cancelado no se toca, el contra-asiento no se repite). `MLMConquerorGlobalEdition.SignupAPI/Jobs/ProcessScheduledCancellationsJob.cs:30-149` |
| `FastStartBonusSweepJob` (`fsb-sweep`) | SignupAPI / `signups` | `*/5 * * * *` | `Program.cs:456` | Con la regla única `FastStartReglas` (la del alta, el relleno del admin y el endpoint del motor): paga FSB W1/W2/W3 a patrocinadores con 2 reclutas Elite/Turbo activos a la vez dentro de una ventana abierta (actividad medida en el momento de calificar con `MembershipStatusHistories`); mitad ahora y mitad retenida; abre la siguiente ventana desde ese momento; si la W1 se gana en la extendida, W2 y W3 se pierden; repara fechas de W3. | `DisableConcurrentExecution(600)`; salta lo ya ganado (no cancelado). `MLMConquerorGlobalEdition.SignupAPI/Jobs/FastStartBonusSweepJob.cs:23-231` |
| `BuilderBonusSweepJob` (`builder-bonus-sweep`) | SignupAPI / `signups` | `*/10 * * * *` | `Program.cs:468` | Revisa **solo pedidos de alta** (`PedidosDeAlta`: primer pedido del miembro con productos de membresía, nunca una renovación) completados en los últimos 7 días; añade Member Bonus y Builder Bonus diferencial que falten con la regla única `BonoDePatrocinio` (promociones ancladas en la fecha del pedido, línea del nodo vigente). | `DisableConcurrentExecution(600)`; conjunto de lo existente por pedido+tipo+beneficiario y el índice único. `MLMConquerorGlobalEdition.SignupAPI/Jobs/BuilderBonusSweepJob.cs:24-193` |
| `ContestPointsSweepJob` (`contest-points-sweep`) | SignupAPI / `signups` | `*/10 * * * *` | `Program.cs:474` | Puntos de concurso (VIP 1, Elite 6, Turbo 6) al patrocinador y toda su línea por pedidos completados de los últimos 7 días dentro de la ventana del concurso. | Índice único `(ContestId, SourceOrderId, BeneficiaryMemberId)`; un choque se registra como aviso. `MLMConquerorGlobalEdition.SignupAPI/Jobs/ContestPointsSweepJob.cs:25-202` |
| `EntraxSignupSweepJob` (`entrax-signup-sweep`) | SignupAPI / `signups` | `*/2 * * * *` | `Program.cs:482`, cron en `MLMConquerorGlobalEdition.SignupAPI/Jobs/EntraxSignupSweepJob.cs:28` | Liquida pagos `AwaitingPayment` y re-mira los `Expired`/`Superseded` de las últimas `LatePaymentWindowMinutes`; como mucho `SweepBatchSize` por pasada. Corre aunque Entrax esté apagado (log `Critical` si hay pagos esperando). | `DisableConcurrentExecution(300)`; cada pago en su propio scope; la liquidación es idempotente (reclamo condicional). |
| `ApplyMemberStatisticDeltasJob` (`apply-member-statistic-deltas`) | SignupAPI / `signups` (clase en Repository) | `* * * * *` | `Program.cs:493` | Aplica `MemberStatisticDeltas` a `MemberStatistics` con MERGE por conjuntos y encola rango hasta 10 niveles. | Marca `IsApplied`; candado `member-statistic-deltas`. `MLMConquerorGlobalEdition.Repository/Jobs/ApplyMemberStatisticDeltasJob.cs:15-51` |
| `ApplyDualLegDeltasJob` (`apply-dual-leg-deltas`) | BizCenter / `bizcenter` | `* * * * *` | `MLMConquerorGlobalEdition.BizCenter/Program.cs:526` | Aplica `DualLegDeltas` a las piernas del binario. | Candado de ejecución con espera 0; apartados a `DualLegDeltaDeadLetters`. |
| `AutoPlacementJob` (`auto-placement`) | BizCenter / `bizcenter` | `0 */6 * * *` (00, 06, 12 y 18 NY) | `MLMConquerorGlobalEdition.BizCenter/Program.cs:519` | Coloca en el binario a los pendientes (`PendingPlacements`: solo ambassadors `Active`, nunca clientes ni altas sin pagar) con más de 30 días desde el alta (`ReglasDelAlta.PlazoDeColocacionDias`). | `PlacementService.PlaceBulkAsync`, uno a uno bajo candado; descarta también a quien no sea ambassador activo aunque se lo pasen. `MLMConquerorGlobalEdition.BizCenter/Jobs/AutoPlacementJob.cs:31-89` |
| `ProcessRankQueueJob` (`process-rank-queue`) | RankEngine / `rank` | `*/5 * * * *` | `MLMConquerorGlobalEdition.RankEngine/Program.cs:259` (clase en Repository) | Evalúa los rangos encolados. | Ver `rank-engine.md`. |
| `RankEvaluationSweepJob` (`rank-evaluation-sweep`) | RankEngine / `rank` | `30 3 * * *` (03:30) | `MLMConquerorGlobalEdition.RankEngine/Program.cs:268` | Evalúa a todos (más allá de 10 niveles). | — |

Lanzamiento manual: `api/v1/signups/admin/jobs/*` (sección 3.4) para concursos y Builder; `/api/v1/dev/drain-deltas` y `/api/v1/dev/entrax/sweep` solo en Development; el panel `/hangfire` permite "Trigger now".

**Abierto: `JobLoadException` en Hangfire local.** Todos los servicios comparten el almacén de Hangfire y el planificador de recurrentes de cualquiera de ellos puede encolar un recurrente; si ese servicio no referencia el ensamblado del job, el estado queda en `JobLoadException`. `fsb-sweep`, `builder-bonus-sweep`, `contest-points-sweep` y `entrax-signup-sweep` viven en el ensamblado de SignupAPI y siguen apareciendo así en local. Se arreglan con el mismo patrón que los jobs de rango y el residual en 34d64ee: el tipo registrado en Repository detrás de una interfaz (como `IEvaluadorDeRango` o `IDailyResidualJob`) y cola explícita.

---

## 6. Reglas de negocio y parámetros

### 6.1 Dónde vive cada regla

| Regla | Valor actual | Dónde vive | Cómo se cambia |
|---|---|---|---|
| Edad mínima ambassador | 18 años (validador: 18-120) | Código: `SignupAmbassadorHandler.cs:56-59`, `AmbassadorSignupRequestValidator.cs:133-141` | Código + pruebas |
| Contraseña | mín. `PasswordMinLength`, dígito, mayúscula, minúscula y especial (validador); Identity: 8, dígito, mayúscula | `MLMConquerorGlobalEdition.SignupAPI/DTOs/Validation/ValidationPatterns.cs`; `Program.cs:52-61` | Código |
| SSN obligatorio | País `US` | `AmbassadorSignupRequestValidator.cs:93-104`, `MemberSignupRequestValidator.cs` | Código |
| Patrocinador | Debe existir y estar `Active` (por slug o `MemberId`), igual en la fase 1 y en `validate-sponsor`; sin patrocinador = miembro corporativo | `MLMConquerorGlobalEdition.SignupAPI/Services/SignupSponsor.cs:35-65` | Código |
| Miembro corporativo | `ROOT001` (raíz de `RootAmbassadorSeeder`) si no se configura otro; debe estar `Active` o el alta sin patrocinador falla con `CORPORATE_SPONSOR_NOT_CONFIGURED` | Base: `GlobalParameters` `Signup.CorporateSponsorMemberId` (Admin → Global Parameters); default en `SignupSponsor.cs:27` | Admin |
| Formato de `MemberId` | `AMB-` / `MBR-` + 6 dígitos al azar, 100 intentos | `SignupAmbassadorHandler.cs:376-386`, `SignupMemberHandler.cs:262-272` | Código |
| Correo único en el alta | Comprobación previa + candado `signup-email:{CORREO}` (15 s) y nueva comprobación dentro de la transacción; red final: índice único de `AspNetUsers` | `SignupAccount.cs:27-48,96-99` | Código |
| Productos por país | Filas activas de `CountryProducts`; sin filas, todos | Base: `CountryProducts` | Admin / base |
| Precio de la línea y total del pedido | `SetupFee + MonthlyFee` por producto (decisión de Nick); la pantalla muestra el mismo total con su desglose | `SelectProductsHandler.cs:103,110`; `GetProductsHandler.cs:76,105`; base: `Products` | Base (precios) o código (fórmula, en los dos sitios) |
| Nivel del pedido | El más alto de sus productos | `MLMConquerorGlobalEdition.Repository/Queries/OrderMembershipLevelQueries.cs:37-48` | Código |
| Nivel de la suscripción | El más alto de los productos elegidos (se alinea en la fase 2) | `SelectProductsHandler.cs:115-133` | Código |
| Duración del primer periodo | 1 mes desde la activación | `SignupActivationService.cs:63-65` | Código |
| Antifraude | 3 intentos en 24 h por `VisitorId` | `appsettings`: `FraudGuard:DuplicateThreshold`, `FraudGuard:WindowHours` (no están en `appsettings.json`; valen los defaults de `FraudFingerprintService.cs:30-31`) | Configuración; desbloquear marcando `Cleared` |
| Métodos de pago admitidos | Token, Crypto, Entrax; tarjeta con interruptor y pasarela que cobra; descuento nunca | `CompleteSignupHandler.cs:206-221` | Código |
| Tarjeta en el alta | **Apagada**, y aunque se encienda no activa nada mientras la pasarela registrada sea `StubSignupCardGateway` | Admin, Billing → Signup Payment Methods (`AdminSignupPaymentMethodsController`, `GlobalParameters` `Signup.CardEnabled`; desde el 30-nov-2026, antes `appsettings`), lectura en `Repository/Services/Signup/LectorDePagosDelAlta.cs` (falla cerrado, caché de 1 min que el admin borra al guardar) y `SignupAPI/Services/SignupCardPayments.cs`; pasarela en `MLMConquerorGlobalEdition.SignupAPI/Program.cs:123` y `Services/SignupCardGateway.cs` | Admin + registrar una pasarela real con 3DS (Spreedly) que implemente `ISignupCardGateway` con `ChargesRealMoney = true`. |
| Subida de nivel autoservicio | **Apagada** | `appsettings`: `Membership:UpgradeEnabled` (`appsettings.json:132`) | Configuración |
| Monedas cripto | BTC, ETH, USDT | `MLMConquerorGlobalEdition.SharedKernel/Billing/TokenPurchaseContracts.cs:19` | Código |
| Direcciones cripto | por moneda | Base: `GlobalParameters` `Crypto.DepositAddress.*` / `Crypto.DepositNetwork.*` (Admin → Global Parameters) | Admin |
| Entrax | apagado; países `RU`; tolerancia de callback 60 min; ventana de pago tardío 120 min; gracia de caducidad local 10 min; consulta a Entrax cada 15 s; 50 pagos por barrido | `appsettings`: sección `Entrax` (`appsettings.json:134-146`), defaults en `MLMConquerorGlobalEdition.Repository/Services/Entrax/EntraxOptions.cs:14-50`. `KeyId`/`Secret` por variables de entorno o Secrets Manager | Configuración. Apagar = `Enabled=false`, nunca quitar credenciales. |
| Línea que recibe aviso y rango inmediato | 10 niveles | `MLMConquerorGlobalEdition.Domain/Services/GenealogyUpline.cs:9` | Código |
| Candado del patrocinador | 15 s | `GenealogyChildrenGate.cs:24` | Código |
| Plazo de colocación manual | 30 días desde el alta | `MLMConquerorGlobalEdition.SharedKernel/ReglasDelAlta.cs:24` (`PlazoDeColocacionDias`), que leen `MLMConquerorGlobalEdition.SignupAPI/Features/Placement/Commands/PlaceMember/PlaceMemberHandler.cs:58` y `MLMConquerorGlobalEdition.BizCenter/Jobs/AutoPlacementJob.cs:31`. Aún con literal 30: `BizCenter/Features/Placement/PlaceMember/PlaceMemberHandler.cs:30`, `BizCenter/Features/Placement/GetPendingPlacements/GetPendingPlacementsHandler.cs:15`, `AdminAPI/Features/Placement/GetAdminPendingPlacements/GetAdminPendingPlacementsHandler.cs:13` y `AdminAPI/Features/Placement/RunAutoPlacement/RunAutoPlacementHandler.cs:19` | Código (`ReglasDelAlta` y los cuatro literales) |
| Recolocación | máx. 2, dentro de 72 h de la primera colocación | `MLMConquerorGlobalEdition.SignupAPI/Features/Placement/Commands/UnplaceMember/UnplaceMemberHandler.cs:39,43` | Código |
| Ventana de reversión de las comisiones del alta | 14 días desde el **cobro**, igual para cancelación, devolución, contracargo, suspensión y terminación | `MLMConquerorGlobalEdition.Repository/Services/Commissions/SignupCommissionReversal.cs:58` (`WindowDays`) y `:95` (fecha del cobro). `ReglasDelAlta.VentanaDeReversionDias` también vale 14 pero nadie la lee | Código (un sitio) |
| Rol que confirma cripto y Re-check | Admin, SuperAdmin, SupportLevel3, BillingManager | `MLMConquerorGlobalEdition.SharedKernel/Constants/AppRoles.cs:36` | Código |
| Vida de tokens JWT | acceso 15 min, refresh 30 min | `appsettings`: `Jwt:AccessTokenExpiryMinutes`, `Jwt:RefreshTokenExpiryMinutes` | Configuración |

### 6.2 Comisiones que nacen del alta

**Regla fija: una comisión se enciende o se apaga solo con `CommissionTypes.IsActive` (en la base o desde el admin), nunca con `appsettings`.** Todos los cálculos de abajo filtran por `IsActive`.

| Comisión | Cuándo | Quién cobra | Importe | Dónde |
|---|---|---|---|---|
| **Member Bonus** (categoría 1) | Activación del alta con nivel ≥ 2 (`BonoDePatrocinio.NivelesQuePagan` = 2, 3, 4) | Patrocinador directo | Tipo activo `IsSponsorBonus` de categoría 1 con `LevelNo` = nivel del pedido; `Amount` (o `Percentage` del total); promoción anclada en la fecha del pedido de alta (ver abajo) | `MLMConquerorGlobalEdition.Repository/Services/Commissions/BonoDePatrocinio.cs:86-143` (`Calcular`), `:244` (`CalcularPedidoAsync`); lo llama `MLMConquerorGlobalEdition.SignupAPI/Services/SponsorBonusService.cs:27-37` |
| **Builder Bonus** (categorías 6 y 7) | Igual | Línea de patrocinio del nodo vigente (`CaminosVigentes`), del más cercano al más lejano, **solo calificados** | Por categoría, el tipo de mayor `LifeTimeRank` que no pase el rango de por vida del upline, menos lo ya pagado debajo (diferencial); un no calificado no cobra y su tramo sube. Turbo paga solo las filas de Turbo (`LevelNo` 4) | `BonoDePatrocinio.cs:86-143`; calificado en `MLMConquerorGlobalEdition.Repository/Services/Teams/QualificationService.cs:3-12` (membresía actual activa y alta < 12 meses, anualidad pagada o `KeepQualified`) |
| **Fast Start Bonus** (categoría 2, `TriggerOrder` 1-3) | El patrocinador tiene **dos** reclutas directos Elite/Turbo (nivel 3 o 4) inscritos en una ventana abierta y activos a la vez; el momento de calificar es la fecha de la ganancia y el inicio de la ventana siguiente. Si la W1 se gana en su parte extendida, W2 y W3 se pierden | Patrocinador directo | `ActiveAmount / 2` ahora; la otra mitad en partes `OnHold` por recluta, hasta la recompra del mes siguiente + 14 días | `MLMConquerorGlobalEdition.Repository/Services/Commissions/FastStartReglas.cs:30` (regla única; `CalcularPatrocinadorAsync` en `:340`: alta, barrido, relleno del admin y endpoint del motor); lo llama `MLMConquerorGlobalEdition.SignupAPI/Services/FastStartBonusService.cs:18-50`; `RebillHolds.cs:12-42` |
| **Puntos de concurso** | Barrido, pedidos completados en la ventana del concurso | Patrocinador y toda su línea | VIP 1, Elite 6, Turbo 6 | `ContestPointsSweepJob.cs:36-41` |

Valores de la base local el 29-nov-2026 (pueden diferir en otros entornos): Member Bonus VIP 20, Elite 40, Turbo 40; FSB W1/W2/W3 150 cada uno (se paga 75 + 75 retenido); Builder Elite 60 base y 10-125 por rango; Builder Turbo (cat. 7) 60 base y 10-125 por rango; `PaymentDelayDays = 4`. Inactivos: `Builder Bonus – Turbo` (cat. 6 nivel 4), `Builder Bonus Turbo – VIP` y `– Elite`.

**Promociones (una sola regla en las tres vías: alta, barrido y ruta manual del motor).** Ancladas en `Orders.OrderDate` del pedido de alta, no en el momento del cálculo: si la promo que cubre esa fecha tiene una regla de producto (`ProductCommissionPromos`) para un producto del pedido con el disparador de la categoría, se paga `AmountPromo` (si es nulo o 0, el monto estándar, nunca 0); si no, el multiplicador de `CorporatePromos` (`SponsorBonusMultiplier` para la categoría 1, `BuilderBonusMultiplier` para 6 y 7) cuando es mayor que 1. Varias promos: gana la de inicio más reciente que afecte al pedido. `BonoDePatrocinio.cs:58-80`, `:169` (`PromosAsync`).

**Solo el pedido de alta.** El barrido y la ruta manual del motor pagan Member/Builder Bonus solo sobre el pedido de alta (`MLMConquerorGlobalEdition.Repository/Queries/PedidosDeAlta.cs:18-37`: primer pedido del miembro con productos de membresía, la misma regla de `SignupMembershipLevel`), nunca sobre una renovación.

Idempotencia: el índice único `(SourceOrderId, CommissionTypeId)` en `CommissionEarnings` y la lectura de lo ya pagado antes de insertar. El reverso dentro de 14 días del cobro revierte **todas** las comisiones del alta (Member, Builder de todos los niveles, Fast Start con sus partes retenidas y la parte del Boost): ver 1.3 "Reverso de las comisiones del alta".

---

## 7. Dónde revisar si hay un error

Primero, siempre: el `traceId` de la respuesta (`ApiResponse`) y buscarlo en `ErrorLogs.TraceId` y en los logs del contenedor de SignupAPI.

| Síntoma | Dónde mirar |
|---|---|
| `400 SIGNUP_BLOCKED` al crear el alta | `SignupRiskFingerprints` por `VisitorId` / `IpAddress`, `IsFlagged=1`, `FlagReason = DUP_VISITOR_3_IN_24H`. Marcar `Cleared=1` libera. Log `Fingerprint flagged`. |
| `400 SPONSOR_NOT_FOUND` | El slug o `MemberId` no existe o el patrocinador no está `Active` (1). `validate-sponsor` aplica la misma regla (`SignupSponsor.Eligible`), así que la pantalla ya lo avisa; si pasa, el patrocinador cambió de estado entre la validación y la fase 1. |
| `503 CORPORATE_SPONSOR_NOT_CONFIGURED` | Alta sin patrocinador y el corporativo no existe o no está activo: `GlobalParameters` `Signup.CorporateSponsorMemberId` (o `ROOT001` si falta) y su `MemberProfiles.Status`. |
| `400 EMAIL_TAKEN` y la persona dice que nunca terminó | Existe un `AspNetUsers` con ese correo de una fase 1 anterior (que sí terminó su fase 1: desde 28e8862 una fase 1 que falla no deja nada). Ver `api/v1/admin/signups/pending` y `Orders` en `Pending` del `MemberProfiles` con ese `Email`. |
| `422 DUPLICATE_REPLICATE_SITE` | Sitio replicado ya tomado (carrera tras `validate-replicate-site`). Fila en `ErrorLogs` del `DomainExceptionMiddleware`. |
| `400 INTERNAL_ERROR` "An unexpected error occurred" en la fase 1 | `ErrorLogs` con `CodeSection = SignupAmbassadorCommand` o `SignupMemberCommand`. Causa típica: `DbUpdateException` tras agotar 5 reintentos. |
| `400 IDENTITY_CREATE_FAILED` | Identity rechazó el usuario por otra causa que el correo (p. ej. contraseña); el alta se deshizo entera, no quedan huérfanos. El mensaje trae los errores de Identity. |
| `409 SIGNUP_SPONSOR_BUSY` / `409 SIGNUP_EMAIL_BUSY` / `503 SIGNUP_SPONSOR_NOT_READY` | Candado `genealogy-children:{patrocinador}` o `signup-email:{CORREO}` ocupado más de 15 s (reintentar), o el nodo vigente del patrocinador en `GenealogyTree` sin `Node`. |
| `400 PRODUCT_NOT_ALLOWED_IN_COUNTRY` / `NO_VALID_PRODUCTS` | `CountryProducts` del país (`Countries.Iso2 = MemberProfiles.Country`) y `Products.IsActive`. |
| `400 NO_PRODUCTS_SELECTED` | `OrderDetails` del `signupId` vacío; la fase 2 falló o no se llamó. |
| `400 CARD_PAYMENTS_DISABLED` | `Signup.CardEnabled` (admin) no es `true`. Esperado. |
| `503 CARD_GATEWAY_NOT_CHARGING` | `Signup.CardEnabled` (admin) encendido con la pasarela stub (`StubSignupCardGateway`): el alta con tarjeta se rechaza sin tocar nada y deja fila en `ErrorLogs` (`CodeSection = CompleteSignupHandler`). Apagar el interruptor o registrar una pasarela real. |
| `402 CARD_DECLINED` | La pasarela real rechazó el cobro del total; el pedido sigue `Pending` y se puede reintentar con otra tarjeta u otro método. |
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
| Falta el Member/Builder Bonus | `CommissionEarnings` por `SourceOrderId`; `CommissionTypes.IsActive` e `IsSponsorBonus`; calificación del upline (`QualificationService`); nivel del pedido (≥ 2); que el pedido sea el de alta (`PedidosDeAlta`). El barrido `builder-bonus-sweep` repone en 7 días. Log `Builder Bonus sweep: error processing order`. |
| Importe del Member/Builder distinto del esperado | Promo que cubría `Orders.OrderDate` del pedido de alta (`CorporatePromos`, `ProductCommissionPromos`) y `AmountPromo` del tipo; la nota de la ganancia cita la promo aplicada. |
| Falta el FSB | `CommissionCountDowns` del patrocinador (por `UserId`), ventanas, nivel 3/4 de los dos reclutas y su actividad en el momento de calificar (`MembershipStatusHistories`); si la W1 se ganó en la extendida, W2 y W3 no existen; job `fsb-sweep`. Mitades retenidas: `CommissionEarnings.Status = OnHold` con `RebillDeadline`. |
| Comisiones del alta canceladas o con contra-asiento negativo | Reverso del alta: notas con `[signup-reversal]` y el motivo (cancelación, devolución, contracargo, suspensión o terminación). Solo actúa si el cobro fue hace ≤ 14 días (`SignupCommissionReversal.ChargedAtAsync`). |
| Cancelación o devolución que **no** revirtió | El cobro tiene más de 14 días (`OutsideWindow`), el pedido no es el del alta (`NotSignupOrder`: el primero del miembro por fecha) o la devolución fue parcial. |
| Comisión duplicada (raro) | El índice único lo impide para la primera mitad; buscar en `ErrorLogs` choques de `IX_CommissionEarnings_SourceOrderId_CommissionTypeId`. |
| Un job "no corre" | `/hangfire`: el job debe estar en la cola del servicio que lo ejecuta (`signups`, `bizcenter`, `rank`). Sin `QueueName` el job se queda en `default` sin trabajador (`Program.cs:462-467`). Si el estado es `JobLoadException`, lo encoló el planificador de otro servicio que no carga el ensamblado de SignupAPI (abierto para `fsb-sweep`, `builder-bonus-sweep`, `contest-points-sweep` y `entrax-signup-sweep`; ver sección 5). |
| La página de alta tarda o se ve sin datos al primer pintado | `SignupApiBaseUrl` del host `Signups`; `/health/cache` de SignupAPI (`memoryFallback = true` → Redis caído). |

---

## 8. Dónde modificar

| Quiero cambiar… | Archivo o tabla | Pruebas a correr |
|---|---|---|
| Campos o validaciones del formulario | `MLMConquerorGlobalEdition.SignupAPI/DTOs/*Request.cs`, `DTOs/Validators/*`, `DTOs/Validation/ValidationPatterns.cs`; pantallas `Signups.Client/Pages/Signup.razor` y `MemberJoin.razor` | `Validators/*`, `CamposDeLaFase1BloqueadosTests`, `Features/Signups/SignupAmbassadorHandlerTests`, `SignupMemberHandlerTests` |
| Qué se crea en la fase 1 | `SignupAmbassadorHandler.cs`, `SignupMemberHandler.cs`; usuario de Identity y candado del correo en `Services/SignupAccount.cs` | `SignupAmbassadorHandlerTests`, `SignupMemberHandlerTests`, `NombreDeSitioVacioTests`, `AltaSinNodoOCandadoOcupadoTests`, `SqlServerAltasConcurrentesTests`, `AltaAtomicaYCorporativaTests`, `SqlServerCorreoRepetidoTests` |
| Quién puede patrocinar o el miembro corporativo | `Services/SignupSponsor.cs` (fase 1 y `validate-sponsor`); `GlobalParameters` `Signup.CorporateSponsorMemberId` | `AltaAtomicaYCorporativaTests`, `CorreccionesDelAltaTests`, `ValidateSponsorHandlerTests` |
| Edad mínima | `SignupAmbassadorHandler.cs:58` y `AmbassadorSignupRequestValidator.cs:140` (los dos) | `AmbassadorSignupRequestValidatorTests`, `SignupAmbassadorHandlerTests` |
| Ventanas del FSB | Iniciales: `MLMConquerorGlobalEdition.SharedKernel/ReglasDelAlta.cs:36-54` (`VentanasIniciales`, la lee `SignupAmbassadorHandler.cs:247`). Avance y pérdida de W2/W3: `FastStartReglas.cs` (`DiasDeLaVentanaSiguiente`, `Ventana1GanadaEnExtendida`, `Evaluar`) | `Services/FastStartBonusServiceTests`, `Jobs/FastStartBonusSweepJobTests`, `Jobs/FastStartReglaUnicaTests` |
| Niveles que dan FSB | `FastStartReglas.cs:33` (`NivelesQueCuentan`, la leen alta, barrido, admin y motor). `ReglasDelAlta.NivelesConFastStart` repite [3, 4] pero nadie la lee | Las mismas |
| Importe de cualquier bono | `CommissionTypes.Amount` / `AmountPromo` / `Percentage` en la base o admin | `SponsorBonusServiceTests`, `BonoDePatrocinioReglaUnicaTests`, `FastStartBonusServiceTests` |
| Regla de promociones del Member/Builder | `BonoDePatrocinio.cs` (`Monto`, `PromosAsync`) | `BonoDePatrocinioReglaUnicaTests` |
| Encender o apagar un bono | **Solo `CommissionTypes.IsActive`** | — |
| Regla del diferencial o de calificado del Builder | `BonoDePatrocinio.cs:86-143` (un solo sitio para alta, barrido y motor); `QualificationService.cs` | `SponsorBonusServiceTests`, `BuilderBonusSoloCalificadosTests`, `BonoDePatrocinioReglaUnicaTests` |
| Qué pedido es el de alta | `MLMConquerorGlobalEdition.Repository/Queries/PedidosDeAlta.cs` | `BonoDePatrocinioReglaUnicaTests` |
| Productos por país | Tabla `CountryProducts` | `SelectProductsHandlerTests` |
| Precio o puntos de un producto | Tabla `Products` (`SetupFee`, `MonthlyFee`, `QualificationPoins`) | — |
| Descripción de un producto en otro idioma | Admin: Productos → Traducciones (tabla `ProductTranslations`) | `ProductTranslationsTests`, `DescripcionTraducidaTests` |
| Fórmula del total del pedido | `SelectProductsHandler.cs:103,110` **y** `GetProductsHandler.cs:76,105` (lo que muestra la pantalla); si cambia la forma del DTO, subir la versión de `CacheKeys.SignupProducts` | `SelectProductsHandlerTests`, `PrecioDelAltaTests` |
| Métodos de pago admitidos | `CompleteSignupHandler.cs:206-221`, `DTOs/PaymentMethodType.cs`; pestañas en `Signups.Client` | `MetodosAdmitidosEnElAltaTests`, `TarjetaApagadaEnElAltaTests`, `DescuentoCerradoEnElAltaTests`, `Entrax/PestanaDeTarjetaDelAltaTests`, `Entrax/OpcionesDePagoDelAltaTests` |
| Encender la tarjeta | `Signup.CardEnabled` (admin) **y** registrar una pasarela real en lugar de `StubSignupCardGateway` (`Program.cs:123`, `Services/SignupCardGateway.cs`) | `TarjetaApagadaEnElAltaTests`, `TarjetaSinCobroRealTests`, `Billing/TokenizacionDeTarjetaTests` |
| Monedas cripto | `TokenPurchaseContracts.cs:19` (compartido con Billing) y direcciones en `GlobalParameters` | `AltaPorCriptoTests`, `CriptoDeTokensNoEsUnAltaTests` |
| Quién confirma cripto o hace Re-check | `AppRoles.CryptoPaymentApprovers` | `ConfirmarCobroEnCriptoRolesTests`, `Entrax/EntraxSignupsControllerTests` |
| Qué hace la activación | `SignupActivationService.cs` (único sitio para las tres vías) | `ActivacionUnDeltaPorAltaTests`, `SignupRankInputsTests`, `NivelDeAltaGuardadoTests`, `Entrax/ActivarAltaPendienteTests`, `Entrax/UnPedidoSeActivaUnaVezTests`, `CompleteSignupHandlerTests` |
| Duración del primer periodo | `SignupActivationService.cs:63-65` | `CompleteSignupHandlerTests` |
| Puntos por membresía activa | `MLMConquerorGlobalEdition.Repository/Services/Teams/MembershipPointsDeltas.cs` | `Features/Membership/Puntos*Tests`, `SqlServerCandadoDePuntosTests` |
| Entrax (países, tiempos, lote) | `appsettings` sección `Entrax` | `Entrax/EntraxOptionsTests`, `EntraxConfiguracionTests`, `EntraxSignupSweepJobTests` |
| Lógica de liquidación Entrax | `MLMConquerorGlobalEdition.SignupAPI/Services/Entrax/EntraxSignupSettlement.cs` | `Entrax/EntraxSignupSettlementTests`, `LiquidacionSimultaneaTests`, `SqlServerEntraxSettlementTests`, `QrSustituidoTests` |
| Antifraude | `FraudGuard:*` en configuración o `FraudFingerprintService.cs` | `Services/FraudFingerprintServiceTests` |
| Plazo de colocación | `ReglasDelAlta.PlazoDeColocacionDias` **y** los cuatro literales de BizCenter y AdminAPI listados en 6.1 | `Features/Placement/PlaceMemberHandlerTests`; BizCenter.Tests `Binario/*`; AdminAPI.Tests `Features/Placement/*` |
| Quién se coloca en tanda | `MLMConquerorGlobalEdition.Repository/Services/Teams/PendingPlacements.cs` y el filtro de `PlacementService.PlaceBulkAsync` | `CorreccionesDelAltaTests`; BizCenter.Tests `Binario/*` |
| Ventana de reversión de 14 días, qué se revierte y cómo | `MLMConquerorGlobalEdition.Repository/Services/Commissions/SignupCommissionReversal.cs` (un solo sitio para todos los disparadores) | `Services/SignupCommissionReversalTests`, `Features/Membership/CancelMembershipHandlerTests`, `Jobs/CancelacionProgramadaRevierteComisionesDelAltaTests`, `Webhooks/DevolucionDeLaPasarelaRevierteComisionesDelAltaTests`; Billing.Tests `DevolucionRevierteComisionesDelAltaTests`; AdminAPI.Tests `SuspensionYTerminacionRevierteComisionesDelAltaTests`; CommissionEngine.Tests `ReverseSponsorBonusHandlerTests` |
| Respuesta HTTP de un código de error | `SignupsController.cs:94-101` (fase 1) y `:143-155` (fase 3); excepciones de dominio en `DomainExceptionMiddleware` | `CorreccionesDelAltaTests` |
| Frecuencia de un job | `MLMConquerorGlobalEdition.SignupAPI/Program.cs:450-497` (o el `Program.cs` del servicio dueño); zona `HoraNuevaYork.Zona` | — |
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
| `Features/Signups/AltaAtomicaYCorporativaTests`, `SqlServerCorreoRepetidoTests` | Fase 1 atómica (Identity falla y no queda nada), alta sin patrocinador al corporativo y `CORPORATE_SPONSOR_NOT_CONFIGURED`; dos altas simultáneas con el mismo correo (SQL Server). |
| `Features/Signups/CorreccionesDelAltaTests` | 422 de las excepciones de dominio, `validate-sponsor` solo activos, nivel de la suscripción, cola de rango en la activación, índice de `CommissionCountDowns`, colocación solo de ambassadors activos y lectura de `ReglasDelAlta`. |
| `Features/Signups/PrecioDelAltaTests` | `GetProducts` y el pedido con el mismo total (alta + mensualidad) y la clave de caché. |
| `Features/Signups/SelectProductsHandlerTests`, `NivelDeAltaGuardadoTests` | Fase 2, restricción por país, nivel de alta. |
| `Features/Signups/CompleteSignupHandlerTests`, `MetodosAdmitidosEnElAltaTests`, `TarjetaApagadaEnElAltaTests`, `TarjetaSinCobroRealTests`, `DescuentoCerradoEnElAltaTests`, `CanjeDeTokenEnElAltaTests`, `AltaPorCriptoTests`, `CriptoDeTokensNoEsUnAltaTests`, `ConfirmarCobroEnCriptoRolesTests` | Fase 3 por método, interruptores, canje, cripto y roles. |
| `Features/Signups/ActivacionUnDeltaPorAltaTests`, `SignupRankInputsTests` | Lo que deja la activación para estadísticas y rango. |
| `Features/Signups/ValidateSponsorHandlerTests`, `ValidateReplicateSiteHandlerTests`, `GetMembershipLevelsHandlerTests`, `Features/Tokens/ValidateTokenHandlerTests` | Consultas de apoyo. |
| `Entrax/*` (30 archivos) | Checkout, callback y firma, liquidación (también simultánea y en SQL Server), barrido, QR sustituido, caducidad local, reparación del usuario, opciones de pago, flujo de pantalla. |
| `Services/SponsorBonusServiceTests`, `BonoDePatrocinioReglaUnicaTests`, `BuilderBonusSoloCalificadosTests`, `FastStartBonusServiceTests`, `TokenRedemptionServiceTests`, `FraudFingerprintServiceTests` | Bonos (regla única y promociones), calificados, canje, antifraude. |
| `Services/SignupCommissionReversalTests` | Reverso del alta: pendiente y pagado, idempotencia, Builder por rango, Fast Start, Boost, dentro y fuera de 14 días, ventana desde la activación y desde el pago, pedido que no es el del alta. |
| `Jobs/FastStartBonusSweepJobTests`, `Jobs/FastStartReglaUnicaTests`, `Jobs/ApplyMemberStatisticDeltasJobTests`, `Jobs/CancelacionProgramadaRevierteComisionesDelAltaTests` | Barrido FSB y regla única del FSB, vaciado de estadísticas, cancelación programada con reverso. |
| `Features/Placement/*` | Colocación, baja, validación, concurrencia (SQL Server). |
| `Features/Membership/*` | Cancelación, subida apagada, bajada, puntos por membresía, cambios concurrentes. |
| `Validators/*` | Validadores de DTO. |
| `CamposDeLaFase1BloqueadosTests`, `Billing/*`, `Middleware/RebotePortalSessionBounceTests`, `Middleware/ConfiguracionDelClienteTests`, `SignupsClientLigeroTests` | Pantallas: campos bloqueados, tokenización en el navegador, rebote de sesión, configuración del cliente. |
| `Localizacion/RecursosDelAltaTests`, `Localizacion/PaginasDelAltaLocalizadasTests`, `Localizacion/IdiomaDelAltaTests` | Idioma del alta: paridad de los nueve `LiteResources*.resx` (claves, marcadores, nada en inglés, códigos de error), ningún texto escrito a mano en los `.razor`, las dos páginas pintadas en cada idioma en todos sus pasos, cookie → navegador → inglés, `/culture`, cultura hacia WebAssembly, errores por código, formatos de moneda, selector. |
| `Webhooks/*` | Devolución o contracargo de la pasarela cancela la membresía y revierte las comisiones del alta. |

Otras pruebas relacionadas: `MLMConquerorGlobalEdition.BizCenter.Tests/Binario/*` (colocación y autocolocación), `MLMConquerorGlobalEdition.AdminAPI.Tests/Features/Placement/*`, `MLMConquerorGlobalEdition.AdminAPI.Tests/Features/Members/SuspensionYTerminacionRevierteComisionesDelAltaTests`, `MLMConquerorGlobalEdition.Billing.Tests` (Spreedly, cobro recurrente, `Features/DevolucionRevierteComisionesDelAltaTests`), `MLMConquerorGlobalEdition.CommissionEngine.Tests/Features/ReverseSponsorBonusHandlerTests`.

`BuilderBonusSweepJob` se prueba a través de la regla compartida (`BonoDePatrocinioReglaUnicaTests`, `BuilderBonusSoloCalificadosTests`); no encontré pruebas de `ContestPointsSweepJob`.

---

## 10. Riesgos y puntos dudosos detectados

Estado al 29-nov-2026 (HEAD 65d9ae4). Se conserva la numeración original; los nuevos van al final.

1. **Precio en pantalla distinto del total cobrado.** **CORREGIDO (29-nov-2026, commit 28e8862).** Decisión de Nick: el alta cobra `SetupFee + MonthlyFee`. `GetProducts` devuelve ese total en `Price` y el desglose en `SetupFee` y `MonthlyFee`; Signup y MemberJoin muestran el total de hoy y el recurrente; la clave de caché es una sola (`CacheKeys.SignupProducts`, v2) y el admin invalida con la misma.
2. **Huérfanos si falla Identity.** **CORREGIDO (29-nov-2026, commit 28e8862).** El usuario de Identity se crea dentro de la misma transacción que perfil, pedido, suscripción y nodo (`SignupAccount`); si falla se deshace todo. Candado `signup-email` por correo con nueva comprobación dentro: dos altas con el mismo correo dejan una y la otra recibe `EMAIL_TAKEN`. El aviso a la línea sale solo tras confirmar.
3. **Sitio replicado duplicado = error genérico.** **CORREGIDO (29-nov-2026, commit 28e8862).** `ErrorHandlingBehavior` deja pasar las excepciones de dominio (`DomainExceptionMarker`) y `DomainExceptionMiddleware` responde `422 DUPLICATE_REPLICATE_SITE`, en todos los servicios.
4. **`validate-sponsor` no mira el estado.** **CORREGIDO (29-nov-2026, commit 28e8862).** `validate-sponsor` y la fase 1 usan la misma regla (`SignupSponsor.Eligible`: solo activos).
5. **Alta sin patrocinador crea una raíz nueva.** **CORREGIDO (29-nov-2026, commit 28e8862).** Se asigna al miembro corporativo (`Signup.CorporateSponsorMemberId` o `ROOT001`); sin corporativo activo falla cerrada con `503 CORPORATE_SPONSOR_NOT_CONFIGURED`. Ya no nace ninguna raíz.
6. **Nivel de la suscripción sin validar contra los productos.** **CORREGIDO (29-nov-2026, commit 28e8862).** `select-products` alinea el nivel de la suscripción con el más alto de los productos elegidos.
7. **`BuilderBonusSweepJob` mira todos los pedidos `Completed`.** **CORREGIDO (29-nov-2026, commit 98bd329).** El barrido y la ruta manual del motor solo pagan el pedido de alta (`PedidosDeAlta`), nunca una renovación.
8. **Promociones distintas en el alta y en el barrido.** **CORREGIDO (29-nov-2026, commit 98bd329).** Las tres vías usan `BonoDePatrocinio`: promo anclada en la fecha del pedido de alta, regla de producto con `AmountPromo` (nulo = monto estándar) y, si no, el multiplicador de la promo corporativa.
9. **La cancelación en 14 días no revierte el FSB.** **CORREGIDO (29-nov-2026, commit 23ce3cb).** `SignupCommissionReversal` revierte todo lo del alta (Member, Builder de todos los niveles, Fast Start con sus partes retenidas, parte del Boost) desde cancelación inmediata y programada, devolución, contracargo, suspensión y terminación, con ventana de 14 días desde el cobro.
10. **`RankEvaluationQueue` se llena en la fase 1, antes del pago.** **CORREGIDO (29-nov-2026, commit 28e8862).** La cola de rango se llena en la activación (`SignupActivationService`).
11. **`CommissionCountDowns.MemberId` sin índice.** **CORREGIDO en el código (29-nov-2026, commit 28e8862); ABIERTO en la base.** El índice está en el modelo y en la migración `IndiceContadoresPorMiembro`, que está creada pero **no aplicada**: hasta aplicarla la búsqueda sigue recorriendo la tabla.
12. **`PendingPlacements` no filtra por tipo ni estado.** **CORREGIDO (29-nov-2026, commit 28e8862).** `PendingPlacements` y `PlaceBulkAsync` solo colocan ambassadors activos: ni clientes ni altas sin pagar.
13. **Reglas repetidas en dos sitios.** **CORREGIDO en lo principal (29-nov-2026, commits 28e8862, 98bd329 y 23ce3cb); quedan restos abiertos.** Fuente única: plazo de colocación y ventanas iniciales del FSB en `ReglasDelAlta` (SharedKernel), niveles y avance del FSB en `FastStartReglas`, diferencial del Builder en `BonoDePatrocinio`, ventana de 14 días en `SignupCommissionReversal.WindowDays`. Abierto: el plazo de 30 días sigue como literal en cuatro handlers de BizCenter y AdminAPI (ver 6.1); `ReglasDelAlta.VentanaDeReversionDias` y `NivelesConFastStart` duplican valores de `SignupCommissionReversal` y `FastStartReglas` sin que nadie las lea, y el comentario de `ReglasDelAlta` aún dice que el FSB y la cancelación usan literales. Sin daño hoy (los valores coinciden), pero conviene unificarlos.
14. **Tarjeta sin cobro.** **CORREGIDO (29-nov-2026, commit 28e8862).** Con `Signup.CardEnabled` (admin) encendido y la pasarela stub el alta con tarjeta se rechaza (`CARD_GATEWAY_NOT_CHARGING`, en `ErrorLogs`); con una pasarela que cobra se cobra el total antes de activar y un rechazo no activa (`CARD_DECLINED`). `payment-options` no ofrece la tarjeta sin pasarela que cobre. Sigue pendiente el cobro real con 3DS Global de Spreedly para poder ofrecerla.
15. **Front del alta sin localización.** **CORREGIDO (29-nov-2026).** Decisión de Nick: el alta sale en los mismos nueve idiomas que los portales. Textos en `LiteResources*.resx`, idioma por cookie → navegador → inglés, selector compartido con los portales y errores de la API traducidos por código (ver 2.1). Quedan en el idioma de la base los nombres y descripciones de productos y los nombres de países, y el texto del servidor de un código de error que aún no tenga traducción.
16. **Jobs del alta con `JobLoadException` en Hangfire local.** ABIERTO. `fsb-sweep`, `builder-bonus-sweep`, `contest-points-sweep` y `entrax-signup-sweep` (tipos en el ensamblado de SignupAPI) aparecen así cuando los encola el planificador de otro servicio. Se arreglan con el patrón de 34d64ee (tipo en Repository detrás de una interfaz y cola explícita). Ver sección 5.
