# Boost Bonus

**Alcance:** cálculo semanal del Boost Bonus (niveles Gold y Platinum), a quién le cuenta cada alta (`BoostCreditos`), "paga el más alto", retención de la segunda mitad hasta la recompra, reverso cuando se revierte un alta, jobs y barrido, marca de periodo calculado y pantallas del Boost por semana en BizCenter y admin. Lo común a todas las comisiones (tabla `CommissionTypes`, ciclo de vida de `CommissionEarnings`, pagos y payout) está en [comisiones-general.md](comisiones-general.md). La maquinaria de mitades retenidas es compartida con el Fast Start Bonus y se explica con detalle en [comisiones-fast-start.md, sección 1.4](comisiones-fast-start.md#14-mitades-retenidas-hasta-la-recompra-común-con-el-boost).

**Última revisión:** 29-nov-2026 (horarios en hora de Nueva York; semana llevada al lunes, `WEEK_NOT_CLOSED`, nodo vigente y pago según el cierre del commit `98bd329`; reverso del alta del `23ce3cb`; jobs con error real y cola explícita del `063555f`)

Las rutas de código son relativas a la raíz del repositorio y llevan la línea (`archivo.cs:línea`). Los valores de parámetros se leyeron con `SELECT` de la base LOCAL `MLMConquerorGlobalEditionDb` el 29-nov-2026; en otros entornos pueden ser distintos.

---

## 1. Qué es y cómo funciona

### 1.1 En lenguaje claro

- La semana va de **lunes 00:00 a lunes 00:00** (hora de Nueva York, sin depender de la zona del servidor). Solo se calculan **semanas cerradas**.
- Cuentan las **altas Elite o Turbo** (nivel 3 o 4) de la semana: miembros con `EnrollDate` dentro de la semana y algún pedido `Completed` con un producto de esos niveles.
- Cada alta "le cuenta" a ascendientes del **árbol de inscripción** (camino del **nodo vigente** del alta) según su **rango de por vida alcanzado antes del cierre de la semana**: Gold (rango 2) para el nivel Gold y Platinum (rango 3) para el nivel Platinum.
- **Gold:** 6 altas que cuenten en la semana → 600. **Platinum:** 12 altas → 1.200 (valores LOCAL).
- **Tope por pierna:** de una misma pierna (hijo directo del upline por el que baja el alta) cuentan como máximo `floor(meta × 0,5)`: 3 para Gold y 6 para Platinum.
- **Paga el más alto:** si un upline alcanza los dos niveles en la misma semana, cobra solo Platinum.
- Se paga **la mitad al calificar**; la otra mitad queda **retenida**, repartida en partes iguales entre **todos los miembros que contaron** en el nivel pagado, y cada parte espera la **recompra de su miembro** (mes siguiente a su alta + 14 días de gracia). Si ese miembro no recompra a tiempo, se pierde solo su parte.
- Si el alta de un miembro contado se revierte dentro de los 14 días del cobro, se cancela su parte retenida y, si sin él ya no se llega a la meta del nivel pagado, el Boost entero (sección 1.6).

### 1.2 A quién le cuenta cada alta (`BoostCreditos`)

`MLMConquerorGlobalEdition.Repository/Services/Commissions/BoostCreditos.cs` es la única regla y la usan el motor y la pantalla.

`DeUnAlta(segmentos, rangosDeNivel, rangoDePorVida)` (`BoostCreditos.cs:21-48`) recorre el camino del alta en el árbol de inscripción hacia arriba, empezando por su padre directo:

1. Busca el primer ascendiente con rango de por vida **≥ el del nivel más bajo aún sin llenar** (al principio, Gold).
2. Le acredita el alta en ese nivel **y en todos los niveles superiores que su rango cubre**: un Platinum o superior que aparece primero cuenta el alta para Gold y Platinum a la vez (`:35-38`).
3. Si su rango solo cubre niveles bajos (un Gold), sigue subiendo **por encima de él** buscando al primero con rango para el nivel que falta (Platinum) (`:40-45`).
4. Un alta le cuenta como mucho a **una persona por nivel**. Para cada crédito guarda la **pierna** = el hijo directo del upline por el que baja el alta (`segmentos[i + 1]`).

`Contados(creditos, meta, topePorPierna)` (`BoostCreditos.cs:54-63`): agrupa por pierna y toma como máximo `floor(meta × tope)` altas distintas por pierna. Con meta 0 cuentan todas. El resultado puede ser **mayor que la meta** (por ejemplo 8 altas en Gold repartidas en 3 piernas).

Ejemplo (camino raíz → … → P (Platinum) → G (Gold) → X → alta):

| Upline | Rango | Crédito Gold | Crédito Platinum |
|---|---|---|---|
| X | sin rango | no | no |
| G | Gold | **sí** (pierna X) | no (su rango no cubre Platinum) |
| P | Platinum | no (Gold ya llenado) | **sí** (pierna G) |

Si P estuviera directamente encima del alta, P recibiría los dos créditos.

### 1.3 Flujo del cálculo

`MLMConquerorGlobalEdition.CommissionEngine/Features/CalculateBoostBonus/CalculateBoostBonusHandler.cs`:

1. **Semana:** la `PeriodDate` recibida **se lleva al lunes de su semana**; sin fecha, la **última semana cerrada** (el lunes de esta semana − 7). Fin = inicio + 7 días (`:40-43`, `LunesDe` en `:273`).
2. **Semana cerrada:** si el fin de la semana es posterior a ahora, responde `WEEK_NOT_CLOSED` y no calcula ni marca nada (`:46-49`).
3. **Tipos Boost:** activos, `!IsPaidOnSignup && !ResidualBased && !IsSponsorBonus && TriggerOrder > 0`, ordenados por `LifeTimeRank` y luego `NewMembers` (Gold antes que Platinum) (`:53-59`). Sin tipos → `NO_BOOST_TYPES` (`:61-63`).
4. **¿Ya calculada?** Si hay ganancias de esos tipos con `PeriodDate = lunes` o una fila `CommissionPeriodRuns (Bonus = "Boost", PeriodStart = lunes)` → `ALREADY_CALCULATED` (`:65-76`).
5. **Altas de la semana** Elite/Turbo con pedido completado (`:79-90`). Si no hay, marca la semana y sale (`:92-103`).
6. Lee fechas de alta (para la fecha límite de cada parte retenida) (`:106-109`), el **camino del nodo vigente** de cada alta con `CaminosVigentes.DeAsync` (`:113`; la misma fuente que la pantalla) y los **rangos de por vida con `AchievedAt < fin de semana`** (`:119-127`).
7. **Créditos por nivel** con `BoostCreditos.DeUnAlta` sobre `CaminosVigentes.Segmentos(camino)` (`:143-173`).
8. **Califica cada nivel** con su propio tope por pierna (`BoostCreditos.Contados`); si `contados < NewMembers`, no califica (`:184-200`). Monto = `ActiveAmount` del tipo (o `contados × Percentage / 100` si no hay monto) (`:202-208`). Si el mismo upline alcanza un nivel más alto, **reemplaza** al más bajo (`:211-213`).
9. **Pago:** por upline, primera mitad `Pending` (`Math.Round(total / 2, 2)`), nota `boost-qualification-50pct`, `PaymentDate = CommissionPaymentDates.Boost(cierre de la semana)` (`:217-222`, `:248-271`), y la segunda mitad con `RebillHolds.Hold` repartida entre los contados (`:226-229`). La `EarnedDate` de la mitad y de las partes es el momento de la corrida.
10. **Marca y guardado juntos:** agrega `CommissionPeriodRuns` y las ganancias en el mismo `SaveChanges`: o queda todo o nada (`:233-236`, `MarcarPeriodoAsync` en `:279-293`).

```mermaid
flowchart TD
    A[PeriodDate → lunes de su semana<br/>sin fecha: última semana cerrada] --> W{¿La semana cerró?}
    W -- no --> WN[WEEK_NOT_CLOSED]
    W -- sí --> B{CommissionPeriodRuns o<br/>ganancias con PeriodDate = lunes?}
    B -- sí --> Z[ALREADY_CALCULATED]
    B -- no --> C[Altas Elite/Turbo de la semana]
    C --> D[Camino del nodo vigente<br/>y rango de por vida antes del cierre]
    D --> E[BoostCreditos.DeUnAlta:<br/>créditos Gold y Platinum]
    E --> F[BoostCreditos.Contados:<br/>tope 50% por pierna]
    F --> G{contados ≥ NewMembers?}
    G -- no --> H[No califica ese nivel]
    G -- sí --> I[Paga el nivel más alto<br/>por upline]
    I --> J[1a mitad Pending<br/>fecha de pago según el cierre]
    I --> K[2a mitad OnHold<br/>1 parte por alta contada]
    J --> M[Marca CommissionPeriodRuns<br/>en el mismo guardado]
    K --> M
    K --> L{Recompra del miembro<br/>antes de RebillDeadline?}
    L -- sí --> N[Pending, fecha de pago Boost<br/>desde la recompra]
    L -- no --> O[Cancelled]
```

### 1.4 Fechas de pago

`CommissionPaymentDates.Boost(fecha)` (`MLMConquerorGlobalEdition.Repository/Services/Commissions/RebillHolds.cs:90-97`): ganado del 1 al 15 → se paga el 30 del mismo mes (el último día en febrero); del 16 al 31 → el 15 del mes siguiente.

- **Primera mitad:** se aplica al **cierre de la semana calculada** (el lunes siguiente a la semana), no al día en que corre el cálculo: una semana calculada tarde por el barrido se paga cuando le tocaba (`CalculateBoostBonusHandler.cs:262-265`).
- **Parte retenida liberada:** se aplica a la fecha de la recompra (`MLMConquerorGlobalEdition.Repository/Services/Commissions/RebillHoldResolver.cs:81-83`, elegido por `CommissionCategoryId = 4`, constante en `:25`).
- `PaymentDelayDays` de los tipos Boost (15) **no se usa**.

### 1.5 Mitades retenidas

Igual que el FSB (detalle en [comisiones-fast-start.md §1.4](comisiones-fast-start.md#14-mitades-retenidas-hasta-la-recompra-común-con-el-boost)):

- **Retener:** `RebillHolds.Hold` (`RebillHolds.cs:42-80`) crea una fila `OnHold` por alta contada, con `SourceMemberId` = esa alta, `RebillDeadline = alta + 1 mes + 14 días` (hasta las 23:59:59), `PeriodDate` = lunes de la semana, `EarnedDate` = momento de la corrida, sin `SourceOrderId`.
- **Disparador de la recompra:** `RecurringChargeWorker` escribe `CommissionTriggerQueues` con `TriggerType = "BoostBonus"` (y `"FastStartBonus"`) (`MLMConquerorGlobalEdition.Billing/Services/Recurring/HighVolume/RecurringChargeWorker.cs:27`, `:295-306`); `DownstreamTriggers` encola un trabajo por miembro en la cola `billing` (`MLMConquerorGlobalEdition.Billing/Services/Recurring/HighVolume/DownstreamTriggers.cs:116-143`); `CommissionTriggerDispatcher` llama a `RebillHoldResolver` para ese miembro (`.../CommissionTriggerDispatcher.cs:27-33`). Los dos tipos de disparador resuelven lo mismo: todo lo retenido de ese miembro.
- **Barrido:** `RebillHoldSweepJob` cada hora al minuto 15 libera lo que tenga recompra y **cancela** lo vencido (`MLMConquerorGlobalEdition.Billing/Jobs/RebillHoldSweepJob.cs:28-34`).
- **Recompra válida:** pedido `Completed`, con `MembershipSubscriptionId`, `OrderDate` posterior a la retención (`EarnedDate`) y no posterior a la fecha límite (`RebillHoldResolver.cs:52-59`, `:73-75`). Como la `EarnedDate` es la de la corrida, una recompra hecha entre el cierre de la semana y un cálculo atrasado no cuenta (riesgo R7).
- **Estados:** `OnHold (4)` → `Pending (1)` o `Cancelled (3)` (`MLMConquerorGlobalEdition.Domain/Enums/CommissionEarningStatus.cs:3-15`).

Ejemplo Gold con 6 contados: 300 `Pending` + 6 partes `OnHold` de 50. Con 8 contados: 300 + 8 partes de 37,50.

### 1.6 Reverso cuando se revierte un alta contada

Desde `23ce3cb`, `MLMConquerorGlobalEdition.Repository/Services/Commissions/SignupCommissionReversal.cs` es la única lógica de reverso de las comisiones de un alta (detalle de ventana y disparadores en [comisiones-fast-start.md §1.5](comisiones-fast-start.md#15-reverso-del-fsb-cuando-se-revierte-el-alta-de-un-recluta)):

- Solo dentro de **14 días del cobro** del alta (`WindowDays`, `SignupCommissionReversal.cs:58`).
- Tipos Boost para el reverso: categoría 4, `TriggerOrder > 0`, no signup, no residual, no sponsor (`:163-166`).
- La **parte retenida** del miembro se revierte siempre. Si, sin él (ni las partes ya revertidas por otros reversos de alta), las partes que quedan no llegan a `NewMembers` del nivel pagado, se revierte **el Boost entero**: la primera mitad y todas las partes (`:203-226`). El bono se identifica por beneficiario, tipo y `EarnedDate` (`:229-236`).
- Lo `Pending` u `OnHold` se cancela; lo `Paid` recibe un contra-asiento negativo del mismo tipo y sin pedido (los tipos Boost no tienen tipo de reverso).
- **No cubre** al miembro que cancela **antes** de que corra el cálculo de su semana: el reverso no encuentra nada que revertir y después el cálculo lo cuenta igual, porque las altas se cuentan por pedido `Completed` sin mirar el estado de la suscripción (riesgo R4).

---

## 2. Partes y relación de proyectos

| Proyecto | Pieza | Papel |
|---|---|---|
| `MLMConquerorGlobalEdition.CommissionEngine` | `Features/CalculateBoostBonus/CalculateBoostBonusHandler.cs`, `CalculateBoostBonusCommand.cs` | cálculo de una semana |
| | `Jobs/BoostBonusJob.cs` | job semanal (lunes 02:00 NY) |
| | `Jobs/BoostBonusSweepJob.cs` | barrido cada 5 min de las 4 semanas completas anteriores |
| | `Jobs/ResultadoDelJob.cs` | qué resultados son error real para un job (y lo hacen fallar) |
| | `Controllers/CommissionsController.cs` | cálculo manual por endpoint |
| `MLMConquerorGlobalEdition.Repository` | `Services/Commissions/BoostCreditos.cs` | regla de a quién le cuenta cada alta y tope por pierna (motor y pantalla) |
| | `Queries/CaminosVigentes.cs` | camino del nodo vigente de cada alta (motor y pantalla) |
| | `Services/Commissions/RebillHolds.cs`, `RebillHoldResolver.cs` | retener / liberar / vencer y fechas de pago del Boost |
| | `Services/Commissions/SignupCommissionReversal.cs` | reverso de la parte (o del bono) cuando se revierte un alta contada |
| | `Services/Commissions/CommissionsService.cs` | datos de las pantallas (BizCenter y admin) |
| `MLMConquerorGlobalEdition.Domain` | `Entities/Commission/CommissionPeriodRun.cs` | marca de semana calculada |
| `MLMConquerorGlobalEdition.Billing` | `RecurringChargeWorker`, `DownstreamTriggers`, `CommissionTriggerDispatcher`, `Jobs/RebillHoldSweepJob.cs` | disparador de la recompra y barrido de retenciones |
| `MLMConquerorGlobalEdition.BizCenter` | `Controllers/CommissionsController.cs`, `Features/Commissions/GetBoostBonus*` | API del BizCenter (delegan en `CommissionsService`) |
| `MLMConquerorGlobalEdition.AdminAPI` | `Controllers/AdminMemberCommissionsController.cs` | API admin (mismo servicio) |
| `MLMConquerorGlobalEdition.SharedComponents` | `Components/Commissions/BoostBonusReport.razor`, `Components/Common/PeriodNavigator.razor` | pantalla compartida y navegación por semanas |
| `MLMConquerorGlobalEdition.EmulacionRecompra` | `Program.cs` | herramienta interna de verificación (sección 9) |

---

## 3. API

| Método | Ruta | Controlador | Autorización | Qué hace |
|---|---|---|---|---|
| POST | `api/v1/commissions/calculate/boost-bonus?periodDate=yyyy-MM-dd` | `MLMConquerorGlobalEdition.CommissionEngine/Controllers/CommissionsController.cs:118-128` | `SuperAdmin,Admin` | calcula la semana de esa fecha (llevada al lunes); sin fecha, la última semana cerrada. Errores en 400: `WEEK_NOT_CLOSED`, `NO_BOOST_TYPES`, `ALREADY_CALCULATED` |
| GET | `api/v1/bizcenter/commissions/boost-bonus?page&pageSize` | `MLMConquerorGlobalEdition.BizCenter/Controllers/CommissionsController.cs:207` | `[Authorize]` (miembro autenticado, su `MemberId`) | lista de ganancias Boost |
| GET | `api/v1/bizcenter/commissions/boost-bonus/week-stats?week=yyyy-MM-dd` | `.../BizCenter/Controllers/CommissionsController.cs:218` | `[Authorize]` | estado de la semana |
| GET | `api/v1/bizcenter/commissions/boost-bonus/enrollments?week=yyyy-MM-dd` | `.../BizCenter/Controllers/CommissionsController.cs:228` | `[Authorize]` | altas de la semana y si le cuentan |
| GET | `api/v1/bizcenter/commissions/boost-bonus/summary` | `.../BizCenter/Controllers/CommissionsController.cs:238` | `[Authorize]` | totales del equipo (activos / inactivos) |
| GET | `api/v1/admin/members/{memberId}/commissions/boost-bonus` | `MLMConquerorGlobalEdition.AdminAPI/Controllers/AdminMemberCommissionsController.cs:172` | `SuperAdmin,Admin` | lista |
| GET | `api/v1/admin/members/{memberId}/commissions/boost-bonus/week-stats?week=` | `AdminMemberCommissionsController.cs:161` | `SuperAdmin,Admin` | estado de la semana |
| GET | `api/v1/admin/members/{memberId}/commissions/boost-bonus/enrollments?week=` | `AdminMemberCommissionsController.cs:182` | `SuperAdmin,Admin` | altas de la semana |
| GET | `api/v1/admin/members/{memberId}/commissions/boost-bonus/summary` | `AdminMemberCommissionsController.cs:167` | `SuperAdmin,Admin` | totales del equipo |

### 3.1 Pantallas

- BizCenter `/commissions/boost` (`MLMConquerorGlobalEdition.BizCenterWeb/Components/Pages/BoostBonus.razor:1-9`, rol `Ambassador`; igual en `BizCenterApp`).
- Admin: perfil del miembro, pestaña de comisiones "boost" (`MLMConquerorGlobalEdition.AdminWeb/Components/Pages/AdminMemberProfile.razor`), con `ApiBaseUrl = api/v1/admin/members/{id}/commissions`.
- Componente compartido `BoostBonusReport.razor` con `PeriodNavigator` (`MLMConquerorGlobalEdition.SharedComponents/Components/Commissions/BoostBonusReport.razor:15-48`):
  - Atrás hasta la semana del alta del miembro (`FirstWeek`); adelante hasta la semana actual (`IsCurrent`).
  - Estado: "en curso" (semana actual), "aún sin calcular" (`Calculated = false`) o "pagado X" (`PaidAmount`) (`:33-46`).
- Datos (`MLMConquerorGlobalEdition.Repository/Services/Commissions/CommissionsService.cs`):
  - `SemanaBoostAsync` (`:598-673`): las mismas altas que el motor pero **solo dentro del equipo del miembro** (`CurrentUnder` de su nodo), rangos con `AchievedAt < fin` y `BoostCreditos` sobre el tramo del camino entre el miembro y el alta; el camino de cada alta sale de `CaminosVigentes`, la misma fuente que el motor (`:644-649`); quedan los créditos donde el upline es el propio miembro.
  - `GetBoostBonusWeekStatsAsync` (`:679-736`): cuentas y metas por nivel, puntos, `GoldQualified`/`PlatinumQualified` (`contados ≥ NewMembers`), `Calculated` (marca o ganancias de la semana) y `PaidAmount` = suma de ganancias Boost de la semana **no canceladas**, incluidas las partes `OnHold` (`:697-701`; la prueba `PeriodosDelCarYDelBoostTests` lo fija así: "las dos mitades, sin lo cancelado").
  - `GetBoostBonusEnrollmentsAsync` (`:739-823`): altas de la semana con pierna, membresía, próxima recompra, estado de la recompra y `CountsForMe`.
  - Los niveles se identifican por **nombre** del tipo ("Gold", "Platinum") (`NivelDe` en `:674-675`, usos en `:684-685` y `:820-821`).

---

## 4. Tablas

| Tabla | Lee / escribe | Columnas clave |
|---|---|---|
| `CommissionTypes` | lee | `Id` 26 (Gold), 27 (Platinum); `CommissionCategoryId = 4`; `IsActive`; `TriggerOrder > 0`; `LifeTimeRank` (rango de por vida que exige el nivel); `NewMembers` (meta); `MaxEnrollmentTeamPointsPerBranch` (tope por pierna, fracción); `Amount` |
| `CommissionEarnings` | lee y escribe | `BeneficiaryMemberId` (upline), `SourceMemberId` (vacío en la 1a mitad; el alta que debe recomprar en cada parte retenida), `SourceOrderId` (siempre nulo en el Boost), `CommissionTypeId`, `Amount`, `Status`, `EarnedDate` (momento de la corrida), `PaymentDate`, **`PeriodDate` = lunes de la semana**, `RebillDeadline`, `Notes` (`[signup-reversal]` en lo revertido) |
| `CommissionPeriodRuns` | lee y escribe | `Bonus = 'Boost'`, `PeriodStart` (lunes), `RecordsCreated`, `TotalAmount`; índice único `(Bonus, PeriodStart)` (`MLMConquerorGlobalEdition.Repository/Configurations/Commission/CommissionPeriodRunConfiguration.cs:17`) |
| `MemberProfiles` | lee | `MemberId`, `EnrollDate` |
| `Orders`, `OrderDetails`, `Products` | lee | pedido `Completed` con `Products.MembershipLevelId` 3 o 4; recompras por `Orders.MembershipSubscriptionId` y `OrderDate` |
| `GenealogyTree` | lee | `MemberId`, `HierarchyPath`, `CreationDate`, `Id`: el camino del **nodo vigente** (el más reciente por `CreationDate`, desempate por `Id`; `CaminosVigentes`) en motor y pantalla |
| `MemberRankHistories` + `RankDefinitions` | lee | `AchievedAt`, `RankDefinitionId` → `SortOrder` (2 = Gold, 3 = Platinum) |
| `MembershipSubscriptions` | lee (pantallas) | estado y `RenewalDate` de cada alta |
| `MembershipStatusHistories`, `PaymentHistories` | lee (reverso) | cobro del alta para la ventana de 14 días |
| `CommissionTriggerQueues` | escribe (Billing) | `TriggerType = 'BoostBonus'`, `IsProcessed`, `ErrorMessage` |

Índice de retenciones: `RebillDeadline` filtrado a `Status = 4 AND IsDeleted = 0` (`MLMConquerorGlobalEdition.Repository/Configurations/CommissionEarningConfiguration.cs:30-33`).

---

## 5. Procesos recurrentes

| Job | Servicio | Horario (cron, zona America/New_York) | Registro | Qué semana | Idempotencia y errores |
|---|---|---|---|---|---|
| `BoostBonusJob` (`boost-bonus`) | CommissionEngine | `0 2 * * 1` (lunes 02:00 NY) | `MLMConquerorGlobalEdition.CommissionEngine/Program.cs:228-232`, `QueueName = "commissions"` | la **última semana completa** (lunes de esta semana − 7); corriendo el lunes, la semana lunes-domingo que cerró ayer (`MLMConquerorGlobalEdition.CommissionEngine/Jobs/BoostBonusJob.cs:32-34`) | un error real lanza `CalculoFallidoException` y el job falla para que Hangfire lo reintente (`:38-43`); `ALREADY_CALCULATED` y `NO_BOOST_TYPES` no son error |
| `BoostBonusSweepJob` (`boost-bonus-sweep`) | CommissionEngine | `*/5 * * * *` | `MLMConquerorGlobalEdition.CommissionEngine/Program.cs:234-238`, `QueueName = "commissions"` | las **4 semanas completas anteriores**, nunca la actual (`MLMConquerorGlobalEdition.CommissionEngine/Jobs/BoostBonusSweepJob.cs:69`, `:89-96`) | intenta todas las semanas y después falla si alguna tuvo un error real (`:109-122`); `DisableConcurrentExecution(600)` (`:66`) |
| `RebillHoldSweepJob` (`rebill-hold-sweep`) | Billing | `15 * * * *` | `MLMConquerorGlobalEdition.Billing/Program.cs:372-376`, `QueueName = "billing"` | — | solo toca `OnHold` |
| Disparador de recompra (`ICommissionTriggerDispatcher`) | Billing | bajo demanda | `MLMConquerorGlobalEdition.Billing/Program.cs:112` | — | solo toca `OnHold` del miembro |

En la práctica:

- La semana que termina el domingo a las 24:00 (hora de Nueva York) la calcula normalmente **el barrido en su primera pasada del lunes** (la semana pasa a ser "la anterior").
- El job de los lunes a las 02:00 NY calcula esa misma semana; si el barrido ya la calculó, sale con `ALREADY_CALCULATED` y queda como respaldo.
- **Idempotencia** (`CommissionPeriodRuns`): una semana se calcula una vez. Cuenta como calculada si existe la marca o si hay ganancias Boost con ese `PeriodDate` (`CalculateBoostBonusHandler.cs:65-76`). Como toda fecha se lleva al lunes, la comprobación siempre compara el mismo `PeriodDate`. La semana en curso se rechaza con `WEEK_NOT_CLOSED` (no se calcula ni se marca).
- **Recalcular una semana** exige quitar a mano sus ganancias Boost y su fila de `CommissionPeriodRuns`; no hay endpoint para eso.
- **Qué es error para un job** (`MLMConquerorGlobalEdition.CommissionEngine/Jobs/ResultadoDelJob.cs:26-49`): todo lo que no sea éxito ni un código esperado (`ALREADY_CALCULATED`, `NO_BOOST_TYPES`, `NO_CAR_BONUS_TYPE`, `NO_PRESIDENTIAL_TYPES`). Antes el job solo lo escribía en el log y Hangfire lo daba por bueno.
- Los crons se interpretan en **hora de Nueva York** (`TimeZone = HoraNuevaYork.Zona`) y la semana se arma con `IDateTimeProvider.Now`, que también es hora de Nueva York (`MLMConquerorGlobalEdition.SharedKernel/HoraNuevaYork.cs`).
- El servidor de Hangfire del CommissionEngine solo escucha la cola `commissions` (`MLMConquerorGlobalEdition.CommissionEngine/Program.cs:92-96`); desde `063555f` todos los registros la fijan explícita.
- **Abierto:** en el Hangfire local `boost-bonus-sweep` aparece con `JobLoadException`: su clase vive en el ensamblado del CommissionEngine y los planificadores de los otros servicios que comparten el almacenamiento no pueden cargarla (riesgo R8).

---

## 6. Reglas de negocio y parámetros

### 6.1 `CommissionTypes` (valores en la base LOCAL)

| Id | Nombre | IsActive | TriggerOrder | LifeTimeRank | NewMembers | MaxEnrollmentTeamPointsPerBranch | Amount | PaymentDelayDays |
|---|---|---|---|---|---|---|---|---|
| 26 | Boost Bonus - Gold | 1 | 1 | 2 (Gold) | 6 | 0.5 | 600.00 | 15 (no se usa) |
| 27 | Boost Bonus - Platinum | 1 | 2 | 3 (Platinum) | 12 | 0.5 | 1200.00 | 15 (no se usa) |

Ambos: `CommissionCategoryId = 4`, `IsPaidOnSignup = 0`, `IsSponsorBonus = 0`, `ResidualBased = 0`. Presidential (28) y Car (85) están en la misma categoría 4 pero con `TriggerOrder = 0`, por eso no entran en el Boost.

| Columna | Uso en el Boost |
|---|---|
| `IsActive` | **único interruptor**. Apagar 27 deja solo Gold; apagar los dos hace que el cálculo devuelva `NO_BOOST_TYPES` (los jobs no lo tratan como error). |
| `TriggerOrder > 0` | lo que hace que un tipo de categoría no-signup, no-residual y no-sponsor sea Boost (también para el reverso del alta). **No** decide el orden de los niveles. Poner `TriggerOrder > 0` a otro tipo de la categoría 4 lo convertiría en un nivel Boost. |
| `LifeTimeRank` | rango de por vida mínimo del nivel y **orden** de los niveles (ascendente). |
| `NewMembers` | meta del nivel (altas contadas); también la meta que mira el reverso del alta. Con 0, cuentan todas sin tope y califica sin meta. |
| `MaxEnrollmentTeamPointsPerBranch` | tope por pierna como fracción de la meta: `floor(NewMembers × valor)`. |
| `Amount` | monto total del nivel. `Percentage` solo se usa si `Amount` es nulo (`contados × Percentage / 100`); `AmountPromo` no se usa. |
| `Name` | la **pantalla** busca "Gold" y "Platinum" en el nombre: renombrar rompe la pantalla, no el cálculo. |

### 6.2 Reglas en código

| Regla | Valor | Dónde |
|---|---|---|
| Niveles de membresía que cuentan como alta | 3 (Elite), 4 (Turbo) | `CalculateBoostBonusHandler.cs:19`; pantalla `CommissionsService.cs:612` |
| Inicio de semana | lunes; toda fecha se lleva a su lunes | `CalculateBoostBonusHandler.cs:40-43`, `:273`; `BoostBonusJob.cs:32-34`; `BoostBonusSweepJob.cs:89-91`; `CommissionsService.cs:575` |
| Solo semanas cerradas | `WEEK_NOT_CLOSED` | `CalculateBoostBonusHandler.cs:46-49` |
| Camino del alta | nodo vigente (`CaminosVigentes`) | `CalculateBoostBonusHandler.cs:113`; pantalla `CommissionsService.cs:644-649` |
| Rango que cuenta | de por vida, `AchievedAt < fin de semana` | `CalculateBoostBonusHandler.cs:119-127`; pantalla `CommissionsService.cs:634-642` |
| A quién le cuenta cada alta | `BoostCreditos.DeUnAlta` | `BoostCreditos.cs:21-48` |
| Tope por pierna | `floor(meta × tope)` | `BoostCreditos.cs:54-63` |
| Paga el más alto | el nivel más alto reemplaza al bajo | `CalculateBoostBonusHandler.cs:211-213` |
| Reparto | 50 % redondeado a centavos ahora; el resto, repartido entre los contados | `CalculateBoostBonusHandler.cs:217-229`; `RebillHolds.Split` (`RebillHolds.cs:28-35`) |
| Gracia de la recompra | alta + 1 mes + 14 días | `RebillHolds.cs:15-22` |
| Fechas de pago | 1-15 → día 30; 16-31 → día 15 del mes siguiente; la 1a mitad desde el cierre de la semana | `RebillHolds.cs:90-97`; `CalculateBoostBonusHandler.cs:265` |
| Semanas que mira el barrido | 4 | `BoostBonusSweepJob.cs:69` |
| Reverso al revertir un alta | 14 días desde el cobro; parte del miembro y bono entero si ya no llega a la meta | `SignupCommissionReversal.cs:58`, `:203-226` |

### 6.3 Cómo cambiar un parámetro

- **Montos, metas, tope por pierna, rango exigido:** `UPDATE CommissionTypes SET Amount / NewMembers / MaxEnrollmentTeamPointsPerBranch / LifeTimeRank = ... WHERE Id IN (26, 27)`. Solo afecta a semanas que se calculen después.
- **Encender/apagar:** `CommissionTypes.IsActive`. No hay interruptor en `appsettings`.
- **Inicio de semana, niveles de membresía, gracia, fechas de pago, semanas del barrido:** constantes en código (sección 8).

---

## 7. Dónde revisar si hay un error

| Síntoma | Dónde mirar |
|---|---|
| Una semana pasada no tiene pagos | 1) `SELECT * FROM CommissionPeriodRuns WHERE Bonus = 'Boost' AND PeriodStart = @lunes` (si existe con `RecordsCreated = 0`, se calculó y nadie calificó). 2) Si no existe, Hangfire del CommissionEngine: job `boost-bonus-sweep` (¿corre o está envenenado con `JobLoadException`? riesgo R8), trabajos fallidos con `CalculoFallidoException` y log `BoostBonusSweep: week ... failed`. 3) ¿Los tipos 26/27 están activos? |
| El endpoint responde `WEEK_NOT_CLOSED` | Se pidió la semana en curso (o una futura). Esperar al lunes siguiente o pedir una semana cerrada. |
| Un upline esperaba cobrar y no cobró | Pantalla del Boost de esa semana (admin) → altas con `CountsForMe`. Revisar: rango de por vida **antes** del lunes siguiente (`MemberRankHistories.AchievedAt`); si otro ascendiente más cercano con rango se llevó el crédito; tope por pierna; que el alta tenga pedido `Completed` Elite/Turbo y `EnrollDate` dentro de la semana; que el alta esté bajo él en su **nodo vigente**. Los motivos detallados salen en `SkippedReasons` del endpoint manual (por ejemplo "threshold not met (leg A=4, leg B=1)"). |
| Cobró Gold y esperaba Platinum (o al revés) | "Paga el más alto": solo se paga un nivel por upline y semana; ver `SkippedReasons` "paid on the higher level". |
| La pantalla dice "calificado" pero no hay pago | La semana aún no se calculó (`Calculated = false`), es la semana en curso, o se calculó antes de que el rango quedara registrado. Motor y pantalla usan la misma regla (`BoostCreditos`) y la misma fuente del árbol (`CaminosVigentes`). |
| La segunda mitad no se libera | Igual que en el FSB: fila `OnHold` con `SourceMemberId` = alta; renovación `Completed` con `MembershipSubscriptionId` entre `EarnedDate` y `RebillDeadline`; `CommissionTriggerQueues`; job `rebill-hold-sweep`. Si la semana se calculó tarde, una recompra anterior a la `EarnedDate` no cuenta (R7). |
| Una parte (o el Boost entero) aparece cancelada con `[signup-reversal]` | Se revirtió el alta de un miembro contado dentro de los 14 días del cobro; si sin él no se llegaba a la meta, se revirtió el bono entero. |
| `PaidAmount` de la pantalla no coincide con lo cobrado | Incluye las partes `OnHold` (lo generado, no lo ya pagado) y excluye lo cancelado (`CommissionsService.cs:697-701`). |

Consultas útiles (solo lectura):

```sql
-- Marca y pagos de una semana
SELECT * FROM CommissionPeriodRuns WHERE Bonus = 'Boost' ORDER BY PeriodStart DESC;
SELECT BeneficiaryMemberId, CommissionTypeId, Status, COUNT(*) n, SUM(Amount) monto
FROM CommissionEarnings WHERE CommissionTypeId IN (26, 27) AND PeriodDate = @lunes
GROUP BY BeneficiaryMemberId, CommissionTypeId, Status;
-- Rango de por vida de un upline al cierre de la semana
SELECT MAX(d.SortOrder) FROM MemberRankHistories h JOIN RankDefinitions d ON d.Id = h.RankDefinitionId
WHERE h.MemberId = @upline AND h.AchievedAt < DATEADD(day, 7, @lunes);
```

### Riesgos encontrados

| Id | Riesgo | Estado |
|---|---|---|
| R1 | El endpoint manual aceptaba cualquier `periodDate` como inicio de semana; con una fecha que no era lunes calculaba otra ventana de 7 días que la comprobación de "ya calculada" no detectaba: podía pagar dos veces las mismas altas. | **CORREGIDO (29-nov-2026, commit 98bd329)**: toda fecha se lleva al lunes de su semana, sin fecha se toma la última semana cerrada y una semana que no ha cerrado se rechaza con `WEEK_NOT_CLOSED` (`CalculateBoostBonusHandler.cs:40-49`). |
| R2 | Caminos del árbol leídos con `ToDictionaryAsync(MemberId)` sobre `GenealogyTree` sin elegir el nodo vigente: con dos filas vivas de un miembro fallaba la semana entera. | **CORREGIDO (29-nov-2026, commit 98bd329)**: `CaminosVigentes.DeAsync` toma un camino por miembro, el del nodo vigente (`CalculateBoostBonusHandler.cs:113`). |
| R3 | Motor y pantalla usaban distinta fuente del árbol (motor: `HierarchyPath` de cualquier fila; pantalla: nodo vigente). | **CORREGIDO (29-nov-2026, commit 98bd329)**: los dos toman el camino de `CaminosVigentes` (`CalculateBoostBonusHandler.cs:113`, `CommissionsService.cs:644-649`). |
| R4 | Las altas se cuentan por "pedido completado Elite/Turbo", sin mirar el estado de la suscripción, y no había reverso del Boost. | **Parcialmente CORREGIDO (29-nov-2026, commit 23ce3cb)**: si el alta se revierte dentro de 14 días del cobro **después** del cálculo, `SignupCommissionReversal` cancela su parte y, si ya no se llega a la meta, el Boost entero. **Sigue abierto**: quien cancela **antes** del cálculo de su semana se sigue contando (el reverso no tenía nada que revertir y el cálculo no mira el estado). Evidencia `CalculateBoostBonusHandler.cs:79-90`. |
| R5 | `boost-bonus`, `boost-bonus-sweep` y `rebill-hold-sweep` se registraban sin `QueueName` y dependían del atributo `[Queue]`. | **CORREGIDO (29-nov-2026, commit 063555f)**: cola explícita en los tres registros (`CommissionEngine/Program.cs:228-238`, `Billing/Program.cs:372-376`). Además, un error real hace fallar el job (`ResultadoDelJob`). |
| R6 | La primera mitad tomaba la fecha de pago del momento del cálculo: una semana calculada tarde se pagaba más tarde. | **CORREGIDO (29-nov-2026, commit 98bd329)**: la fecha de pago se calcula desde el cierre de la semana (`CalculateBoostBonusHandler.cs:262-265`). |
| R7 | La primera mitad y las partes retenidas llevan como `EarnedDate` el momento de la corrida, no el cierre de la semana. Como la recompra válida debe ser posterior a la `EarnedDate`, si el barrido calcula una semana con días o semanas de atraso, una recompra hecha entre el cierre y la corrida no libera su parte y esta se pierde. | **Abierto**: no se tocó en `98bd329`; pasar el cierre de la semana como fecha de la ganancia a `MakeEarning` y a `RebillHolds.Hold` (`CalculateBoostBonusHandler.cs:222`, `:226-229`, `:261`) y revisar el reverso, que identifica el bono por `EarnedDate`. |
| R8 | `boost-bonus-sweep` aparece con `JobLoadException` en el Hangfire local: su clase vive en el ensamblado del CommissionEngine y los planificadores de recurrentes de los otros servicios que comparten el almacenamiento no pueden cargarla; a los 5 intentos el recurrente queda envenenado. | **Abierto**: se arregla con el mismo patrón que `daily-residual` y los jobs de rango (interfaz en Repository, implementación en el CommissionEngine y cola explícita; ver [rank-engine.md](rank-engine.md), commit `34d64ee`) y, tras desplegar, limpiando los registros envenenados con el SQL de ese documento. |

---

## 8. Dónde modificar

| Quiero cambiar | Archivo / tabla | Pruebas a correr |
|---|---|---|
| Montos, metas, tope por pierna o rango exigido | `CommissionTypes` Id 26 y 27 | `CalculateBoostBonusHandlerTests` (usan sus propios datos), emulador `--boost-semanas` |
| Encender/apagar el Boost o un nivel | `CommissionTypes.IsActive` | — |
| Añadir un nivel (por ejemplo Titanium) | nueva fila en `CommissionTypes` con categoría 4, `TriggerOrder > 0`, `LifeTimeRank`, `NewMembers`, tope y `Amount`; el motor y el reverso lo toman solos. La **pantalla** solo muestra Gold y Platinum por nombre (`CommissionsService.cs:674-675`, `:684-685`, `:820-821`, DTOs y `BoostBonusReport.razor`) | `CalculateBoostBonusHandlerTests`, `PeriodosDelCarYDelBoostTests` |
| A quién le cuenta cada alta / tope por pierna | `BoostCreditos.cs` (lo comparten motor y pantalla) | `CalculateBoostBonusHandlerTests`, `PeriodosDelCarYDelBoostTests` |
| Qué nodo del árbol se usa | `CaminosVigentes.cs` (lo comparten Boost, pantalla y barrido del Builder) | `BoostSemanaYArbolTests` |
| Semana pedida, semana por defecto o rechazo de la semana abierta | `CalculateBoostBonusHandler.cs:40-49`, `:273` | `BoostSemanaYArbolTests`, `PeriodoCalculadoTests` |
| "Paga el más alto" | `CalculateBoostBonusHandler.cs:184-215` | `Handle_WhenPlatinumIsFirstUplineAndReaches12_PaysOnlyPlatinum`, `Handle_WhenPlatinumIsFirstUplineWith8Signups_EarnsGold` |
| Qué altas cuentan (niveles de membresía) | `CalculateBoostBonusHandler.cs:19`, `:79-90` **y** la pantalla `CommissionsService.cs:612-624` | ídem |
| Rango "antes del cierre" | `CalculateBoostBonusHandler.cs:119-127` y `CommissionsService.cs:634-642` | `DatosDelPeriodoTests.Boost_un_rango_alcanzado_despues_de_la_semana_no_la_califica` |
| Reparto 50/50 | `CalculateBoostBonusHandler.cs:217-230` | `Handle_PaysHalfNowAndHoldsTheOtherHalfPerCountedMember`, `Handle_EachHeldPartWaitsForItsMemberRebillWithTheGrace` |
| Gracia o qué es recompra | `RebillHolds.cs`, `RebillHoldResolver.cs` (afecta también al FSB) | `RebillHoldResolverTests`, emulador por defecto |
| Fechas de pago | `CommissionPaymentDates.Boost` (`RebillHolds.cs:90-97`) y la fecha base de la 1a mitad (`CalculateBoostBonusHandler.cs:265`) | `Handle_WhenEarnedDay1to15_...`, `Handle_WhenEarnedDay16to31_...`, `BoostSemanaYArbolTests`, `RebillHoldResolverTests.El_pago_del_Boost_en_febrero_es_el_ultimo_dia` |
| Reverso al revertir un alta contada | `SignupCommissionReversal.cs:155-228` (compartido con Member, Builder y FSB) | `SignupCommissionReversalTests` (`Boost_cancela_la_parte_del_miembro_y_conserva_el_bono_si_aun_llega_a_la_meta`, `Boost_que_ya_no_llega_a_la_meta_se_revierte_entero`) |
| Horario o semanas del barrido | `CommissionEngine/Program.cs:228-238` (zona `HoraNuevaYork.Zona`, cola `commissions`), `BoostBonusSweepJob.cs:69` | `BoostBonusSweepJobTests`, `PeriodoCalculadoTests` |
| Qué resultado hace fallar el job | `ResultadoDelJob.cs:29-36` | `BoostBonusSweepJobTests` |
| Marca de semana calculada | `CalculateBoostBonusHandler.cs:65-76`, `:279-293`; `CommissionPeriodRun.cs` | `PeriodoCalculadoTests` |
| Lo que muestra la pantalla | `CommissionsService.cs:524-823`, `BoostBonusReport.razor`, textos `SharedComponents/Resources/SharedResources*.resx` (9 idiomas) | `PeriodosDelCarYDelBoostTests` |

---

## 9. Pruebas y verificación

### 9.1 Pruebas existentes

| Proyecto | Archivo | Qué cubre |
|---|---|---|
| `MLMConquerorGlobalEdition.CommissionEngine.Tests` | `Features/CalculateBoostBonusHandlerTests.cs` (19) | sin tipos; ya calculada; sin altas; semana empieza en lunes; alta sin upline con rango; Gold entre Platinum y el alta; tope por pierna; piernas balanceadas; Platinum primero con 12 paga solo Platinum, con 8 gana Gold; rango superior a Platinum cuenta para los dos; cada nivel a un upline distinto; 50 % y partes retenidas por miembro contado; fechas de pago 1-15 / 16-31; cada parte espera la recompra de su miembro |
| | `Features/BoostSemanaYArbolTests.cs` (5) | una fecha que no es lunes se lleva a su lunes y no se paga dos veces; una semana que no ha cerrado se rechaza; sin fecha calcula la última semana cerrada; el camino de un alta es el de su nodo vigente; la primera mitad se paga según el cierre de la semana y no según el día del cálculo |
| | `Features/BoostBonusSweepJobTests.cs` (6) | manda 4 semanas, nunca la actual, las correctas, sigue si una falla, no lanza si todo va bien o ya estaba calculado |
| | `Features/PeriodoCalculadoTests.cs` (7) | semana pasada sin pagos queda marcada y no se recalcula; la semana en curso se rechaza con `WEEK_NOT_CLOSED` y no se marca; el job del lunes 02:00 NY calcula la semana que cerró ayer (y casos del Car y del Presidential) |
| | `Features/DatosDelPeriodoTests.cs` (5) | un rango alcanzado después de la semana no la califica (y casos del Car) |
| | `Features/RebillHoldResolverTests.cs` (7) | liberar, vencer, recompra tardía, idempotencia, fecha de pago del Boost en febrero |
| `MLMConquerorGlobalEdition.Signups.Tests` | `Services/SignupCommissionReversalTests.cs` (16) | entre otros, Boost: cancela la parte del miembro y conserva el bono si aún llega a la meta; el que ya no llega se revierte entero |
| `MLMConquerorGlobalEdition.BizCenter.Tests` | `Reportes/PeriodosDelCarYDelBoostTests.cs` (5) | la pantalla de una semana pasada cuenta las altas como el motor; una semana calculada dice lo generado; una prueba `[SqlServerFact]` contra SQL Server |
| `MLMConquerorGlobalEdition.Billing.Tests` | `Services/Recurring/DownstreamTriggersTests.cs` (2) | los dos disparadores de una renovación encolan un solo trabajo por miembro |

```powershell
dotnet test MLMConquerorGlobalEdition.CommissionEngine.Tests --filter "FullyQualifiedName~Boost|FullyQualifiedName~PeriodoCalculadoTests|FullyQualifiedName~DatosDelPeriodoTests|FullyQualifiedName~RebillHoldResolverTests"
dotnet test MLMConquerorGlobalEdition.Signups.Tests --filter "FullyQualifiedName~SignupCommissionReversalTests"
dotnet test MLMConquerorGlobalEdition.BizCenter.Tests --filter "FullyQualifiedName~PeriodosDelCarYDelBoostTests"
dotnet test MLMConquerorGlobalEdition.Billing.Tests --filter "FullyQualifiedName~DownstreamTriggersTests"
```

Las pruebas `[SqlServerFact]` usan SQL Server (base LOCAL por defecto o la de `MLM_TEST_SQLSERVER`) dentro de una transacción, y se saltan si no hay servidor (`MLMConquerorGlobalEdition.AdminAPI.Tests/Helpers/SqlServerPrueba.cs:18-29`).

### 9.2 Emulador `MLMConquerorGlobalEdition.EmulacionRecompra`

Herramienta interna (`MLMConquerorGlobalEdition.EmulacionRecompra/Program.cs`) que usa el código real y trabaja en **una transacción que por defecto se deshace al final** (`Program.cs:63`, `:586-594`).

```powershell
dotnet run --project MLMConquerorGlobalEdition.EmulacionRecompra -- [opciones]
```

Siempre emula calificaciones Boost Gold con uplines reales de rango Gold o más y 6 miembros al azar, retiene la segunda mitad con `RebillHolds.Hold`, sortea recompras y recorre los días con el disparador y el barrido; al final verifica que cada parte quedó como corresponde (`Program.cs:70-197`).

| Opción | Por defecto | Efecto para el Boost |
|---|---|---|
| `--boost N` | 60 | calificaciones Boost Gold emuladas |
| `--exito P` / `--tarde P` / `--semilla N` | 0.75 / 0.10 / 42 | probabilidades y semilla de las recompras |
| `--boost-semanas yyyy-MM-dd,...` | — | corre el **cálculo real** de esas semanas (lunes) con el reloj en el lunes siguiente; quita antes, dentro de la transacción, los pagos previos de esa semana; imprime por nivel uplines, primera mitad, retenido y cuántos "alcanzaron los dos niveles y cobran solo el alto" (`Program.cs:546-584`) |
| `--medir` | — | mide el Boost de la semana anterior junto a los demás procesos (`Program.cs:293-294`) |
| `--medir-barridos` | — | corre el Boost de las 4 semanas anteriores dos veces; la segunda debe salir por la marca (`Program.cs:364-410`) |
| `--medir-pantallas` | — | mide la pantalla del Boost (stats y altas) de la semana anterior para la raíz y un miembro mediano (`Program.cs:413-447`) |
| `--sql-lentos` | — | imprime consultas de más de 200 ms |
| `--escala` | — | lee la base de escala (siempre con la transacción que se deshace) |
| `--guardar` | — | **confirma** los cambios en la base local; prohibido con `--escala` (`Program.cs:54-58`). No usarlo para verificar. |
