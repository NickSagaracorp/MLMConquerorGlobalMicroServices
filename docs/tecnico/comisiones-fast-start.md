# Fast Start Bonus y Builder Bonus

**Alcance:** cálculo, pago, retención de la segunda mitad y barridos del Fast Start Bonus (FSB, categoría 2); y, en sección aparte, el Member Bonus y el Builder Bonus (categorías 1, 6 y 7), que el barrido `BuilderBonusSweepJob` completa. Lo común a todas las comisiones (tabla `CommissionTypes`, ciclo de vida de `CommissionEarnings`, pagos y payout) está en [comisiones-general.md](comisiones-general.md).

**Última revisión:** 29-nov-2026 (horarios y fechas en hora de Nueva York)

Las rutas de código son relativas a la raíz del repositorio y llevan la línea (`archivo.cs:línea`). Los valores de parámetros se leyeron con `SELECT` de la base LOCAL `MLMConquerorGlobalEditionDb` el 29-nov-2026; en otros entornos pueden ser distintos.

---

## 1. Qué es y cómo funciona

### 1.1 Fast Start Bonus en lenguaje claro

- Cada ambassador tiene, desde su alta, un **contador** con tres ventanas de tiempo (más una variante "extendida" de la primera).
- Si dentro de una ventana abierta inscribe **dos miembros Elite o Turbo** (nivel de membresía 3 o 4) con la membresía activa, gana el FSB de esa ventana: hoy **150 por ventana**.
- Se paga **la mitad (75) al calificar**. La otra mitad (75) queda **retenida** y se reparte en partes iguales entre los dos miembros que generaron el bono (37,50 cada uno). Cada parte espera **la recompra de su miembro** (renovación del mes siguiente) con 14 días de gracia. Si ese miembro recompra a tiempo, su parte se libera; si recompra tarde o no recompra, su parte se pierde (las demás no se ven afectadas).
- Al ganar la ventana 1 se abre la ventana 2 desde ese momento (7 días); al ganar la 2 se abre la 3 (7 días). Cada ventana se gana **una sola vez en la vida** del ambassador.

### 1.2 Ventanas del contador

El contador se crea en el alta del ambassador (`MLMConquerorGlobalEdition.SignupAPI/Features/Signups/Commands/SignupAmbassador/SignupAmbassadorHandler.cs:251-267`), anclado en el momento del alta (`now`):

| Ventana | Columnas en `CommissionCountDowns` | Valor inicial | Se mueve cuando |
|---|---|---|---|
| 1 normal | `FastStartBonus1Start` / `FastStartBonus1End` | alta → alta + 7 días | nunca (salvo reinicio por promo) |
| 1 extendida | `FastStartBonus1ExtendedStart` / `FastStartBonus1ExtendedEnd` | alta → alta + 14 días | nunca (salvo reinicio por promo) |
| 2 | `FastStartBonus2Start` / `FastStartBonus2End` | alta + 7 → alta + 14 | al ganar la ventana 1: [ahora, ahora + 7] |
| 3 | `FastStartBonus3Start` / `FastStartBonus3End` | alta + 14 → alta + 21 | al ganar la ventana 2: [ahora, ahora + 7] |

Observaciones verificadas en el código:

- La ventana 1 normal y la extendida son, para el motor, **la misma ventana** (ambas se evalúan con `TriggerOrder = 1`). Como la extendida siempre se crea con 14 días, en la práctica **la ventana 1 dura 14 días** para el cálculo (`MLMConquerorGlobalEdition.SignupAPI/Services/FastStartBonusService.cs:78-84`, `MLMConquerorGlobalEdition.SignupAPI/Jobs/FastStartBonusSweepJob.cs:203-209`).
- La pantalla sí distingue: si la ventana 1 se ganó en la parte extendida (días 7 a 14), marca las ventanas 2 y 3 como "descalificadas" y las oculta (`MLMConquerorGlobalEdition.Repository/Services/Commissions/CommissionsService.cs:411-412`, `:433-434`). **El motor no aplica esa descalificación**: al ganar la ventana 1 (normal o extendida) abre la 2 igual (`FastStartBonusService.cs:178-184`). Ver riesgos en la sección 7.

### 1.3 Flujo paso a paso

Hay dos caminos que pagan el FSB con la misma regla; el segundo es la red de seguridad del primero.

**A. En tiempo real, al activarse el alta** (`MLMConquerorGlobalEdition.SignupAPI/Services/SignupActivationService.cs:100-102` → `FastStartBonusService.ComputeAsync`):

1. Sin patrocinador, no hace nada (`FastStartBonusService.cs:27`).
2. Toma el nivel de membresía más alto del pedido; si no es 3 (Elite) o 4 (Turbo), sale (`:30-32`; regla del nivel en `MLMConquerorGlobalEdition.Repository/Queries/OrderMembershipLevelQueries.cs:37-48`).
3. Busca el contador del patrocinador por su `UserId` (Guid), no por `MemberId` (`:35-46`).
4. Si la ventana 3 no tiene fechas, las deriva del FSB2 ya ganado (`:50-72`).
5. Recorre las ventanas en orden (1, 1 extendida, 2, 3) y elige la primera **abierta ahora** cuyo tipo de comisión esté activo y **no se haya ganado antes** (cualquier ganancia no cancelada de ese tipo para ese patrocinador) (`:78-115`).
6. Busca otro inscrito directo del patrocinador, Elite/Turbo con suscripción `Active`, inscrito dentro de esa ventana (excluido el alta actual). Si no hay ninguno, sale: el alta actual sería el primero (`:119-134`).
7. Crea la primera mitad en `Pending` con `PaymentDate = ahora + PaymentDelayDays` y las dos partes retenidas en `OnHold` (`:150-175`).
8. Adelanta la ventana siguiente desde ahora (`:178-191`).

**B. Barrido cada 5 minutos** (`MLMConquerorGlobalEdition.SignupAPI/Jobs/FastStartBonusSweepJob.cs`): paga a quien ya califica y no cobró (por ejemplo si el alta falló a mitad o el segundo miembro se activó por otro camino).

1. Lee los tipos FSB activos (`IsActive && IsPaidOnSignup && !IsSponsorBonus && TriggerOrder 1..3`) (`:56-68`).
2. Repara fechas de la ventana 3 que faltan (`:70`, `:154-187`).
3. En tres lecturas por conjuntos: contadores con alguna ventana abierta (`:73-91`), lo ya ganado (`:97-105`) y los reclutas Elite/Turbo activos inscritos en alguna ventana (`:109-122`).
4. Por patrocinador con 2 o más reclutas, evalúa las ventanas; para la primera abierta y no ganada con 2 reclutas dentro, paga la mitad, retiene la otra y abre la siguiente **en la misma pasada** (`:194-294`). El `SourceOrderId` es el último pedido completado del segundo recluta, o `SWEEP-{patrocinador}-W{n}-{fecha}` si no hay (`:232-238`).
5. Un error en un patrocinador se registra y se limpia el contexto; los demás siguen (`:140-144`).

```mermaid
flowchart TD
    A[Alta Elite/Turbo activada] --> B[FastStartBonusService.ComputeAsync]
    S[FastStartBonusSweepJob cada 5 min] --> C
    B --> C{Ventana abierta<br/>y no ganada?}
    C -- no --> X[No paga]
    C -- sí --> D{2 reclutas Elite/Turbo<br/>activos en la ventana?}
    D -- no --> X
    D -- sí --> E[1a mitad Pending<br/>Amount/2]
    D -- sí --> F[2a mitad: 1 parte OnHold<br/>por recluta con RebillDeadline]
    E --> G[Abrir ventana siguiente<br/>ahora → ahora+7]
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
| Barrido | `MLMConquerorGlobalEdition.Billing/Jobs/RebillHoldSweepJob.cs:28-34`, registrado en `MLMConquerorGlobalEdition.Billing/Program.cs:372-376` | cada hora, minuto 15 (cron en hora de Nueva York) |

El barrido cubre las recompras que no pasaron por el disparador (por ejemplo, la renovación por `RecurringBillingSweepJob` o un pago manual) y es el único que **vence** retenciones de quien nunca recompró.

**Estados** (`MLMConquerorGlobalEdition.Domain/Enums/CommissionEarningStatus.cs:3-15`): `Pending = 1`, `Paid = 2`, `Cancelled = 3`, `OnHold = 4`. El payout solo toma `Pending` con `PaymentDate` vencida (por ejemplo `MLMConquerorGlobalEdition.Billing/Services/Payout/Batch/PayoutBatchExportService.cs:60`), así que lo `OnHold` nunca se paga.

```mermaid
stateDiagram-v2
    [*] --> OnHold: RebillHolds.Hold
    OnHold --> Pending: recompra entre EarnedDate y RebillDeadline
    OnHold --> Cancelled: RebillDeadline vencida sin recompra
    Pending --> Paid: payout
```

---

## 2. Partes y relación de proyectos

| Proyecto | Pieza | Papel |
|---|---|---|
| `MLMConquerorGlobalEdition.SignupAPI` | `Services/FastStartBonusService.cs` | FSB en tiempo real al activar un alta |
| | `Services/SignupActivationService.cs:96-102` | llama al Sponsor/Builder y al FSB al activar el alta |
| | `Features/Signups/Commands/SignupAmbassador/SignupAmbassadorHandler.cs:251-267` | crea el contador de ventanas |
| | `Jobs/FastStartBonusSweepJob.cs` | barrido FSB cada 5 min |
| | `Jobs/BuilderBonusSweepJob.cs`, `Services/SponsorBonusService.cs` | Member y Builder Bonus (sección 10) |
| `MLMConquerorGlobalEdition.Repository` | `Services/Commissions/RebillHolds.cs`, `RebillHoldResolver.cs` | retener, liberar y vencer segundas mitades |
| | `Services/Commissions/CommissionsService.cs` | pantallas (lista y resumen de ventanas) para BizCenter y admin |
| | `Queries/OrderMembershipLevelQueries.cs` | nivel de membresía de un pedido (el más alto) |
| `MLMConquerorGlobalEdition.Billing` | `RecurringChargeWorker`, `DownstreamTriggers`, `CommissionTriggerDispatcher`, `Jobs/RebillHoldSweepJob.cs` | disparador de la recompra y barrido de retenciones |
| `MLMConquerorGlobalEdition.CommissionEngine` | `Features/CalculateFastStartBonus/` | cálculo manual antiguo por endpoint (ver 7, riesgo R1) |
| `MLMConquerorGlobalEdition.AdminAPI` | `AdminMemberCommissionsController`, `AdminCommissionsController`, `CorporatePromosController` | pantallas admin, rellenos manuales y reinicio de ventanas por promo |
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
| POST | `api/v1/admin/members/{memberId}/commissions/fast-start-bonus/backfill?force&window` | `AdminMemberCommissionsController.cs:229-441` | `SuperAdmin,Admin` | paga a mano el FSB de una ventana (mitad + retenciones) y adelanta la siguiente |
| POST | `api/v1/admin/commissions/fsb-countdown/backfill` | `MLMConquerorGlobalEdition.AdminAPI/Controllers/AdminCommissionsController.cs:128` | `SuperAdmin,Admin` | crea contadores a ambassadors que no tienen, anclados en su `EnrollDate` (`Features/Commissions/BackfillFsbCountdowns/BackfillFsbCountdownsHandler.cs:58-76`) |
| POST | `api/v1/admin/corporate-promos/{id}/reset-fsb-countdowns` | `MLMConquerorGlobalEdition.AdminAPI/Controllers/CorporatePromosController.cs:152` | `SuperAdmin,Admin` | reinicia ventanas por promo, una sola vez por promo (detalle en 6.3) |
| POST | `api/v1/commissions/calculate/fast-start-bonus` | `MLMConquerorGlobalEdition.CommissionEngine/Controllers/CommissionsController.cs:84-95` | `SuperAdmin,Admin` | cálculo antiguo; **no** sigue la regla actual (riesgo R1) |

Pantallas: BizCenter `/commissions/fast-start` (`MLMConquerorGlobalEdition.BizCenterWeb/Components/Pages/FastStartBonus.razor`, igual en `BizCenterApp`) y admin, pestaña de comisiones del perfil del miembro (`MLMConquerorGlobalEdition.AdminWeb/Components/Pages/AdminMemberProfile.razor:341-343`, con `ApiBaseUrl` del admin). Ambas usan `FastStartBonusReport.razor`.

---

## 4. Tablas

| Tabla | Lee / escribe | Columnas clave |
|---|---|---|
| `CommissionTypes` | lee | `Id` 4, 5, 6; `CommissionCategoryId = 2`; `IsActive`; `IsPaidOnSignup = 1`; `IsSponsorBonus = 0`; `TriggerOrder` = número de ventana (1, 2, 3); `Amount` (monto total de la ventana); `PaymentDelayDays` |
| `CommissionCountDowns` (entidad `MemberCommissionCountDown`) | lee y escribe | `MemberId` = **`UserId` (Guid) del ambassador**, no su `MemberId`; las 8 columnas de fechas de la tabla 1.2 |
| `CommissionCountDownHistories` | escribe (reinicio por promo) | foto de las fechas antes de reiniciar; `Reason = promo:{id}` |
| `CommissionEarnings` | lee y escribe | `BeneficiaryMemberId` (patrocinador), `SourceMemberId` (2.º recluta en la 1a mitad; el recluta que debe recomprar en cada parte retenida), `SourceOrderId` (solo en la 1a mitad), `CommissionTypeId`, `Amount`, `Status`, `EarnedDate`, `PaymentDate`, `PeriodDate`, `RebillDeadline` (solo en `OnHold`), `Notes` (nombres de los dos reclutas o la nota `rebill-50pct`) |
| `MemberProfiles` | lee | `MemberId`, `UserId`, `SponsorMemberId`, `EnrollDate`, nombres |
| `MembershipSubscriptions` | lee | `MemberId`, `SubscriptionStatus = Active`, `MembershipLevelId` 3 o 4 |
| `Orders`, `OrderDetails`, `Products` | lee | nivel de membresía del pedido; `Orders.MembershipSubscriptionId`, `OrderDate`, `Status` para detectar la recompra |
| `CommissionTriggerQueues` | escribe (Billing) y marca | `BatchId`, `MemberId`, `OrderId`, `TriggerType`, `IsProcessed`, `ProcessedAt`, `ErrorMessage` |

Índices relevantes (`MLMConquerorGlobalEdition.Repository/Configurations/CommissionEarningConfiguration.cs`):

- Único `(SourceOrderId, CommissionTypeId)` filtrado a `SourceOrderId IS NOT NULL` (`:20-21`): por eso las partes retenidas van sin `SourceOrderId`.
- `RebillDeadline` filtrado a `Status = 4 AND IsDeleted = 0` (`:30-33`) para el barrido de retenciones.

---

## 5. Procesos recurrentes

| Job | Servicio | Horario (cron, zona America/New_York) | Registro | Cola | Concurrencia | Idempotencia |
|---|---|---|---|---|---|---|
| `FastStartBonusSweepJob` (`fsb-sweep`) | SignupAPI | `*/5 * * * *` | `MLMConquerorGlobalEdition.SignupAPI/Program.cs:452-456` | `signups` | `DisableConcurrentExecution(600)` (`FastStartBonusSweepJob.cs:25`) | no paga una ventana con ganancia no cancelada de ese tipo para ese patrocinador (`:97-105`, `:220`) |
| `RebillHoldSweepJob` (`rebill-hold-sweep`) | Billing | `15 * * * *` | `MLMConquerorGlobalEdition.Billing/Program.cs:372-376` | `billing` | `DisableConcurrentExecution(600)` (`RebillHoldSweepJob.cs:27`) | solo toca filas `OnHold` |
| `ICommissionTriggerDispatcher.DispatchAsync` | Billing | bajo demanda (lo encola `DownstreamTriggers`) | implementación en `MLMConquerorGlobalEdition.Billing/Program.cs:112` | `billing` | — | solo toca filas `OnHold` del miembro; la fila de la cola queda `IsProcessed = 1` |
| `BuilderBonusSweepJob` | SignupAPI | `*/10 * * * *` | `MLMConquerorGlobalEdition.SignupAPI/Program.cs:464-468` | `signups` | `DisableConcurrentExecution(600)` | ver 10.4 |

Notas:

- Los crons se interpretan en **hora de Nueva York** (`TimeZone = HoraNuevaYork.Zona`, antes `TimeZoneInfo.Utc`); las fechas de negocio que escribe el código salen de `IDateTimeProvider.Now`, que es hora de Nueva York sin depender de la zona del servidor (`MLMConquerorGlobalEdition.SharedKernel/HoraNuevaYork.cs`).
- El FSB **no usa `CommissionPeriodRuns`**: no es un bono por periodo. Su idempotencia es "una ventana por ambassador para siempre" más el índice único por pedido.
- El barrido de FSB sí escribe en el contador (adelanta ventanas y repara la ventana 3).
- `fsb-sweep` y `builder-bonus-sweep` fijan `QueueName = "signups"`; `rebill-hold-sweep` no fija cola (riesgo R7).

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
| `IsActive` | **único interruptor**: un tipo inactivo no se paga ni en el alta ni en el barrido (filtro en `FastStartBonusService.cs:96-99` y `FastStartBonusSweepJob.cs:58-59`). Apagar el tipo 5 apaga solo la ventana 2. |
| `IsPaidOnSignup = 1` y `IsSponsorBonus = 0` | identifican un tipo como FSB. Cambiarlos lo saca del FSB. |
| `TriggerOrder` | número de ventana (1, 2, 3). Si dos tipos activos tienen el mismo `TriggerOrder`, el barrido toma el primero que devuelva la base (`FastStartBonusSweepJob.cs:62`) y el alta el primero de `FirstOrDefault` sin orden (`FastStartBonusService.cs:94-99`): no debe haber duplicados. |
| `Amount` | monto **total** de la ventana; se paga `Amount / 2` y se retiene el resto (`FastStartBonusService.cs:150`, `:173`). `Percentage` no se usa en el camino actual. `AmountPromo` tampoco: el FSB usa `ActiveAmount`, que siempre es `Amount` (`MLMConquerorGlobalEdition.Domain/Entities/Commission/CommissionType.cs:36`). |
| `PaymentDelayDays` | `PaymentDate` de la 1a mitad = `EarnedDate + días`; al liberar una parte retenida, `fecha de recompra + días` (`RebillHoldResolver.cs:80-83`). |
| `LevelNo` | **no** lo usan `FastStartBonusService` ni el barrido. Solo el cálculo antiguo del motor (riesgo R1). |
| `ReverseId` | 0 en los tipos FSB: no hay reverso automático del FSB al cancelar una membresía (solo existe para Member/Builder, `SponsorBonusService.cs:159-231`). |

### 6.2 Reglas que viven en código (constantes)

| Regla | Valor | Dónde |
|---|---|---|
| Niveles de membresía que cuentan como recluta | 3 (Elite) y 4 (Turbo) | `FastStartBonusService.cs:13`, `FastStartBonusSweepJob.cs:28`, `AdminMemberCommissionsController.cs:345` |
| Reclutas necesarios por ventana | 2 | `FastStartBonusSweepJob.cs:129`, `:222-223`; en el alta, "otro más el actual" (`FastStartBonusService.cs:119-134`) |
| Duración de ventanas | 7 / 14 (extendida) / 7 / 7 días | `SignupAmbassadorHandler.cs:257-264`; adelantos a 7 días en `FastStartBonusService.cs:180-188` y `FastStartBonusSweepJob.cs:270-279` |
| Reparto | 50 % al calificar, 50 % retenido repartido entre los 2 reclutas | `FastStartBonusService.cs:150-175` |
| Gracia de la recompra | 14 días después de cumplirse 1 mes del alta del recluta | `RebillHolds.cs:15`, `:21-22` |
| Recompra válida | pedido `Completed` con `MembershipSubscriptionId`, entre la retención y la fecha límite | `RebillHoldResolver.cs:52-59`, `:73-75` |
| Recluta "activo" | suscripción con `SubscriptionStatus = Active` hoy (no a la fecha del alta) | `FastStartBonusService.cs:125-127`, `FastStartBonusSweepJob.cs:109-110` |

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
| Un patrocinador con 2 Elite/Turbo no cobró | 1) `CommissionCountDowns` con `MemberId = UserId` del patrocinador (si no hay fila, no cobra nunca: usar el backfill de contadores). 2) ¿La ventana estaba abierta en la fecha de alta de **ambos** reclutas? (`FastStartBonusSweepJob.cs:114-117`, `:222`). 3) ¿Los dos tienen suscripción `Active` y nivel 3/4 **hoy**? 4) ¿Ya hay una ganancia no cancelada de ese tipo para él? 5) ¿El tipo está `IsActive`? 6) Log `FSB sweep: error processing sponsor` del SignupAPI. |
| Cobró dos veces la misma ventana | Buscar ganancias del tipo con `Status <> 3`; revisar si alguien usó el backfill con `force=true` (cancela la 1a mitad anterior pero **no** sus partes `OnHold`, riesgo R3) o el endpoint del motor (R1). |
| La segunda mitad no se liberó aunque el recluta recompró | 1) Fila `OnHold` con `SourceMemberId` = recluta y `RebillDeadline`. 2) ¿La renovación es `Orders.Status = Completed`, con `MembershipSubscriptionId` y `OrderDate` entre `EarnedDate` de la retención y `RebillDeadline`? 3) `CommissionTriggerQueues` del lote (`IsProcessed`, `ErrorMessage`). 4) Hangfire del Billing, cola `billing`, job `rebill-hold-sweep` y trabajos `ICommissionTriggerDispatcher`. 5) Log `RebillHoldSweepJob: ... liberadas`. |
| Una parte se perdió y el recluta sí pagó | Comparar `OrderDate` de la renovación con `RebillDeadline` (alta + 1 mes + 14 días, hasta 23:59:59). Si fue después, la regla la da por perdida. |
| Ventana 3 sin fechas (`0001-01-01`) | La reparan el alta y el barrido a partir del FSB2 ganado (`FastStartBonusSweepJob.cs:154-187`). Si persiste, no hay FSB2 no cancelado. |
| La pantalla dice "descalificado" pero el motor pagó la ventana 2 | Diferencia conocida pantalla/motor (R2). |
| El reloj de la ventana parece desfasado horas | CORREGIDO (R4): antes el backfill manual por miembro usaba `DateTime.UtcNow` y el resto `Now` del servidor. Ahora el backfill usa `HoraNuevaYork.Ahora` (`AdminMemberCommissionsController.cs:236`) y todo lo demás `IDateTimeProvider.Now`, también hora de Nueva York. Si aparece un desfase, buscar filas escritas antes del cambio. |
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
```

### Riesgos encontrados

| Id | Riesgo | Evidencia |
|---|---|---|
| R1 | El endpoint `POST api/v1/commissions/calculate/fast-start-bonus` usa otra regla: paga el **monto completo** sin retener, sin exigir 2 reclutas, decide por `ProductCommissions.TriggerFastStartBonus` y recorre niveles por `LevelNo`. Nadie lo llama automáticamente, pero un admin puede generar pagos que no siguen el plan. | `MLMConquerorGlobalEdition.CommissionEngine/Features/CalculateFastStartBonus/CalculateFastStartBonusHandler.cs:38-43`, `:57-61`, `:149-153` |
| R2 | La pantalla oculta las ventanas 2 y 3 si la 1 se ganó en la parte extendida; el motor las sigue pagando. Falta decidir cuál es la regla. | `CommissionsService.cs:411-434` frente a `FastStartBonusService.cs:178-184` |
| R3 | Backfill manual con `force=true`: cancela la 1a mitad existente pero deja vivas sus partes `OnHold` y crea otras: puede duplicar la segunda mitad. | `AdminMemberCommissionsController.cs:336-342`, `:405-409` |
| R4 | CORREGIDO. Antes el backfill manual usaba `DateTime.UtcNow` en vez de la hora del servidor; ahora usa `HoraNuevaYork.Ahora`, la misma hora de Nueva York que el resto del sistema. | `AdminMemberCommissionsController.cs:236` |
| R5 | Recluta "activo" se mide **hoy**, no a la fecha de calificación: si un recluta cancela antes de que corra el barrido, deja de contar. | `FastStartBonusSweepJob.cs:109-118` |
| R6 | No hay reverso del FSB si la membresía del recluta se cancela o se devuelve (`ReverseId = 0`, solo Member/Builder tienen `TryReverseAsync`). La segunda mitad sí se pierde sola si no recompra. | `SponsorBonusService.cs:159-231`; tipos 4-6 con `ReverseId = 0` |
| R7 | `rebill-hold-sweep` se registra **sin `QueueName`** y depende del atributo `[Queue("billing")]` de la clase; el servidor del Billing no escucha la cola `default`. El propio código del SignupAPI dice que ese patrón dejó trabajos parados en `default`. Verificar en el panel de Hangfire del Billing que el barrido corre cada hora. | `MLMConquerorGlobalEdition.Billing/Program.cs:176-186`, `:372-376`; comentario en `MLMConquerorGlobalEdition.SignupAPI/Program.cs:458-463` |

---

## 8. Dónde modificar

| Quiero cambiar | Archivo / tabla | Pruebas a correr |
|---|---|---|
| Monto de una ventana | `CommissionTypes.Amount` (Id 4, 5, 6) | ninguna de código; verificar con el emulador (`--fsb`) |
| Encender/apagar el FSB o una ventana | `CommissionTypes.IsActive` | — |
| Días hasta el pago | `CommissionTypes.PaymentDelayDays` | `RebillHoldResolverTests` |
| Duración de las ventanas iniciales | `SignupAmbassadorHandler.cs:251-267` **y** `BackfillFsbCountdownsHandler.cs:58-70` **y** `ResetFsbCountdownsHandler.cs:124-131` (tres sitios) | `Signups.Tests` (alta), `AdminAPI.Tests` (`CorporatePromosHandlerTests`) |
| Duración de la ventana 2/3 al adelantarse | `FastStartBonusService.cs:178-191`, `FastStartBonusSweepJob.cs:266-284`, `AdminMemberCommissionsController.cs:412-425`, y la pantalla `CommissionsService.cs:418-430` | `FastStartBonusSweepJobTests`, `FastStartBonusServiceTests` |
| Niveles que cuentan como recluta (3, 4) | `FastStartBonusService.cs:13`, `FastStartBonusSweepJob.cs:28`, `AdminMemberCommissionsController.cs:345`; la pantalla filtra por nombre de nivel "Elite"/"Turbo" (`CommissionsService.cs:352`) | `FastStartBonusSweepJobTests`, `FastStartBonusServiceTests` |
| Número de reclutas | `FastStartBonusSweepJob.cs:129`, `:222-223`; `FastStartBonusService.cs:119-134` | ídem |
| Porcentaje que se paga ya / se retiene | `FastStartBonusService.cs:150-175`, `FastStartBonusSweepJob.cs:225-261`, `AdminMemberCommissionsController.cs:375-409` | ídem + `RebillHoldResolverTests` |
| Días de gracia o qué cuenta como recompra | `RebillHolds.cs:15-22`, `RebillHoldResolver.cs:50-75` (afecta también al Boost) | `RebillHoldResolverTests`, `CalculateBoostBonusHandlerTests`, emulador por defecto |
| Disparador de la recompra | `RecurringChargeWorker.cs:27`, `:295-306`; `DownstreamTriggers.cs:109-146`; `CommissionTriggerDispatcher.cs` | `DownstreamTriggersTests` |
| Frecuencia de barridos | `SignupAPI/Program.cs:452-456`, `Billing/Program.cs:372-376` (zona `HoraNuevaYork.Zona`) | — |
| Lo que muestra la pantalla | `CommissionsService.cs:335-491`, `FastStartBonusReport.razor`, textos en `SharedComponents/Resources/SharedResources*.resx` (9 idiomas) | `BizCenter.Tests` |

---

## 9. Pruebas y verificación

### 9.1 Pruebas existentes

| Proyecto | Archivo | Qué cubre |
|---|---|---|
| `MLMConquerorGlobalEdition.Signups.Tests` | `Jobs/FastStartBonusSweepJobTests.cs` (6) | paga la mitad, retiene y abre la ventana 2; segunda corrida no repite; recluta con dos suscripciones cuenta una vez; VIP o fuera de ventana no cuentan; deriva la ventana 3; sin ventana abierta no paga |
| | `Services/FastStartBonusServiceTests.cs` (3) | nivel del pedido con Lifestyle + Elite en cualquier orden; Lifestyle solo no paga |
| `MLMConquerorGlobalEdition.CommissionEngine.Tests` | `Features/RebillHoldResolverTests.cs` (7) | reparto exacto; libera solo la parte del miembro; vence sin recompra; recompra tardía no libera; el pedido del alta o sin membresía no cuenta; dos resoluciones no liberan dos veces; fecha de pago del Boost en febrero |
| | `Features/CalculateFastStartBonusHandlerTests.cs` (4) | solo el cálculo antiguo del endpoint (R1) |
| `MLMConquerorGlobalEdition.Billing.Tests` | `Services/Recurring/DownstreamTriggersTests.cs` (2) | los dos disparadores de una renovación encolan un solo trabajo por miembro |

Cómo correrlas:

```powershell
dotnet test MLMConquerorGlobalEdition.Signups.Tests --filter "FullyQualifiedName~FastStartBonus"
dotnet test MLMConquerorGlobalEdition.CommissionEngine.Tests --filter "FullyQualifiedName~RebillHoldResolverTests|FullyQualifiedName~CalculateFastStartBonusHandlerTests"
dotnet test MLMConquerorGlobalEdition.Billing.Tests --filter "FullyQualifiedName~DownstreamTriggersTests"
```

Las pruebas marcadas `[SqlServerFact]` usan SQL Server (por defecto la base LOCAL, o la de la variable `MLM_TEST_SQLSERVER`) y se saltan si no está disponible (`MLMConquerorGlobalEdition.AdminAPI.Tests/Helpers/SqlServerPrueba.cs:18-29`). Las de esta sección son en memoria.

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

Por cada pedido de alta con membresía VIP (2), Elite (3) o Turbo (4):

- **Member Bonus (categoría 1):** al patrocinador directo, una vez: VIP 20, Elite 40, Turbo 40 (valores LOCAL).
- **Builder Bonus (categorías 6 y 7):** sube por la línea de inscripción (patrocinador directo y luego ascendientes, del más cercano a la raíz). Cada uno cobra el tramo de su **rango de por vida** (`LifeTimeRank`) **menos lo ya pagado debajo** en esa línea. Solo cobran los **Calificados**; quien no lo está se salta sin mover lo pagado, así su tramo sube al siguiente calificado (`SponsorBonusService.cs:106-116`).
- "Calificado" = membresía actual activa y además: alta hace menos de 12 meses, o anualidad pagada, o marca `KeepQualified` (`MLMConquerorGlobalEdition.Repository/Services/Teams/QualificationService.cs:8-18`, `:47-73`).
- Turbo usa solo las filas de Turbo (`LevelNo = 4`), no también las de Elite (`SponsorBonusService.cs:54-55`).

### 10.2 Flujo

1. **En el alta:** `SignupActivationService.cs:96-98` → `SponsorBonusService.ComputeAsync` (`SponsorBonusService.cs:22-157`): nivel del pedido (`:33-35`), regla de promo por producto (`:40`, `:243-262`), Member Bonus (`:76-90`), cadena y diferencial (`:97-156`).
2. **Barrido cada 10 minutos:** `BuilderBonusSweepJob.cs:47-246` repasa pedidos `Completed` de los últimos 7 días y crea lo que falte con la misma regla, en lote: niveles (`:85-88`), candidatos (`:93-109`), cadenas por `HierarchyPath` (`:123-146`), rangos de por vida (`:150-157`), calificados (`:162`), lo existente (`:168-181`) y `ProcessOrder` (`:248-375`).
3. **Reverso:** al cancelar la membresía dentro de su plazo, `SponsorBonusService.TryReverseAsync` cancela lo `Pending` y crea un negativo con el tipo `ReverseId` para lo ya `Paid` (`SponsorBonusService.cs:159-231`; llamado desde `CancelMembershipHandler.cs:112` y `ProcessScheduledCancellationsJob.cs:171`).

### 10.3 Parámetros (`CommissionTypes`, base LOCAL)

| Categoría | Tipos | Selección | Valores LOCAL |
|---|---|---|---|
| 1 Member Bonus | Id 1-3 | `IsSponsorBonus = 1`, `LevelNo` = nivel del pedido | 20 / 40 / 40; `PaymentDelayDays = 4`; `ReverseId` 29-31 |
| 6 Builder Bonus | Id 33-35 (`LifeTimeRank = 0`) y 47-65 (Elite, Silver a Black Royal) | `LevelNo` = nivel, mayor `LifeTimeRank <= rango de por vida` | 33 VIP 25; 34 Elite 60; 35 Turbo 120 **inactivo**; 47-65: 10, 20, 30 … 125 |
| 7 Builder Bonus Turbo | Id 36-38 y 66-84 (Turbo, Silver a Black Royal) | ídem | 36 y 37 **inactivos**; 38 Turbo-Turbo 60; 66-84: 10 … 125 |

Otros parámetros: `LookbackDays = 7` y niveles `[2, 3, 4]` (`BuilderBonusSweepJob.cs:27-28`). `IsActive` del tipo enciende/apaga cada fila.

**Promos (distinto en cada camino):**

- En el alta: si hay `CorporatePromo` vigente y una `ProductCommissionPromo` del producto con `TriggerSponsorBonus` / `TriggerBuilderBonus` / `TriggerBuilderBonusTurbo`, usa `AmountPromo` del tipo (`SponsorBonusService.cs:71-73`, `:82`, `:131-132`; `CommissionType.cs:29-30`).
- En el barrido: multiplica por `CorporatePromos.SponsorBonusMultiplier` / `BuilderBonusMultiplier` de la promo vigente a la fecha del pedido (`BuilderBonusSweepJob.cs:71-81`, `:201-211`, `:283-284`, `:340-341`) e ignora `AmountPromo`.

### 10.4 API, jobs e idempotencia

| Método | Ruta | Controlador | Autorización |
|---|---|---|---|
| POST | `api/v1/signups/admin/jobs/builder-bonus-sweep` | `MLMConquerorGlobalEdition.SignupAPI/Controllers/AdminJobsController.cs:35-36` | `SuperAdmin,Admin` |
| POST | `api/v1/commissions/calculate/sponsor-bonus` | `MLMConquerorGlobalEdition.CommissionEngine/Controllers/CommissionsController.cs:165-166` | `SuperAdmin,Admin` |
| POST | `api/v1/commissions/reverse/sponsor-bonus` | `CommissionsController.cs:182-183` | `SuperAdmin,Admin` |

Job: `builder-bonus-sweep`, `*/10 * * * *` (zona America/New_York), cola `signups` (`SignupAPI/Program.cs:464-468`). Idempotencia: clave `pedido|tipo|beneficiario` en memoria y el índice único `(SourceOrderId, CommissionTypeId)`; si ya existe la ganancia de un tramo, avanza el acumulado "pagado debajo" para que los de arriba calculen bien (`BuilderBonusSweepJob.cs:345-351`).

### 10.5 Dónde revisar y riesgos

| Síntoma / riesgo | Dónde mirar |
|---|---|
| Un upline no cobró el Builder | ¿Calificado? (`QualificationService`); ¿su rango de por vida (`MemberRankHistories` + `RankDefinitions.SortOrder`) da un tramo mayor que lo pagado debajo?; ¿tipo activo? |
| Monto con promo distinto entre alta y barrido | Las dos reglas de promo de 10.3 no son iguales: si el alta falló y lo pagó el barrido, el monto puede diferir. |
| **Riesgo B1:** el barrido no distingue pedidos de alta de pedidos de renovación. Las renovaciones crean un pedido con un producto de la membresía (`MLMConquerorGlobalEdition.Billing/Services/Recurring/RecurringBillingProcessor.cs:743-765`, `:841-847`), así que un pedido de renovación VIP/Elite/Turbo de los últimos 7 días parece un alta para `BuilderBonusSweepJob.cs:85-109`. En la base LOCAL hay 158.174 pedidos de renovación y 0 bonos de patrocinio sobre ellos, así que no está confirmado que ocurra; conviene verificarlo en un entorno con renovaciones recientes. | `BuilderBonusSweepJob.cs:85-109` |
| **Riesgo B2:** el barrido arma un diccionario por `MemberId` de `GenealogyTree` sin elegir el nodo vigente; si un miembro tuviera dos nodos vivos, lanza excepción. En LOCAL no hay duplicados. | `BuilderBonusSweepJob.cs:123-126`; regla del nodo vigente en `MLMConquerorGlobalEdition.Repository/Queries/GenealogySubtree.cs:28-33` |
| **Riesgo B3:** el endpoint `calculate/sponsor-bonus` elige un tipo con `FirstOrDefault(IsSponsorBonus && LevelNo == nivel)`, que puede caer en un tipo Builder en vez del Member Bonus. | `MLMConquerorGlobalEdition.CommissionEngine/Features/CalculateSponsorBonus/CalculateSponsorBonusHandler.cs:80-82` |

### 10.6 Dónde modificar y pruebas

| Quiero cambiar | Archivo / tabla |
|---|---|
| Montos por nivel o rango | `CommissionTypes.Amount` de las categorías 1, 6 y 7 |
| Encender/apagar un tramo | `CommissionTypes.IsActive` |
| Regla de calificado | `QualificationService.cs` (la comparten alta, barrido y reportes) |
| Diferencial o recorrido | `SponsorBonusService.cs:97-156` **y** `BuilderBonusSweepJob.cs:304-372` (dos copias de la misma regla) |
| Ventana del barrido | `BuilderBonusSweepJob.cs:27` |

Pruebas: `MLMConquerorGlobalEdition.Signups.Tests/Services/SponsorBonusServiceTests.cs` (16) y `Services/BuilderBonusSoloCalificadosTests.cs` (5: diferencial con todos calificados, no calificado sube su parte, el que inscribe no calificado, el barrido aplica la misma regla, alta Turbo paga solo filas de Turbo); `MLMConquerorGlobalEdition.CommissionEngine.Tests/Features/CalculateSponsorBonusHandlerTests.cs`.

```powershell
dotnet test MLMConquerorGlobalEdition.Signups.Tests --filter "FullyQualifiedName~SponsorBonusServiceTests|FullyQualifiedName~BuilderBonusSoloCalificadosTests"
```

El emulador con `--medir` mide las lecturas del barrido del Builder sin escribir (`EmulacionRecompra/Program.cs:299-319`).
