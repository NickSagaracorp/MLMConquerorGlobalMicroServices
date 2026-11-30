# Fast Start Bonus y Builder Bonus

**Alcance:** cálculo, pago, retención de la segunda mitad y barridos del Fast Start Bonus (FSB, categoría 2); y, en sección aparte, el Member Bonus y el Builder Bonus (categorías 1, 6 y 7), que el barrido `BuilderBonusSweepJob` completa. Lo común a todas las comisiones (tabla `CommissionTypes`, ciclo de vida de `CommissionEarnings`, pagos y payout) está en [comisiones-general.md](comisiones-general.md). El detalle del Member Bonus está en [comisiones-sponsor-bonus.md](comisiones-sponsor-bonus.md).

**Última revisión:** 29-nov-2026 (horarios y fechas en hora de Nueva York; regla única del FSB y del Builder del commit `98bd329`, reverso del alta del `23ce3cb`, colas explícitas del `063555f`)

Las rutas de código son relativas a la raíz del repositorio y llevan la línea (`archivo.cs:línea`). Los valores de parámetros se leyeron con `SELECT` de la base LOCAL `MLMConquerorGlobalEditionDb` el 29-nov-2026; en otros entornos pueden ser distintos.

---

## 1. Qué es y cómo funciona

### 1.1 Fast Start Bonus en lenguaje claro

- Cada ambassador tiene, desde su alta, un **contador** con tres ventanas de tiempo (más una variante "extendida" de la primera).
- Si dentro de una ventana abierta tiene **dos reclutas directos Elite o Turbo** (nivel de membresía 3 o 4) inscritos en la ventana y **activos a la vez**, gana el FSB de esa ventana: hoy **150 por ventana**.
- El momento en que se cumple eso (el segundo recluta activo) es la **fecha de calificación**: es la fecha de la ganancia, el inicio de la ventana siguiente y el corte con el que se mide si cada recluta estaba activo. Quien estaba activo al calificar y canceló después **sigue contando** (salvo que su alta se revierta, ver 1.5).
- Se paga **la mitad (75) al calificar**. La otra mitad (75) queda **retenida** y se reparte en partes iguales entre los dos miembros que generaron el bono (37,50 cada uno). Cada parte espera **la recompra de su miembro** (renovación del mes siguiente) con 14 días de gracia. Si ese miembro recompra a tiempo, su parte se libera; si recompra tarde o no recompra, su parte se pierde (las demás no se ven afectadas).
- Al ganar la ventana 1 **en su parte normal** se abre la ventana 2 desde la calificación (7 días); al ganar la 2 se abre la 3 (7 días). Cada ventana se gana **una sola vez en la vida** del ambassador.
- **Decisión de Nick:** si la ventana 1 se gana en su parte **extendida** (después del fin de la normal), las ventanas 2 y 3 **se pierden**: no se abren ni se pagan. El motor y la pantalla usan la misma función (`FastStartReglas.Ventana1GanadaEnExtendida`).

### 1.2 Ventanas del contador

El contador se crea en el alta del ambassador (`MLMConquerorGlobalEdition.SignupAPI/Features/Signups/Commands/SignupAmbassador/SignupAmbassadorHandler.cs:246-263`) con las fechas de `ReglasDelAlta.VentanasIniciales(now)` (`MLMConquerorGlobalEdition.SharedKernel/ReglasDelAlta.cs:46-54`), anclado en el momento del alta (`now`):

| Ventana | Columnas en `CommissionCountDowns` | Valor inicial | Se mueve cuando |
|---|---|---|---|
| 1 normal | `FastStartBonus1Start` / `FastStartBonus1End` | alta → alta + 7 días | nunca (salvo reinicio por promo) |
| 1 extendida | `FastStartBonus1ExtendedStart` / `FastStartBonus1ExtendedEnd` | alta → alta + 14 días | nunca (salvo reinicio por promo) |
| 2 | `FastStartBonus2Start` / `FastStartBonus2End` | alta + 7 → alta + 14 | al ganar la ventana 1 en su parte normal: [calificación, calificación + 7] |
| 3 | `FastStartBonus3Start` / `FastStartBonus3End` | alta + 14 → alta + 21 | al ganar la ventana 2: [calificación, calificación + 7] |

Observaciones verificadas en el código:

- La ventana 1 normal y la extendida son, para el motor, **la misma ventana** (ambas se evalúan como ventana 1). Como la extendida siempre se crea con 14 días, en la práctica **la ventana 1 dura 14 días** para el cálculo; lo que cambia es qué pasa después (`MLMConquerorGlobalEdition.Repository/Services/Commissions/FastStartReglas.cs:127-141`).
- Ganar la ventana 1 en la extendida no abre la 2 y salta las ventanas 2 y 3 (`FastStartReglas.cs:140-141`, `:154`). La pantalla las marca como descalificadas y las oculta con la misma función (`MLMConquerorGlobalEdition.Repository/Services/Commissions/CommissionsService.cs:410-412`, `:434`).

### 1.3 Flujo paso a paso

**Una sola regla** en `MLMConquerorGlobalEdition.Repository/Services/Commissions/FastStartReglas.cs` (desde `98bd329`). La usan cuatro caminos: el alta, el barrido de cada 5 minutos, el relleno manual del admin y el endpoint del motor. Antes cada uno tenía su copia y el endpoint del motor otra regla distinta.

**Núcleo de la regla:**

| Pieza | Dónde | Qué hace |
|---|---|---|
| `NivelesQueCuentan`, `ReclutasPorVentana`, `DiasDeLaVentanaSiguiente` | `FastStartReglas.cs:33-36` | niveles 3 y 4; 2 reclutas; 7 días |
| `Ventana1GanadaEnExtendida` | `FastStartReglas.cs:42-43` | ganada después del fin de la normal y dentro de la extendida |
| `Calificacion` | `FastStartReglas.cs:85-108` | el primer momento en [inicio, min(ahora, fin)] con dos reclutas inscritos en la ventana y activos a la vez; si hay más, los de alta más antigua |
| `Evaluar` | `FastStartReglas.cs:116-166` | recorre las ventanas 1, 1 extendida, 2 y 3; salta las cerradas (salvo el relleno de una ventana pedida), las de tipo inactivo o monto 0, las ya ganadas y las perdidas por la extendida; un recluta no cuenta en dos ventanas de la misma pasada; abre la siguiente desde la calificación y la evalúa en la misma pasada |
| `Asientos` | `FastStartReglas.cs:171-203` | primera mitad `Pending` (`EarnedDate` = calificación, `PaymentDate` = calificación + `PaymentDelayDays`) y segunda mitad con `RebillHolds.Hold`, una parte por recluta |
| `TiposAsync` | `FastStartReglas.cs:206-211` | tipos FSB activos por `TriggerOrder` 1..3; con dos del mismo número, el de menor `Id` |
| `GanadasAsync` | `FastStartReglas.cs:214-225` | ventana → fecha de la ganancia no cancelada más antigua de su tipo |
| `ActividadAsync`, `Periodos` | `FastStartReglas.cs:232-287` | tramos en que la suscripción Elite/Turbo de cada miembro estuvo activa, leídos de `MembershipStatusHistories` (misma lectura que `SuscripcionesAlCorte` del Car) |
| `ReclutasAsync`, `ConActividad` | `FastStartReglas.cs:293-313` | reclutas directos con sus tramos activos recortados a su fecha de alta |
| `RepararVentana3` | `FastStartReglas.cs:318-323` | si la ventana 3 no tiene fechas y la 2 ya se ganó, la 3 empieza cuando se ganó la 2 |
| `UltimoPedidoAsync` | `FastStartReglas.cs:326-331` | último pedido `Completed` del recluta (pedido de origen de la primera mitad) |
| `CalcularPatrocinadorAsync` | `FastStartReglas.cs:340-381` | evalúa y asienta (sin guardar) el FSB de un patrocinador y actualiza su contador; lo usan el alta, el relleno y el motor |

**A. En tiempo real, al activarse el alta** (`MLMConquerorGlobalEdition.SignupAPI/Services/SignupActivationService.cs:118-120` → `MLMConquerorGlobalEdition.SignupAPI/Services/FastStartBonusService.cs:18-50`):

1. Sin patrocinador, no hace nada (`FastStartBonusService.cs:26`).
2. Toma el nivel de membresía más alto del pedido; si no es 3 (Elite) o 4 (Turbo), sale (`:29-30`; regla del nivel en `MLMConquerorGlobalEdition.Repository/Queries/OrderMembershipLevelQueries.cs:37`).
3. El miembro que se activa entra como recluta **activo desde ahora** (su suscripción aún no está guardada) (`:34-40`).
4. `FastStartReglas.CalcularPatrocinadorAsync`: busca el contador por el `UserId` (Guid) del patrocinador, repara la ventana 3, lee lo ganado y los reclutas con su actividad, evalúa y asienta. El pedido de origen es el del alta si el segundo recluta es el miembro nuevo; si no, el último pedido del segundo recluta o `SIGNUP-{patrocinador}-W{n}-{fecha}` (`:42-49`).

**B. Barrido cada 5 minutos** (`MLMConquerorGlobalEdition.SignupAPI/Jobs/FastStartBonusSweepJob.cs`): paga a quien ya califica y no cobró (por ejemplo si el alta falló a mitad o el segundo miembro se activó por otro camino).

1. Lee los tipos FSB activos con `FastStartReglas.TiposAsync` (`:101`).
2. Repara fechas de la ventana 3 que faltan (`:108`, `:212-243`).
3. Por conjuntos: contadores con alguna ventana abierta (`:111-134`), lo ya ganado con su fecha (`:141-150`), los reclutas con membresía Elite/Turbo **en cualquier estado** inscritos en alguna ventana (`:155-168`) y, solo para patrocinadores con 2 o más candidatos, su actividad (`:171-178`).
4. Por patrocinador, `FastStartReglas.Evaluar` decide en memoria; solo se escribe para quien cobra (`:249-281`). El `SourceOrderId` es el último pedido completado del segundo recluta, o `SWEEP-{patrocinador}-W{n}-{fecha}` (`:263-264`).
5. Un error en un patrocinador se registra y se limpia el contexto; los demás siguen (`:198-202`).

**C. Relleno manual del admin** (`MLMConquerorGlobalEdition.AdminAPI/Controllers/AdminMemberCommissionsController.cs:233-327`) y **D. endpoint del motor** (`MLMConquerorGlobalEdition.CommissionEngine/Features/CalculateFastStartBonus/CalculateFastStartBonusHandler.cs:34-87`): la misma `CalcularPatrocinadorAsync` (detalle en la sección 3).

```mermaid
flowchart TD
    A[Alta Elite/Turbo activada] --> R[FastStartReglas]
    S[FastStartBonusSweepJob cada 5 min] --> R
    M[Relleno admin / endpoint del motor] --> R
    R --> C{Ventana abierta, tipo activo,<br/>no ganada y no perdida?}
    C -- no --> X[No paga]
    C -- sí --> D{2 reclutas Elite/Turbo inscritos<br/>en la ventana y activos a la vez?}
    D -- no --> X
    D -- sí --> E[1a mitad Pending<br/>EarnedDate = calificación]
    D -- sí --> F[2a mitad: 1 parte OnHold<br/>por recluta con RebillDeadline]
    E --> G{Ventana 1 ganada<br/>en la extendida?}
    G -- sí --> P[Ventanas 2 y 3 perdidas]
    G -- no --> W[Abrir ventana siguiente<br/>calificación → +7 días]
    F --> H{Recompra del recluta<br/>antes de RebillDeadline?}
    H -- sí --> I[Parte pasa a Pending]
    H -- no / tarde --> J[Parte pasa a Cancelled]
```

### 1.4 Mitades retenidas hasta la recompra (común con el Boost)

La misma maquinaria sirve al FSB y al Boost Bonus (ver [comisiones-boost.md](comisiones-boost.md)).

**Retener** — `MLMConquerorGlobalEdition.Repository/Services/Commissions/RebillHolds.cs`:

| Elemento | Dónde | Qué hace |
|---|---|---|
| `GraceDays = 14` | `RebillHolds.cs:15` | días de gracia del plan |
| `DeadlineFor(enrollDate)` | `RebillHolds.cs:21-22` | `fecha de alta + 1 mes + 14 días`, hasta las 23:59:59 de ese día |
| `Split(amount, parts)` | `RebillHolds.cs:28-35` | reparte en centavos; el último se queda el resto para que sume exacto |
| `Hold(...)` | `RebillHolds.cs:42-80` | una fila por miembro en `OnHold`, con `SourceMemberId` = el miembro que debe recomprar, `RebillDeadline`, `PaymentDate` provisional = la fecha límite, **sin `SourceOrderId`** (el pedido va en `Notes`) y nota `rebill-50pct: espera la recompra de X hasta yyyy-MM-dd` |

En el FSB la `EarnedDate` de las partes retenidas es la fecha de calificación (la misma de la primera mitad): el reverso del alta identifica un bono por beneficiario, tipo y `EarnedDate`.

**Liberar o vencer** — `MLMConquerorGlobalEdition.Repository/Services/Commissions/RebillHoldResolver.cs`:

- Toma las filas `Status = OnHold` con `SourceMemberId` y `RebillDeadline` (todas, o las de un miembro) (`RebillHoldResolver.cs:34-37`).
- Cuenta como **recompra** un pedido `Completed` del miembro, **ligado a una suscripción** (`MembershipSubscriptionId` no nulo), con `OrderDate` posterior a la retención (`EarnedDate`) y no posterior a la fecha límite (`:50-59`, `:73-75`). El pedido del alta no cuenta porque es anterior a la retención.
- Con recompra: pasa a `Pending`; `PaymentDate` = fecha de la recompra + `PaymentDelayDays` del tipo (FSB) o la fecha de pago del Boost si la categoría es 4; añade a `Notes` "liberada: recompra {pedido} del {fecha}" (`:77-89`).
- Sin recompra y con la fecha límite vencida: pasa a `Cancelled` con "perdida: sin recompra..." (`:90-98`).
- Lo demás sigue esperando. Es idempotente: solo toca lo que sigue `OnHold` (`:105-106`).

**Quién lo llama:**

| Disparador | Dónde | Cuándo |
|---|---|---|
| Recompra exitosa (pipeline de cobro recurrente) | `MLMConquerorGlobalEdition.Billing/Services/Recurring/HighVolume/RecurringChargeWorker.cs:295-306` escribe dos filas en `CommissionTriggerQueues` (`TriggerType` = `FastStartBonus` y `BoostBonus`, constante en `:27`); `MLMConquerorGlobalEdition.Billing/Services/Recurring/HighVolume/DownstreamTriggers.cs:109-146` agrupa por miembro y encola **un** trabajo Hangfire en la cola `billing`; `MLMConquerorGlobalEdition.Billing/Services/Recurring/HighVolume/CommissionTriggerDispatcher.cs:27-33` resuelve las retenciones de ese miembro | minutos después de la renovación |
| Barrido | `MLMConquerorGlobalEdition.Billing/Jobs/RebillHoldSweepJob.cs:28-34`, registrado en `MLMConquerorGlobalEdition.Billing/Program.cs:372-376` con `QueueName = "billing"` | cada hora, minuto 15 (cron en hora de Nueva York) |

El barrido cubre las recompras que no pasaron por el disparador (por ejemplo, la renovación por `RecurringBillingSweepJob` o un pago manual) y es el único que **vence** retenciones de quien nunca recompró.

**Estados** (`MLMConquerorGlobalEdition.Domain/Enums/CommissionEarningStatus.cs:3-15`): `Pending = 1`, `Paid = 2`, `Cancelled = 3`, `OnHold = 4`. El payout solo toma `Pending` con `PaymentDate` vencida (por ejemplo `MLMConquerorGlobalEdition.Billing/Services/Payout/Batch/PayoutBatchExportService.cs:60`), así que lo `OnHold` nunca se paga.

```mermaid
stateDiagram-v2
    [*] --> OnHold: RebillHolds.Hold
    OnHold --> Pending: recompra entre EarnedDate y RebillDeadline
    OnHold --> Cancelled: RebillDeadline vencida sin recompra
    OnHold --> Cancelled: reverso del alta (14 días)
    Pending --> Cancelled: reverso del alta (14 días)
    Pending --> Paid: payout
    Paid --> Paid: reverso del alta: contra-asiento negativo
```

### 1.5 Reverso del FSB cuando se revierte el alta de un recluta

Desde `23ce3cb` hay **una sola lógica** de reverso de todo lo que generó un alta: `MLMConquerorGlobalEdition.Repository/Services/Commissions/SignupCommissionReversal.cs` (detalle en [comisiones-sponsor-bonus.md](comisiones-sponsor-bonus.md) y [comisiones-general.md](comisiones-general.md)).

- **Ventana:** 14 días (`WindowDays`, `SignupCommissionReversal.cs:58`) contados desde el **cobro** del alta: la activación `Pending → Active` de la suscripción; si no hay rastro, el primer pago cobrado del pedido que no creó el webhook; si tampoco, la fecha del pedido (`:95-116`). Fuera de la ventana no se revierte nada.
- **Pedido del alta:** el primero del miembro por fecha, no el `LastOrderId` de la suscripción (`:84-88`).
- **Qué hace con el FSB** (`:192-201`): busca la primera mitad en la que el miembro fue el segundo recluta (por pedido de origen) y las partes retenidas que esperan a ese miembro; un bono es la primera mitad y sus partes (mismo beneficiario, tipo y `EarnedDate`) y **se revierte entero**, porque sin ese miembro el par de reclutas no existe.
- **Cómo:** lo `Pending` u `OnHold` se cancela; lo ya `Paid` recibe un contra-asiento negativo `Pending` del mismo tipo y sin pedido (los tipos FSB tienen `ReverseId = 0`), que descuenta el siguiente payout. Idempotente.
- **Disparadores:** cancelación inmediata (`MLMConquerorGlobalEdition.SignupAPI/Features/Membership/Commands/CancelMembership/CancelMembershipHandler.cs:76`) y programada (`MLMConquerorGlobalEdition.SignupAPI/Jobs/ProcessScheduledCancellationsJob.cs:145`), devolución total desde el admin (`MLMConquerorGlobalEdition.Billing/Features/Refund/RefundHandler.cs:134`), devolución o contracargo avisados por la pasarela (`MLMConquerorGlobalEdition.SharedAPICenter/Features/ProcessRefundWebhook/ProcessRefundWebhookHandler.cs:104`), suspensión o terminación desde el admin (`MLMConquerorGlobalEdition.AdminAPI/Features/Members/UpdateMemberStatus/UpdateMemberStatusHandler.cs:162`) y la ruta manual del motor (`MLMConquerorGlobalEdition.CommissionEngine/Features/ReverseSponsorBonus/ReverseSponsorBonusHandler.cs:47`).
- Revertir el FSB **no reabre** la ventana ni mueve el contador: la ganancia cancelada deja de contar como "ganada", así que si la ventana sigue abierta y aparece otro par de reclutas, el barrido puede volver a pagarla.

---

## 2. Partes y relación de proyectos

| Proyecto | Pieza | Papel |
|---|---|---|
| `MLMConquerorGlobalEdition.Repository` | `Services/Commissions/FastStartReglas.cs` | **regla única** del FSB (alta, barrido, relleno del admin, motor y la función de la pantalla) |
| | `Services/Commissions/RebillHolds.cs`, `RebillHoldResolver.cs` | retener, liberar y vencer segundas mitades |
| | `Services/Commissions/SignupCommissionReversal.cs` | reverso único de las comisiones del alta (incluido el FSB) |
| | `Services/Commissions/BonoDePatrocinio.cs`, `Queries/PedidosDeAlta.cs`, `Queries/CaminosVigentes.cs` | regla única del Member y Builder Bonus (sección 10) |
| | `Services/Commissions/CommissionsService.cs` | pantallas (lista y resumen de ventanas) para BizCenter y admin |
| | `Queries/OrderMembershipLevelQueries.cs` | nivel de membresía de un pedido (el más alto) |
| `MLMConquerorGlobalEdition.SharedKernel` | `ReglasDelAlta.cs` | ventanas iniciales del contador (`VentanasIniciales`) |
| `MLMConquerorGlobalEdition.SignupAPI` | `Services/FastStartBonusService.cs` | FSB en tiempo real al activar un alta (delega en `FastStartReglas`) |
| | `Services/SignupActivationService.cs:114-120` | llama al Sponsor/Builder y al FSB al activar el alta |
| | `Features/Signups/Commands/SignupAmbassador/SignupAmbassadorHandler.cs:246-263` | crea el contador de ventanas |
| | `Jobs/FastStartBonusSweepJob.cs` | barrido FSB cada 5 min |
| | `Jobs/BuilderBonusSweepJob.cs`, `Services/SponsorBonusService.cs` | Member y Builder Bonus (sección 10) |
| `MLMConquerorGlobalEdition.Billing` | `RecurringChargeWorker`, `DownstreamTriggers`, `CommissionTriggerDispatcher`, `Jobs/RebillHoldSweepJob.cs` | disparador de la recompra y barrido de retenciones |
| `MLMConquerorGlobalEdition.CommissionEngine` | `Features/CalculateFastStartBonus/` | recálculo manual por endpoint con la regla vigente |
| `MLMConquerorGlobalEdition.AdminAPI` | `AdminMemberCommissionsController`, `AdminCommissionsController`, `CorporatePromosController` | pantallas admin, relleno manual y reinicio de ventanas por promo |
| `MLMConquerorGlobalEdition.BizCenter` | `Controllers/CommissionsController.cs` + `Features/Commissions/GetFastStartBonus*` | API del BizCenter (delegan en `CommissionsService`) |
| `MLMConquerorGlobalEdition.SharedComponents` | `Components/Commissions/FastStartBonusReport.razor` | pantalla compartida BizCenter/admin |
| `MLMConquerorGlobalEdition.EmulacionRecompra` | `Program.cs` | herramienta interna de verificación (sección 9) |

---

## 3. API

| Método | Ruta | Controlador | Autorización | Qué hace |
|---|---|---|---|---|
| GET | `api/v1/bizcenter/commissions/fast-start-bonus?page&pageSize` | `MLMConquerorGlobalEdition.BizCenter/Controllers/CommissionsController.cs:186` | `[Authorize]` (miembro autenticado; usa su `MemberId`) | lista de ganancias FSB |
| GET | `api/v1/bizcenter/commissions/fast-start-bonus/summary` | `.../BizCenter/Controllers/CommissionsController.cs:197` | `[Authorize]` | resumen y estado de ventanas |
| GET | `api/v1/admin/members/{memberId}/commissions/fast-start-bonus` | `MLMConquerorGlobalEdition.AdminAPI/Controllers/AdminMemberCommissionsController.cs:134` | `SuperAdmin,Admin` | lista (mismo servicio) |
| GET | `api/v1/admin/members/{memberId}/commissions/fast-start-bonus/summary` | `AdminMemberCommissionsController.cs:129` | `SuperAdmin,Admin` | resumen (mismo servicio) |
| POST | `api/v1/admin/members/{memberId}/commissions/fast-start-bonus/backfill?force&window` | `AdminMemberCommissionsController.cs:233-327` | `SuperAdmin,Admin` | paga a mano el FSB con la regla única (detalle abajo) |
| POST | `api/v1/admin/commissions/fsb-countdown/backfill` | `MLMConquerorGlobalEdition.AdminAPI/Controllers/AdminCommissionsController.cs:133` | `SuperAdmin,Admin` | crea contadores a ambassadors que no tienen, anclados en su `EnrollDate` (`Features/Commissions/BackfillFsbCountdowns/BackfillFsbCountdownsHandler.cs:58-70`) |
| POST | `api/v1/admin/corporate-promos/{id}/reset-fsb-countdowns` | `MLMConquerorGlobalEdition.AdminAPI/Controllers/CorporatePromosController.cs:152` | `SuperAdmin,Admin` | reinicia ventanas por promo, una sola vez por promo (detalle en 6.3) |
| POST | `api/v1/commissions/calculate/fast-start-bonus` | `MLMConquerorGlobalEdition.CommissionEngine/Controllers/CommissionsController.cs:84-85` | `SuperAdmin,Admin` | recalcula el FSB del patrocinador del comprador con la regla única (detalle abajo) |

**Relleno manual del admin** (`AdminMemberCommissionsController.cs:233-327`), con la hora `HoraNuevaYork.Ahora` (`:240`):

- Sin `window`: evalúa las ventanas abiertas ahora. Con `window`: esa ventana aunque ya haya cerrado (`soloVentana`).
- Con `force=true`: corrige una ventana ya pagada. Si alguna de sus ganancias está `Paid`, **no corrige** y responde que hace falta un reverso (`:278-282`). Si no, cancela la primera mitad **y todas sus partes retenidas** con nota `[CORRECTED]` (`:284-290`) y recalcula; el pedido de origen va como `BACKFILL-{guid}` para no chocar con el índice único de la fila cancelada (`:295-298`). Lo cancelado solo se guarda si de verdad se recalcula (`:302-310`).
- Errores: `MEMBER_NOT_FOUND` y `COUNTDOWN_NOT_FOUND` (404). Sin ventana que pagar responde 200 con un mensaje que explica los motivos posibles (cerrada, ya ganada, perdida tras la extendida, menos de 2 reclutas activos a la vez).
- La respuesta incluye las ventanas pagadas, el monto `Pending`, los dos reclutas y las fechas nuevas de las ventanas 2 y 3.

**Endpoint del motor** (`CalculateFastStartBonusHandler.cs:34-87`, comando `OrderId` + `BuyerMemberId`): exige pedido `Completed` del comprador (`ORDER_NOT_FOUND` si no); si el pedido no es Elite/Turbo o el comprador no tiene patrocinador, responde éxito sin registros con el motivo en `SkippedReasons`; si no, `CalcularPatrocinadorAsync` sobre el patrocinador. Es idempotente (cada ventana una vez en la vida).

Pantallas: BizCenter `/commissions/fast-start` (`MLMConquerorGlobalEdition.BizCenterWeb/Components/Pages/FastStartBonus.razor`, igual en `BizCenterApp`) y admin, pestaña de comisiones del perfil del miembro (`MLMConquerorGlobalEdition.AdminWeb/Components/Pages/AdminMemberProfile.razor`, con `ApiBaseUrl` del admin). Ambas usan `FastStartBonusReport.razor`; los datos salen de `CommissionsService.GetFastStartBonusSummaryAsync` (`CommissionsService.cs:340-490`).

---

## 4. Tablas

| Tabla | Lee / escribe | Columnas clave |
|---|---|---|
| `CommissionTypes` | lee | `Id` 4, 5, 6; `CommissionCategoryId = 2`; `IsActive`; `IsPaidOnSignup = 1`; `IsSponsorBonus = 0`; `TriggerOrder` = número de ventana (1, 2, 3); `Amount` (monto total de la ventana); `PaymentDelayDays` |
| `CommissionCountDowns` (entidad `MemberCommissionCountDown`) | lee y escribe | `MemberId` = **`UserId` (Guid) del ambassador**, no su `MemberId`; las 8 columnas de fechas de la tabla 1.2 |
| `CommissionCountDownHistories` | escribe (reinicio por promo) | foto de las fechas antes de reiniciar; `Reason = promo:{id}` |
| `CommissionEarnings` | lee y escribe | `BeneficiaryMemberId` (patrocinador), `SourceMemberId` (2.º recluta en la 1a mitad; el recluta que debe recomprar en cada parte retenida), `SourceOrderId` (solo en la 1a mitad), `CommissionTypeId`, `Amount`, `Status`, `EarnedDate` (= calificación, igual en la mitad y sus partes), `PaymentDate`, `PeriodDate`, `RebillDeadline` (solo en las partes retenidas), `Notes` (nombres de los dos reclutas o la nota `rebill-50pct`; `[signup-reversal]` o `[CORRECTED]` en lo revertido o corregido) |
| `MemberProfiles` | lee | `MemberId`, `UserId`, `SponsorMemberId`, `EnrollDate`, nombres |
| `MembershipSubscriptions` | lee | `MemberId`, `SubscriptionStatus`, `MembershipLevelId` 3 o 4, `StartDate`, `CreationDate` |
| `MembershipStatusHistories` | lee | `SubscriptionId`, `ChangedAt`, `OldStatus`: estado de cada recluta en el momento de calificar; en el reverso, la activación `Pending → Active` (cobro del alta) |
| `Orders`, `OrderDetails`, `Products` | lee | nivel de membresía del pedido; `Orders.MembershipSubscriptionId`, `OrderDate`, `Status` para detectar la recompra |
| `CommissionTriggerQueues` | escribe (Billing) y marca | `BatchId`, `MemberId`, `OrderId`, `TriggerType`, `IsProcessed`, `ProcessedAt`, `ErrorMessage` |

Índices relevantes (`MLMConquerorGlobalEdition.Repository/Configurations/CommissionEarningConfiguration.cs`):

- Único `(SourceOrderId, CommissionTypeId)` filtrado a `SourceOrderId IS NOT NULL` (`:20-21`): por eso las partes retenidas van sin `SourceOrderId` y el relleno con `force` usa un pedido de origen nuevo.
- `RebillDeadline` filtrado a `Status = 4 AND IsDeleted = 0` (`:30-33`) para el barrido de retenciones.
- `CommissionCountDowns.MemberId`: índice creado en la migración `IndiceContadoresPorMiembro` (`28e8862`), **sin aplicar** todavía (ver [signup.md](signup.md)).

---

## 5. Procesos recurrentes

| Job | Servicio | Horario (cron, zona America/New_York) | Registro | Cola | Concurrencia | Idempotencia |
|---|---|---|---|---|---|---|
| `FastStartBonusSweepJob` (`fsb-sweep`) | SignupAPI | `*/5 * * * *` | `MLMConquerorGlobalEdition.SignupAPI/Program.cs:456-460` | `signups` | `DisableConcurrentExecution(600)` (`FastStartBonusSweepJob.cs:74`) | no paga una ventana con ganancia no cancelada de ese tipo para ese patrocinador (`FastStartReglas.cs:139`) |
| `RebillHoldSweepJob` (`rebill-hold-sweep`) | Billing | `15 * * * *` | `MLMConquerorGlobalEdition.Billing/Program.cs:372-376` | `billing` (explícita desde `063555f`) | `DisableConcurrentExecution(600)` (`RebillHoldSweepJob.cs:27`) | solo toca filas `OnHold` |
| `ICommissionTriggerDispatcher.DispatchAsync` | Billing | bajo demanda (lo encola `DownstreamTriggers`) | implementación en `MLMConquerorGlobalEdition.Billing/Program.cs:112` | `billing` | — | solo toca filas `OnHold` del miembro; la fila de la cola queda `IsProcessed = 1` |
| `BuilderBonusSweepJob` (`builder-bonus-sweep`) | SignupAPI | `*/10 * * * *` | `MLMConquerorGlobalEdition.SignupAPI/Program.cs:468-472` | `signups` | `DisableConcurrentExecution(600)` (`BuilderBonusSweepJob.cs:24`) | ver 10.4 |

Notas:

- Los crons se interpretan en **hora de Nueva York** (`TimeZone = HoraNuevaYork.Zona`); las fechas de negocio que escribe el código salen de `IDateTimeProvider.Now`, que es hora de Nueva York sin depender de la zona del servidor (`MLMConquerorGlobalEdition.SharedKernel/HoraNuevaYork.cs`).
- El FSB **no usa `CommissionPeriodRuns`**: no es un bono por periodo. Su idempotencia es "una ventana por ambassador para siempre" más el índice único por pedido.
- El barrido de FSB sí escribe en el contador (adelanta ventanas y repara la ventana 3).
- Los tres registros fijan `QueueName` explícita (`signups` o `billing`).
- **Abierto:** en el Hangfire local, `fsb-sweep` y `builder-bonus-sweep` aparecen con `JobLoadException`: sus clases viven en el ensamblado de SignupAPI y los planificadores de los otros servicios que comparten el almacenamiento no pueden cargarlas (riesgo R8).

---

## 6. Reglas de negocio y parámetros

### 6.1 Parámetros en `CommissionTypes` (valores en la base LOCAL)

| Id | Nombre | IsActive | IsPaidOnSignup | IsSponsorBonus | TriggerOrder | LevelNo | Amount | PaymentDelayDays |
|---|---|---|---|---|---|---|---|---|
| 4 | Fast Start Bonus - Window 1 | 1 | 1 | 0 | 1 | 1 | 150.00 | 4 |
| 5 | Fast Start Bonus - Window 2 | 1 | 1 | 0 | 2 | 1 | 150.00 | 4 |
| 6 | Fast Start Bonus - Window 3 | 1 | 1 | 0 | 3 | 1 | 150.00 | 4 |
| 32 | Reversal - Fast Start Bonus | 1 | 0 | 0 | 0 | 0 | NULL | 0 |

Cómo usa el código cada columna:

| Columna | Uso |
|---|---|
| `IsActive` | **único interruptor**: un tipo inactivo no se paga en ningún camino (filtro en `FastStartReglas.cs:208`). Apagar el tipo 5 apaga solo la ventana 2. |
| `IsPaidOnSignup = 1` y `IsSponsorBonus = 0` | identifican un tipo como FSB (también para el reverso del alta). Cambiarlos lo saca del FSB. |
| `TriggerOrder` | número de ventana (1, 2, 3). Con dos tipos activos del mismo `TriggerOrder` se usa el de menor `Id` en todos los caminos (`FastStartReglas.cs:210-211`); no debería haber duplicados. |
| `Amount` | monto **total** de la ventana; se paga `Amount / 2` y se retiene el resto (`FastStartReglas.cs:174-201`). `Percentage` y `AmountPromo` no se usan: el FSB usa `ActiveAmount`, que siempre es `Amount` (`MLMConquerorGlobalEdition.Domain/Entities/Commission/CommissionType.cs:36`). Un tipo con monto 0 no se evalúa (`FastStartReglas.cs:138`). |
| `PaymentDelayDays` | `PaymentDate` de la 1a mitad = calificación + días (`FastStartReglas.cs:189`); al liberar una parte retenida, `fecha de recompra + días` (`RebillHoldResolver.cs:80-83`). |
| `LevelNo` | no lo usa ningún camino del FSB (el endpoint del motor ya no recorre niveles). |
| `ReverseId` | 0 en los tipos FSB: el reverso del alta escribe el contra-asiento de lo pagado con el mismo tipo y sin pedido (`SignupCommissionReversal.cs:308`). El tipo 32 no lo usa el FSB. |

### 6.2 Reglas que viven en código (constantes)

| Regla | Valor | Dónde |
|---|---|---|
| Niveles de membresía que cuentan como recluta | 3 (Elite) y 4 (Turbo) | `FastStartReglas.cs:33`; repetido en `ReglasDelAlta.cs:33` (`NivelesConFastStart`, sin uso hoy) |
| Reclutas necesarios por ventana | 2, activos a la vez | `FastStartReglas.cs:35`, `:85-108` |
| Duración inicial de ventanas | 7 / 14 (extendida) / 7 / 7 días | `ReglasDelAlta.cs:36-54` (alta); literales en `BackfillFsbCountdownsHandler.cs:63-69` y `ResetFsbCountdownsHandler.cs:125-131` |
| Duración de la ventana 2/3 al adelantarse | 7 días desde la calificación | `FastStartReglas.cs:36`, `:151-163`; la pantalla repite el `AddDays(7)` (`CommissionsService.cs:418-430`) |
| Ventana 1 ganada en la extendida | pierde las ventanas 2 y 3 | `FastStartReglas.cs:42-43`, `:140-141`, `:154` |
| Reparto | 50 % al calificar, 50 % retenido repartido entre los 2 reclutas | `FastStartReglas.cs:171-203` |
| Gracia de la recompra | 14 días después de cumplirse 1 mes del alta del recluta | `RebillHolds.cs:15`, `:21-22` |
| Recompra válida | pedido `Completed` con `MembershipSubscriptionId`, entre la retención y la fecha límite | `RebillHoldResolver.cs:52-59`, `:73-75` |
| Recluta "activo" | activo **en el momento de calificar**, según `MembershipStatusHistories` | `FastStartReglas.cs:232-287` |
| Ventana de reverso del alta | 14 días desde el cobro | `SignupCommissionReversal.cs:58`, `:77` |

### 6.3 Reinicio de ventanas por promo

`MLMConquerorGlobalEdition.AdminAPI/Features/CorporatePromos/ResetFsbCountdowns/ResetFsbCountdownsHandler.cs`:

- Exige promo activa, con `ResetFsbCountdown = true` y sin haber corrido (`ResetFsbCountdownExecutedAt` nulo) (`:64-76`).
- Reinicia a quien no está `Terminated` y: tiene la ventana 3 vencida, o se inscribió hace 14 días o menos y no ganó la ventana 1 (`:142-149`).
- Guarda la foto previa en `CommissionCountDownHistories` y reescribe las fechas desde ahora con los mismos plazos del alta (`:124-131`).
- Ojo: no borra lo ganado; como cada ventana se gana una vez en la vida, quien ya ganó la ventana 1, 2 o 3 no vuelve a cobrarla tras el reinicio.

### 6.4 Cómo cambiar un parámetro

- **Monto de una ventana:** `UPDATE CommissionTypes SET Amount = ... WHERE Id IN (4,5,6)` (o desde la administración de tipos; ver [comisiones-general.md](comisiones-general.md)). Afecta solo a lo que se calcule después; lo ya creado (incluidas las partes `OnHold`) conserva su monto.
- **Días de pago:** `PaymentDelayDays` en los mismos tipos.
- **Encender/apagar una ventana o todo el FSB:** `IsActive` del tipo. No hay otro interruptor (ni en `appsettings`).
- **Plazos de ventanas, niveles que cuentan, número de reclutas, gracia:** son constantes en código (tabla 6.2); cambiarlos es un cambio de código (sección 8).

---

## 7. Dónde revisar si hay un error

| Síntoma | Dónde mirar |
|---|---|
| Un patrocinador con 2 Elite/Turbo no cobró | 1) `CommissionCountDowns` con `MemberId = UserId` del patrocinador (si no hay fila, no cobra nunca: usar el backfill de contadores). 2) ¿La fecha de alta de **ambos** reclutas cae dentro de la ventana? 3) ¿Hubo un momento, dentro de la ventana y antes de su fin, en que los **dos** estaban activos a la vez? Revisar `MembershipStatusHistories` de sus suscripciones Elite/Turbo. 4) ¿Ya hay una ganancia no cancelada de ese tipo para él? 5) ¿La ventana 1 se ganó en la extendida (ventanas 2 y 3 perdidas)? 6) ¿El tipo está `IsActive` y con monto > 0? 7) Log `FSB sweep: error processing sponsor` del SignupAPI. 8) ¿Corre `fsb-sweep` en Hangfire (riesgo R8)? |
| Cobró dos veces la misma ventana | Buscar ganancias del tipo con `Status <> 3`; con la regla única no debería ocurrir (cada ventana una vez y la corrección con `force` cancela la mitad y sus partes). Revisar filas anteriores a `98bd329`. |
| La segunda mitad no se liberó aunque el recluta recompró | 1) Fila `OnHold` con `SourceMemberId` = recluta y `RebillDeadline`. 2) ¿La renovación es `Orders.Status = Completed`, con `MembershipSubscriptionId` y `OrderDate` entre `EarnedDate` de la retención y `RebillDeadline`? 3) `CommissionTriggerQueues` del lote (`IsProcessed`, `ErrorMessage`). 4) Hangfire del Billing, cola `billing`, job `rebill-hold-sweep` y trabajos `ICommissionTriggerDispatcher`. 5) Log `RebillHoldSweepJob: ... liberadas`. |
| Una parte se perdió y el recluta sí pagó | Comparar `OrderDate` de la renovación con `RebillDeadline` (alta + 1 mes + 14 días, hasta 23:59:59). Si fue después, la regla la da por perdida. |
| Un FSB aparece cancelado con `[signup-reversal]` | El alta de uno de los dos reclutas se revirtió dentro de los 14 días del cobro (cancelación, devolución, contracargo, suspensión o terminación). Lo pagado tiene un contra-asiento negativo del mismo tipo. |
| Ventana 3 sin fechas (`0001-01-01`) | La reparan el alta y el barrido a partir del FSB2 ganado (`FastStartBonusSweepJob.cs:212-243`, `FastStartReglas.cs:318-323`). Si persiste, no hay FSB2 no cancelado. |
| La pantalla cuenta un recluta que el motor no (o al revés) | La pantalla cuenta las altas de reclutas con suscripción Elite/Turbo activa **hoy** (`CommissionsService.cs:344-360`); el motor mide si estaban activos al calificar (riesgo R9). |
| El reloj de la ventana parece desfasado horas | Todo usa hora de Nueva York (`HoraNuevaYork.Ahora` en el relleno, `AdminMemberCommissionsController.cs:240`, e `IDateTimeProvider.Now` en lo demás). Si aparece un desfase, buscar filas escritas antes de `2f367af`. |
| Monto distinto de 75 + 37,50 + 37,50 | `Amount` del tipo al momento del cálculo; el reparto en centavos deja el resto en la última parte (`RebillHolds.cs:28-35`). |

Consultas útiles (solo lectura):

```sql
-- Contador de un ambassador
SELECT c.* FROM CommissionCountDowns c JOIN MemberProfiles p ON p.UserId = c.MemberId WHERE p.MemberId = @memberId;
-- FSB y retenciones de un patrocinador
SELECT e.Id, e.CommissionTypeId, e.SourceMemberId, e.SourceOrderId, e.Amount, e.Status, e.EarnedDate, e.PaymentDate, e.RebillDeadline, e.Notes
FROM CommissionEarnings e WHERE e.BeneficiaryMemberId = @memberId AND e.CommissionTypeId IN (4,5,6) ORDER BY e.EarnedDate;
-- Retenciones que esperan a un recluta
SELECT * FROM CommissionEarnings WHERE Status = 4 AND SourceMemberId = @reclutaId;
-- Historia de estados de las suscripciones de un recluta
SELECT h.* FROM MembershipStatusHistories h JOIN MembershipSubscriptions s ON s.Id = h.SubscriptionId
WHERE s.MemberId = @reclutaId ORDER BY h.ChangedAt;
```

### Riesgos encontrados

| Id | Riesgo | Estado |
|---|---|---|
| R1 | El endpoint `POST api/v1/commissions/calculate/fast-start-bonus` usaba otra regla: monto completo sin retener, sin exigir 2 reclutas, decidido por `ProductCommissions.TriggerFastStartBonus` y recorriendo niveles por `LevelNo`. | **CORREGIDO (29-nov-2026, commit 98bd329)**: evalúa al patrocinador del comprador con `FastStartReglas.CalcularPatrocinadorAsync`, mitad ya y mitad retenida, idempotente (`CalculateFastStartBonusHandler.cs:34-87`). |
| R2 | La pantalla ocultaba las ventanas 2 y 3 si la 1 se ganaba en la extendida y el motor las seguía pagando. | **CORREGIDO (29-nov-2026, commit 98bd329)**: decisión de Nick, se pierden; motor y pantalla usan `FastStartReglas.Ventana1GanadaEnExtendida` (`FastStartReglas.cs:140-141`, `CommissionsService.cs:410-412`). |
| R3 | El relleno manual con `force=true` cancelaba la 1a mitad pero dejaba vivas sus partes `OnHold`: podía duplicar la segunda mitad. | **CORREGIDO (29-nov-2026, commit 98bd329)**: cancela la mitad y todas sus partes; si alguna está pagada no corrige y pide un reverso (`AdminMemberCommissionsController.cs:262-291`). |
| R4 | El relleno manual usaba `DateTime.UtcNow` en vez de la hora del resto del sistema. | **CORREGIDO (29-nov-2026, commit 2f367af)**: usa `HoraNuevaYork.Ahora` (`AdminMemberCommissionsController.cs:240`). |
| R5 | El recluta "activo" se medía **hoy**: si cancelaba antes de que corriera el barrido, dejaba de contar. | **CORREGIDO (29-nov-2026, commit 98bd329)**: se mide en el momento de calificar con `MembershipStatusHistories`, y ese momento es la fecha de la ganancia (`FastStartReglas.cs:85-108`, `:232-287`). |
| R6 | No había reverso del FSB si la membresía del recluta se cancelaba o se devolvía (`ReverseId = 0`; solo Member/Builder tenían `TryReverseAsync`). | **CORREGIDO (29-nov-2026, commit 23ce3cb)**: `SignupCommissionReversal` revierte el FSB entero (mitad y partes) dentro de los 14 días del cobro, con todos los disparadores (sección 1.5). Después de 14 días no se revierte; la parte retenida se pierde sola si no hay recompra. |
| R7 | `rebill-hold-sweep` se registraba sin `QueueName` y dependía del atributo `[Queue("billing")]`. | **CORREGIDO (29-nov-2026, commit 063555f)**: `QueueName = "billing"` explícita (`MLMConquerorGlobalEdition.Billing/Program.cs:372-376`). |
| R8 | `fsb-sweep` (y `builder-bonus-sweep`) aparecen con `JobLoadException` en el Hangfire local: sus clases viven en el ensamblado de SignupAPI y los planificadores de recurrentes de los otros servicios que comparten el almacenamiento no pueden cargar el tipo; a los 5 intentos el recurrente queda envenenado. | **Abierto**: se arregla con el mismo patrón del Rank Engine (clase o interfaz en Repository, implementación en SignupAPI y cola explícita; ver [rank-engine.md](rank-engine.md), commit `34d64ee`) y, tras desplegar, limpiando los registros envenenados de Hangfire con el SQL de ese documento. |
| R9 | La pantalla cuenta reclutas con suscripción activa **hoy** para el contador de cada ventana, mientras el motor mide si estaban activos al calificar: un recluta que canceló después de calificar deja de verse en el contador aunque el bono esté bien pagado. Solo afecta a lo que se muestra. | **Abierto**: no se tocó en `98bd329`; pasar la pantalla a `FastStartReglas.ActividadAsync`. Evidencia `CommissionsService.cs:344-360`. |
| R10 | Las duraciones iniciales de las ventanas siguen repetidas como literales en el backfill de contadores y en el reinicio por promo, y los niveles del FSB están en `FastStartReglas` y también en `ReglasDelAlta.NivelesConFastStart`. | **Abierto** (deuda técnica, no cambia resultados hoy): pasar `BackfillFsbCountdownsHandler.cs:63-69` y `ResetFsbCountdownsHandler.cs:125-131` a `ReglasDelAlta.VentanasIniciales` y dejar una sola constante de niveles. |

---

## 8. Dónde modificar

| Quiero cambiar | Archivo / tabla | Pruebas a correr |
|---|---|---|
| Monto de una ventana | `CommissionTypes.Amount` (Id 4, 5, 6) | ninguna de código; verificar con el emulador (`--fsb`) |
| Encender/apagar el FSB o una ventana | `CommissionTypes.IsActive` | — |
| Días hasta el pago | `CommissionTypes.PaymentDelayDays` | `RebillHoldResolverTests` |
| Duración de las ventanas iniciales | `ReglasDelAlta.cs:36-54` (alta) **y** `BackfillFsbCountdownsHandler.cs:58-70` **y** `ResetFsbCountdownsHandler.cs:124-131` (los dos últimos con literales, R10) | `Signups.Tests` (alta), `AdminAPI.Tests` (`CorporatePromosHandlerTests`) |
| Duración de la ventana 2/3 al adelantarse | `FastStartReglas.cs:36`, `:151-163` y la pantalla `CommissionsService.cs:418-430` | `FastStartReglaUnicaTests`, `FastStartBonusSweepJobTests` |
| Qué pasa si la ventana 1 se gana en la extendida | `FastStartReglas.Ventana1GanadaEnExtendida` (`:42-43`) y su uso en `Evaluar` (`:140-141`, `:154`); la pantalla usa la misma función | `FastStartReglaUnicaTests` |
| Niveles que cuentan como recluta (3, 4) | `FastStartReglas.cs:33`; la pantalla filtra por nombre de nivel "Elite"/"Turbo" (`CommissionsService.cs:350`) | `FastStartReglaUnicaTests`, `FastStartBonusServiceTests` |
| Número de reclutas o cuándo cuentan como activos | `FastStartReglas.cs:35`, `Calificacion` (`:85-108`), `ActividadAsync` (`:232-287`) | `FastStartReglaUnicaTests`, `FastStartBonusSweepJobTests` |
| Porcentaje que se paga ya / se retiene | `FastStartReglas.Asientos` (`:171-203`) | ídem + `RebillHoldResolverTests` |
| Días de gracia o qué cuenta como recompra | `RebillHolds.cs:15-22`, `RebillHoldResolver.cs:50-75` (afecta también al Boost) | `RebillHoldResolverTests`, `CalculateBoostBonusHandlerTests`, emulador por defecto |
| Reverso del FSB al revertir un alta | `SignupCommissionReversal.cs:155-228` (lo comparte con Member, Builder y Boost) | `SignupCommissionReversalTests` y las pruebas de cada disparador |
| Relleno manual | `AdminMemberCommissionsController.cs:233-327` | `BackfillFastStartTests` |
| Disparador de la recompra | `RecurringChargeWorker.cs:27`, `:295-306`; `DownstreamTriggers.cs:109-146`; `CommissionTriggerDispatcher.cs` | `DownstreamTriggersTests` |
| Frecuencia de barridos | `SignupAPI/Program.cs:456-460`, `Billing/Program.cs:372-376` (zona `HoraNuevaYork.Zona`, cola explícita) | — |
| Lo que muestra la pantalla | `CommissionsService.cs:333-490`, `FastStartBonusReport.razor`, textos en `SharedComponents/Resources/SharedResources*.resx` (9 idiomas) | `BizCenter.Tests` |

---

## 9. Pruebas y verificación

### 9.1 Pruebas existentes

| Proyecto | Archivo | Qué cubre |
|---|---|---|
| `MLMConquerorGlobalEdition.Signups.Tests` | `Jobs/FastStartReglaUnicaTests.cs` (7) | la regla única: con la ventana 1 ganada en la extendida ni el barrido ni el alta abren o pagan la ventana 2; ganada en la normal, la 2 se abre desde ese momento; un recluta activo al calificar que canceló después sigue contando; uno que canceló antes de que entrara el segundo no cuenta; pantalla y motor comparten la regla de la extendida |
| | `Jobs/FastStartBonusSweepJobTests.cs` (6) | paga la mitad, retiene y abre la ventana 2; segunda corrida no repite; recluta con dos suscripciones cuenta una vez; VIP o fuera de ventana no cuentan; deriva la ventana 3; sin ventana abierta no paga |
| | `Services/FastStartBonusServiceTests.cs` (3) | nivel del pedido con Lifestyle + Elite en cualquier orden; Lifestyle solo no paga |
| | `Services/SignupCommissionReversalTests.cs` (16) | reverso del alta: pendiente y pagado, idempotencia, FSB entero, Boost, dentro y fuera de 14 días, ventana desde la activación y desde el pago, pedido que no es el del alta |
| `MLMConquerorGlobalEdition.AdminAPI.Tests` | `Controllers/BackfillFastStartTests.cs` (2) | con `force` cancela la mitad y sus partes retenidas y no duplica la segunda mitad; no paga la ventana 2 si la 1 se ganó en la extendida |
| `MLMConquerorGlobalEdition.CommissionEngine.Tests` | `Features/RebillHoldResolverTests.cs` (7) | reparto exacto; libera solo la parte del miembro; vence sin recompra; recompra tardía no libera; el pedido del alta o sin membresía no cuenta; dos resoluciones no liberan dos veces; fecha de pago del Boost en febrero |
| | `Features/CalculateFastStartBonusHandlerTests.cs` (4) | el endpoint del motor con la regla vigente: pedido inexistente falla, con un solo recluta no paga, con dos paga la mitad y retiene la otra, llamado dos veces no vuelve a pagar |
| `MLMConquerorGlobalEdition.Billing.Tests` | `Services/Recurring/DownstreamTriggersTests.cs` (2) | los dos disparadores de una renovación encolan un solo trabajo por miembro |

Cómo correrlas:

```powershell
dotnet test MLMConquerorGlobalEdition.Signups.Tests --filter "FullyQualifiedName~FastStart|FullyQualifiedName~SignupCommissionReversalTests"
dotnet test MLMConquerorGlobalEdition.AdminAPI.Tests --filter "FullyQualifiedName~BackfillFastStartTests"
dotnet test MLMConquerorGlobalEdition.CommissionEngine.Tests --filter "FullyQualifiedName~RebillHoldResolverTests|FullyQualifiedName~CalculateFastStartBonusHandlerTests"
dotnet test MLMConquerorGlobalEdition.Billing.Tests --filter "FullyQualifiedName~DownstreamTriggersTests"
```

Las pruebas marcadas `[SqlServerFact]` usan SQL Server (por defecto la base LOCAL, o la de la variable `MLM_TEST_SQLSERVER`) y se saltan si no está disponible (`MLMConquerorGlobalEdition.AdminAPI.Tests/Helpers/SqlServerPrueba.cs:18-29`).

### 9.2 Emulador `MLMConquerorGlobalEdition.EmulacionRecompra`

Herramienta interna (`MLMConquerorGlobalEdition.EmulacionRecompra/Program.cs`). Usa el código real (`RebillHolds.Hold`, `RebillHoldResolver`) y trabaja dentro de **una transacción que por defecto se deshace al final** (`Program.cs:63`, `:586-594`).

```powershell
dotnet run --project MLMConquerorGlobalEdition.EmulacionRecompra -- [opciones]
```

Qué hace siempre (`Program.cs:70-197`):

1. Elige patrocinadores reales con 2 o más inscritos Elite/Turbo activos y crea calificaciones FSB emuladas (1a mitad + retenciones), y lo mismo para Boost Gold.
2. Sortea para cada miembro si recompra a tiempo, tarde o nunca.
3. Recorre los días: inserta la recompra, llama al resolver como el disparador y, al cierre del día, como el barrido.
4. Verifica que lo "a tiempo" quedó `Pending` y lo "tarde/sin recompra" `Cancelled`; devuelve código 1 si algo no cuadra.

Opciones relevantes para el FSB (`Program.cs:26-44`, lectura en `:604-616`):

| Opción | Por defecto | Efecto |
|---|---|---|
| `--fsb N` | 300 | calificaciones FSB a emular |
| `--exito P` | 0.75 | probabilidad de recomprar |
| `--tarde P` | 0.10 | de los que recompran, cuántos llegan tarde |
| `--semilla N` | 42 | semilla del azar (repetible) |
| `--medir` | — | mide procesos reales, incluidas las lecturas del barrido del Builder y el barrido de retenciones |
| `--medir-fsb` / `--fsb-solo-despues` | — | mide el barrido FSB anterior (`FastStartBonusSweepJobAntes.cs`) y el actual, cada uno deshecho a un punto de guardado |
| `--sql-lentos` | — | imprime consultas de más de 200 ms |
| `--escala` | — | lee la base de escala (solo con la transacción que se deshace) |
| `--guardar` | — | **confirma** los cambios en la base local; prohibido con `--escala` (`Program.cs:54-58`). No usarlo para verificar. |

---

## 10. Member Bonus y Builder Bonus

El "Builder Bonus" es **otra cosa** que el FSB: se paga por cada alta (no por ventanas), no tiene mitades retenidas y sube por el árbol de inscripción con un modelo diferencial.

### 10.1 Qué es

Por cada **pedido de alta** con membresía VIP (2), Elite (3) o Turbo (4):

- **Member Bonus (categoría 1):** al patrocinador directo, una vez: VIP 20, Elite 40, Turbo 40 (valores LOCAL).
- **Builder Bonus (categorías 6 y 7):** sube por la línea de inscripción (patrocinador directo y luego ascendientes, del más cercano a la raíz), leída del **nodo vigente** del patrocinador (`CaminosVigentes`). Cada uno cobra el tramo de su **rango de por vida** (`LifeTimeRank`) **menos lo ya pagado debajo** en esa línea. Solo cobran los **Calificados**; quien no lo está se salta sin mover lo pagado, así su tramo sube al siguiente calificado (`MLMConquerorGlobalEdition.Repository/Services/Commissions/BonoDePatrocinio.cs:110-140`).
- "Calificado" = membresía actual activa y además: alta hace menos de 12 meses, o anualidad pagada, o marca `KeepQualified` (`MLMConquerorGlobalEdition.Repository/Services/Teams/QualificationService.cs`).
- Turbo usa solo las filas de Turbo (`LevelNo = 4`), no también las de Elite (`BonoDePatrocinio.cs:118`).

### 10.2 Una sola regla: `BonoDePatrocinio`

Desde `98bd329` la regla vive en `BonoDePatrocinio.cs` y la usan el alta, el barrido y la ruta manual del motor:

| Pieza | Dónde | Qué hace |
|---|---|---|
| `Tipos` | `BonoDePatrocinio.cs:54-55` | tipos activos con `IsSponsorBonus` |
| `Monto` | `BonoDePatrocinio.cs:58-79` | promo resuelta igual en las tres vías: con regla de producto (`ProductCommissionPromo` con el disparador de la categoría) paga `AmountPromo`, y con `AmountPromo` nulo o 0 el monto estándar (nunca 0); si no, el multiplicador de la promo corporativa (`SponsorBonusMultiplier` para la categoría 1, `BuilderBonusMultiplier` para 6 y 7) cuando es mayor que 1 |
| `Calcular` | `BonoDePatrocinio.cs:86-142` | Member Bonus = tipo de **categoría 1** del nivel (el de menor `Id`); Builder diferencial por categoría 6 y 7 |
| `Asiento` | `BonoDePatrocinio.cs:145-163` | ganancia `Pending`, `PaymentDate = ahora + PaymentDelayDays`, nota con pedido y promo |
| `PromosAsync` | `BonoDePatrocinio.cs:169-220` | la promo que cubre cada pedido **en la fecha del pedido de alta** (`Orders.OrderDate`); si varias, la de inicio más reciente que afecte al pedido |
| `RangosDePorVidaAsync` | `BonoDePatrocinio.cs:223-234` | rango de por vida (mayor `SortOrder` alcanzado) |
| `CalcularPedidoAsync` | `BonoDePatrocinio.cs:244-314` | calcula un pedido sin guardar; con `comprobarQueEsAlta` (motor) rechaza lo que no es el pedido de alta (`:263-264`); línea desde el nodo vigente (`:294-303`) |

Piezas auxiliares:

- `MLMConquerorGlobalEdition.Repository/Queries/PedidosDeAlta.cs:21-37`: el pedido de alta es el **primer pedido del miembro con productos de membresía** (por `OrderDate`, `CreationDate` e `Id`), la misma regla de `SignupMembershipLevel`. Las renovaciones quedan fuera aunque terminen en `Completed`.
- `MLMConquerorGlobalEdition.Repository/Queries/CaminosVigentes.cs:57-87`: `HierarchyPath` del nodo vigente (el más reciente por `CreationDate`, desempate por `Id`) de varios miembros a la vez.

### 10.3 Flujo

1. **En el alta:** `SignupActivationService.cs:114-116` → `MLMConquerorGlobalEdition.SignupAPI/Services/SponsorBonusService.cs:27-37` → `BonoDePatrocinio.CalcularPedidoAsync` (sin comprobar que es alta: la activación es, por definición, del pedido de alta).
2. **Barrido cada 10 minutos:** `MLMConquerorGlobalEdition.SignupAPI/Jobs/BuilderBonusSweepJob.cs:47-189` repasa **solo pedidos de alta** `Completed` de los últimos 7 días (`:63-67`, `SoloDeAlta`) y crea lo que falte en lote: candidatos con patrocinador (`:72-86`), caminos vigentes (`:99-109`), rangos y calificados de toda la línea (`:112-114`), promos ancladas en la fecha del pedido (`:117-118`), lo existente (`:124-136`) y `BonoDePatrocinio.Calcular` por pedido (`:157-166`). Un error en un pedido se registra y sigue (`:180-185`).
3. **Ruta manual del motor:** `MLMConquerorGlobalEdition.CommissionEngine/Features/CalculateSponsorBonus/CalculateSponsorBonusHandler.cs:57-59`, con `comprobarQueEsAlta: true`.
4. **Reverso:** `SignupCommissionReversal` (sección 1.5) revierte Member Bonus y Builder de todos los niveles, incluidos los tipos por rango 47-84 con `ReverseId = 0` (contra-asiento del mismo tipo). `SponsorBonusService.TryReverseAsync` (`SponsorBonusService.cs:43-50`) y `ReverseSponsorBonusHandler` delegan en esa lógica.

### 10.4 Parámetros (`CommissionTypes`, base LOCAL)

| Categoría | Tipos | Selección | Valores LOCAL |
|---|---|---|---|
| 1 Member Bonus | Id 1-3 | categoría 1, `IsSponsorBonus = 1`, `LevelNo` = nivel del pedido | 20 / 40 / 40; `PaymentDelayDays = 4`; `ReverseId` 29-31 |
| 6 Builder Bonus | Id 33-35 (`LifeTimeRank = 0`) y 47-65 (Elite, Silver a Black Royal) | `LevelNo` = nivel, mayor `LifeTimeRank <= rango de por vida` | 33 VIP 25; 34 Elite 60; 35 Turbo 120 **inactivo**; 47-65: 10, 20, 30 … 125 |
| 7 Builder Bonus Turbo | Id 36-38 y 66-84 (Turbo, Silver a Black Royal) | ídem | 36 y 37 **inactivos**; 38 Turbo-Turbo 60; 66-84: 10 … 125 |

Otros parámetros: `LookbackDays = 7` y niveles `[2, 3, 4]` (`BuilderBonusSweepJob.cs:27-28`, `BonoDePatrocinio.cs:51`). `IsActive` del tipo enciende/apaga cada fila.

### 10.5 API, jobs e idempotencia

| Método | Ruta | Controlador | Autorización |
|---|---|---|---|
| POST | `api/v1/signups/admin/jobs/builder-bonus-sweep` | `MLMConquerorGlobalEdition.SignupAPI/Controllers/AdminJobsController.cs:35-36` | `SuperAdmin,Admin` |
| POST | `api/v1/commissions/calculate/sponsor-bonus` | `MLMConquerorGlobalEdition.CommissionEngine/Controllers/CommissionsController.cs:166-167` | `SuperAdmin,Admin` |
| POST | `api/v1/commissions/reverse/sponsor-bonus` | `CommissionsController.cs:183-184` | `SuperAdmin,Admin` |

Job: `builder-bonus-sweep`, `*/10 * * * *` (zona America/New_York), cola `signups` (`SignupAPI/Program.cs:468-472`). Idempotencia: clave `pedido|tipo|beneficiario` en memoria (incluye lo cancelado) y el índice único `(SourceOrderId, CommissionTypeId)`; si ya existe la ganancia de un tramo, avanza el acumulado "pagado debajo" para que los de arriba calculen bien (`BonoDePatrocinio.cs:127-132`).

### 10.6 Dónde revisar y riesgos

| Síntoma / riesgo | Dónde mirar / estado |
|---|---|
| Un upline no cobró el Builder | ¿Calificado? (`QualificationService`); ¿su rango de por vida (`MemberRankHistories` + `RankDefinitions.SortOrder`) da un tramo mayor que lo pagado debajo?; ¿tipo activo?; ¿el pedido es el de alta (`PedidosDeAlta`)?; ¿está en la línea del **nodo vigente**? |
| Monto con promo distinto entre alta y barrido | **CORREGIDO (29-nov-2026, commit 98bd329)**: las tres vías resuelven la promo con `BonoDePatrocinio.Monto` y `PromosAsync`, ancladas en la fecha del pedido de alta. |
| **Riesgo B1:** el barrido no distinguía pedidos de alta de pedidos de renovación. | **CORREGIDO (29-nov-2026, commit 98bd329)**: el barrido y la ruta manual solo pagan el pedido de alta (`PedidosDeAlta.SoloDeAlta`, `BuilderBonusSweepJob.cs:63-65`; `BonoDePatrocinio.cs:263-264`). |
| **Riesgo B2:** el barrido armaba un diccionario por `MemberId` de `GenealogyTree` sin elegir el nodo vigente; con dos nodos vivos fallaba entero. | **CORREGIDO (29-nov-2026, commit 98bd329)**: `CaminosVigentes.DeAsync` toma un camino por miembro, el del nodo vigente (`BuilderBonusSweepJob.cs:99-109`). |
| **Riesgo B3:** el endpoint `calculate/sponsor-bonus` elegía el tipo con `FirstOrDefault(IsSponsorBonus && LevelNo == nivel)` y podía pagar un Builder como Member Bonus. | **CORREGIDO (29-nov-2026, commit 98bd329)**: usa `BonoDePatrocinio`, que elige el Member Bonus por categoría 1 (`BonoDePatrocinio.cs:99-102`). |
| **Riesgo B4:** no había reverso de los Builder por rango (47-84, `ReverseId = 0`). | **CORREGIDO (29-nov-2026, commit 23ce3cb)**: `SignupCommissionReversal` los revierte con contra-asiento del mismo tipo. |
| **Riesgo B5:** `builder-bonus-sweep` con `JobLoadException` en el Hangfire local (mismo caso que `fsb-sweep`, R8). | **Abierto**: mismo patrón de arreglo que el Rank Engine ([rank-engine.md](rank-engine.md)) y limpieza de los registros envenenados tras desplegar. |

### 10.7 Dónde modificar y pruebas

| Quiero cambiar | Archivo / tabla |
|---|---|
| Montos por nivel o rango | `CommissionTypes.Amount` de las categorías 1, 6 y 7 |
| Encender/apagar un tramo | `CommissionTypes.IsActive` |
| Regla de calificado | `QualificationService.cs` (la comparten alta, barrido y reportes) |
| Diferencial, recorrido o promociones | `BonoDePatrocinio.cs` (una sola copia para alta, barrido y motor) |
| Qué pedido es el de alta | `PedidosDeAlta.cs` |
| Ventana del barrido | `BuilderBonusSweepJob.cs:27` |

Pruebas: `MLMConquerorGlobalEdition.Signups.Tests/Services/BonoDePatrocinioReglaUnicaTests.cs` (6: promo de producto con `AmountPromo` nulo paga el estándar, el multiplicador corporativo también aplica en el alta, promo anclada en la fecha del pedido, el barrido usa la promo de producto igual que el alta, una renovación no paga, línea del nodo vigente), `Services/SponsorBonusServiceTests.cs` (16), `Services/BuilderBonusSoloCalificadosTests.cs` (5: diferencial con todos calificados, no calificado sube su parte, el que inscribe no calificado, el barrido aplica la misma regla, alta Turbo paga solo filas de Turbo); `MLMConquerorGlobalEdition.CommissionEngine.Tests/Features/SponsorBonusReglaUnicaTests.cs` (5: con un Builder del mismo nivel paga el Member Bonus de categoría 1, promo anclada en la fecha del pedido, `AmountPromo` y su caso nulo, renovación no paga) y `CalculateSponsorBonusHandlerTests.cs`.

```powershell
dotnet test MLMConquerorGlobalEdition.Signups.Tests --filter "FullyQualifiedName~BonoDePatrocinio|FullyQualifiedName~SponsorBonusServiceTests|FullyQualifiedName~BuilderBonusSoloCalificadosTests"
dotnet test MLMConquerorGlobalEdition.CommissionEngine.Tests --filter "FullyQualifiedName~SponsorBonus"
```

El emulador con `--medir` mide las lecturas del barrido del Builder sin escribir (`EmulacionRecompra/Program.cs:299-319`).
