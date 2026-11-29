# Boost Bonus

**Alcance:** cálculo semanal del Boost Bonus (niveles Gold y Platinum), a quién le cuenta cada alta (`BoostCreditos`), "paga el más alto", retención de la segunda mitad hasta la recompra, jobs y barrido, marca de periodo calculado y pantallas del Boost por semana en BizCenter y admin. Lo común a todas las comisiones (tabla `CommissionTypes`, ciclo de vida de `CommissionEarnings`, pagos y payout) está en [comisiones-general.md](comisiones-general.md). La maquinaria de mitades retenidas es compartida con el Fast Start Bonus y se explica con detalle en [comisiones-fast-start.md, sección 1.4](comisiones-fast-start.md#14-mitades-retenidas-hasta-la-recompra-común-con-el-boost).

**Última revisión:** 29-nov-2026 (horarios en hora de Nueva York)

Las rutas de código son relativas a la raíz del repositorio y llevan la línea (`archivo.cs:línea`). Los valores de parámetros se leyeron con `SELECT` de la base LOCAL `MLMConquerorGlobalEditionDb` el 29-nov-2026; en otros entornos pueden ser distintos.

---

## 1. Qué es y cómo funciona

### 1.1 En lenguaje claro

- La semana va de **lunes 00:00 a lunes 00:00** (hora de Nueva York, sin depender de la zona del servidor).
- Cuentan las **altas Elite o Turbo** (nivel 3 o 4) de la semana: miembros con `EnrollDate` dentro de la semana y algún pedido `Completed` con un producto de esos niveles.
- Cada alta "le cuenta" a ascendientes del **árbol de inscripción** según su **rango de por vida alcanzado antes del cierre de la semana**: Gold (rango 2) para el nivel Gold y Platinum (rango 3) para el nivel Platinum.
- **Gold:** 6 altas que cuenten en la semana → 600. **Platinum:** 12 altas → 1.200 (valores LOCAL).
- **Tope por pierna:** de una misma pierna (hijo directo del upline por el que baja el alta) cuentan como máximo `floor(meta × 0,5)`: 3 para Gold y 6 para Platinum.
- **Paga el más alto:** si un upline alcanza los dos niveles en la misma semana, cobra solo Platinum.
- Se paga **la mitad al calificar**; la otra mitad queda **retenida**, repartida en partes iguales entre **todos los miembros que contaron** en el nivel pagado, y cada parte espera la **recompra de su miembro** (mes siguiente a su alta + 14 días de gracia). Si ese miembro no recompra a tiempo, se pierde solo su parte.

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

1. **Semana:** `PeriodDate` recibido (su fecha, sin ajustar a lunes) o el lunes de la semana actual; fin = inicio + 7 días (`:37-40`).
2. **Tipos Boost:** activos, `!IsPaidOnSignup && !ResidualBased && !IsSponsorBonus && TriggerOrder > 0`, ordenados por `LifeTimeRank` y luego `NewMembers` (Gold antes que Platinum) (`:44-54`). Sin tipos → `NO_BOOST_TYPES`.
3. **¿Ya calculada?** Si hay ganancias de esos tipos con `PeriodDate = inicio` o una fila `CommissionPeriodRuns (Bonus = "Boost", PeriodStart = inicio)` → `ALREADY_CALCULATED` (`:56-67`).
4. **Altas de la semana** Elite/Turbo con pedido completado (`:70-81`). Si no hay, marca la semana (si ya terminó) y sale (`:83-94`).
5. Lee fechas de alta (para la fecha límite de cada parte retenida) (`:97-100`), caminos del árbol (`GenealogyTree.HierarchyPath`) (`:103-107`) y **rangos de por vida con `AchievedAt < fin de semana`** (`:113-121`).
6. **Créditos por nivel** con `BoostCreditos.DeUnAlta` (`:143-167`).
7. **Califica cada nivel** con su propio tope por pierna (`BoostCreditos.Contados`); si `contados < NewMembers`, no califica (`:178-194`). Monto = `Amount` del tipo (`:196-197`). Si el mismo upline alcanza un nivel más alto, **reemplaza** al más bajo (`:204-207`).
8. **Pago:** por upline, primera mitad `Pending` (`Math.Round(total / 2, 2)`), nota `boost-qualification-50pct`, `PaymentDate` según `CommissionPaymentDates.Boost` (`:211-216`, `:242-262`), y la segunda mitad con `RebillHolds.Hold` repartida entre los contados (`:220-223`).
9. **Marca y guardado juntos:** agrega `CommissionPeriodRuns` y las ganancias en el mismo `SaveChanges`: o queda todo o nada (`:227-230`). La marca solo se escribe si la semana ya terminó (`:268-282`).

```mermaid
flowchart TD
    A[Semana lunes a lunes] --> B{CommissionPeriodRuns o<br/>ganancias con PeriodDate = lunes?}
    B -- sí --> Z[ALREADY_CALCULATED]
    B -- no --> C[Altas Elite/Turbo de la semana]
    C --> D[Rango de por vida<br/>AchievedAt antes del cierre]
    D --> E[BoostCreditos.DeUnAlta:<br/>créditos Gold y Platinum]
    E --> F[BoostCreditos.Contados:<br/>tope 50% por pierna]
    F --> G{contados ≥ NewMembers?}
    G -- no --> H[No califica ese nivel]
    G -- sí --> I[Paga el nivel más alto<br/>por upline]
    I --> J[1a mitad Pending<br/>fecha de pago Boost]
    I --> K[2a mitad OnHold<br/>1 parte por alta contada]
    J --> M[Marca CommissionPeriodRuns<br/>en el mismo guardado]
    K --> M
    K --> L{Recompra del miembro<br/>antes de RebillDeadline?}
    L -- sí --> N[Pending, fecha de pago Boost<br/>desde la recompra]
    L -- no --> O[Cancelled]
```

### 1.4 Fechas de pago

`CommissionPaymentDates.Boost(fecha)` (`MLMConquerorGlobalEdition.Repository/Services/Commissions/RebillHolds.cs:90-97`): ganado del 1 al 15 → se paga el 30 del mismo mes (el último día en febrero); del 16 al 31 → el 15 del mes siguiente.

- **Primera mitad:** se aplica a `now`, el momento en que corre el cálculo (normalmente el lunes siguiente a la semana), no al cierre de la semana (`CalculateBoostBonusHandler.cs:256`).
- **Parte retenida liberada:** se aplica a la fecha de la recompra (`MLMConquerorGlobalEdition.Repository/Services/Commissions/RebillHoldResolver.cs:81-83`, elegido por `CommissionCategoryId = 4`, constante en `:25`).
- `PaymentDelayDays` de los tipos Boost (15) **no se usa**.

### 1.5 Mitades retenidas

Igual que el FSB (detalle en [comisiones-fast-start.md §1.4](comisiones-fast-start.md#14-mitades-retenidas-hasta-la-recompra-común-con-el-boost)):

- **Retener:** `RebillHolds.Hold` (`RebillHolds.cs:42-80`) crea una fila `OnHold` por alta contada, con `SourceMemberId` = esa alta, `RebillDeadline = alta + 1 mes + 14 días` (hasta las 23:59:59), `PeriodDate` = lunes de la semana, sin `SourceOrderId`.
- **Disparador de la recompra:** `RecurringChargeWorker` escribe `CommissionTriggerQueues` con `TriggerType = "BoostBonus"` (y `"FastStartBonus"`) (`MLMConquerorGlobalEdition.Billing/Services/Recurring/HighVolume/RecurringChargeWorker.cs:27`, `:295-306`); `DownstreamTriggers` encola un trabajo por miembro en la cola `billing` (`MLMConquerorGlobalEdition.Billing/Services/Recurring/HighVolume/DownstreamTriggers.cs:116-143`); `CommissionTriggerDispatcher` llama a `RebillHoldResolver` para ese miembro (`.../CommissionTriggerDispatcher.cs:27-33`). Los dos tipos de disparador resuelven lo mismo: todo lo retenido de ese miembro.
- **Barrido:** `RebillHoldSweepJob` cada hora al minuto 15 libera lo que tenga recompra y **cancela** lo vencido (`MLMConquerorGlobalEdition.Billing/Jobs/RebillHoldSweepJob.cs:28-34`).
- **Recompra válida:** pedido `Completed`, con `MembershipSubscriptionId`, `OrderDate` posterior a la retención y no posterior a la fecha límite (`RebillHoldResolver.cs:52-59`, `:73-75`).
- **Estados:** `OnHold (4)` → `Pending (1)` o `Cancelled (3)` (`MLMConquerorGlobalEdition.Domain/Enums/CommissionEarningStatus.cs:3-15`).

Ejemplo Gold con 6 contados: 300 `Pending` + 6 partes `OnHold` de 50. Con 8 contados: 300 + 8 partes de 37,50.

---

## 2. Partes y relación de proyectos

| Proyecto | Pieza | Papel |
|---|---|---|
| `MLMConquerorGlobalEdition.CommissionEngine` | `Features/CalculateBoostBonus/CalculateBoostBonusHandler.cs`, `CalculateBoostBonusCommand.cs` | cálculo de una semana |
| | `Jobs/BoostBonusJob.cs` | job semanal (lunes 02:00 NY) |
| | `Jobs/BoostBonusSweepJob.cs` | barrido cada 5 min de las 4 semanas completas anteriores |
| | `Controllers/CommissionsController.cs` | cálculo manual por endpoint |
| `MLMConquerorGlobalEdition.Repository` | `Services/Commissions/BoostCreditos.cs` | regla de a quién le cuenta cada alta y tope por pierna (motor y pantalla) |
| | `Services/Commissions/RebillHolds.cs`, `RebillHoldResolver.cs` | retener / liberar / vencer y fechas de pago del Boost |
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
| POST | `api/v1/commissions/calculate/boost-bonus?periodDate=yyyy-MM-dd` | `MLMConquerorGlobalEdition.CommissionEngine/Controllers/CommissionsController.cs:117-128` | `SuperAdmin,Admin` | calcula una semana (riesgo R1 si la fecha no es lunes) |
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
- Admin: perfil del miembro, pestaña de comisiones "boost" (`MLMConquerorGlobalEdition.AdminWeb/Components/Pages/AdminMemberProfile.razor:353-355`), con `ApiBaseUrl = api/v1/admin/members/{id}/commissions`.
- Componente compartido `BoostBonusReport.razor` con `PeriodNavigator` (`MLMConquerorGlobalEdition.SharedComponents/Components/Commissions/BoostBonusReport.razor:15-48`):
  - Atrás hasta la semana del alta del miembro (`FirstWeek`, `:489`); adelante hasta la semana actual (`IsCurrent`).
  - Estado: "en curso" (semana actual), "aún sin calcular" (`Calculated = false`) o "pagado X" (`PaidAmount`) (`:33-46`).
- Datos (`MLMConquerorGlobalEdition.Repository/Services/Commissions/CommissionsService.cs`):
  - `SemanaBoostAsync` (`:598-666`): las mismas altas que el motor pero **solo dentro del equipo del miembro** (nodo vigente, `CurrentUnder`), rangos con `AchievedAt < fin` y `BoostCreditos` sobre el tramo del camino entre el miembro y el alta; quedan los créditos donde el upline es el propio miembro.
  - `GetBoostBonusWeekStatsAsync` (`:672-729`): cuentas y metas por nivel, puntos, `GoldQualified`/`PlatinumQualified` (`contados ≥ NewMembers`), `Calculated` (marca o ganancias de la semana) y `PaidAmount` = suma de ganancias Boost de la semana **no canceladas**, incluidas las partes `OnHold` (la prueba `PeriodosDelCarYDelBoostTests` lo fija así: "las dos mitades, sin lo cancelado").
  - `GetBoostBonusEnrollmentsAsync` (`:732-816`): altas de la semana con pierna, membresía, próxima recompra, estado de la recompra y `CountsForMe`.
  - Los niveles se identifican por **nombre** del tipo ("Gold", "Platinum") (`:668-669`, `:677-678`, `:813-814`).

---

## 4. Tablas

| Tabla | Lee / escribe | Columnas clave |
|---|---|---|
| `CommissionTypes` | lee | `Id` 26 (Gold), 27 (Platinum); `CommissionCategoryId = 4`; `IsActive`; `TriggerOrder > 0`; `LifeTimeRank` (rango de por vida que exige el nivel); `NewMembers` (meta); `MaxEnrollmentTeamPointsPerBranch` (tope por pierna, fracción); `Amount` |
| `CommissionEarnings` | lee y escribe | `BeneficiaryMemberId` (upline), `SourceMemberId` (vacío en la 1a mitad; el alta que debe recomprar en cada parte retenida), `SourceOrderId` (siempre nulo en el Boost), `CommissionTypeId`, `Amount`, `Status`, `EarnedDate`, `PaymentDate`, **`PeriodDate` = lunes de la semana**, `RebillDeadline`, `Notes` |
| `CommissionPeriodRuns` | lee y escribe | `Bonus = 'Boost'`, `PeriodStart` (lunes), `RecordsCreated`, `TotalAmount`; índice único `(Bonus, PeriodStart)` (`MLMConquerorGlobalEdition.Repository/Configurations/Commission/CommissionPeriodRunConfiguration.cs:17`) |
| `MemberProfiles` | lee | `MemberId`, `EnrollDate` |
| `Orders`, `OrderDetails`, `Products` | lee | pedido `Completed` con `Products.MembershipLevelId` 3 o 4; recompras por `Orders.MembershipSubscriptionId` y `OrderDate` |
| `GenealogyTree` | lee | `MemberId`, `HierarchyPath` (camino raíz → miembro); en pantallas, `Node` vigente |
| `MemberRankHistories` + `RankDefinitions` | lee | `AchievedAt`, `RankDefinitionId` → `SortOrder` (2 = Gold, 3 = Platinum) |
| `MembershipSubscriptions` | lee (pantallas) | estado y `RenewalDate` de cada alta |
| `CommissionTriggerQueues` | escribe (Billing) | `TriggerType = 'BoostBonus'`, `IsProcessed`, `ErrorMessage` |

Índice de retenciones: `RebillDeadline` filtrado a `Status = 4 AND IsDeleted = 0` (`MLMConquerorGlobalEdition.Repository/Configurations/CommissionEarningConfiguration.cs:30-33`).

---

## 5. Procesos recurrentes

| Job | Servicio | Horario (cron, zona America/New_York) | Registro | Qué semana | Idempotencia |
|---|---|---|---|---|---|
| `BoostBonusJob` (`boost-bonus`) | CommissionEngine | `0 2 * * 1` (lunes 02:00 NY) | `MLMConquerorGlobalEdition.CommissionEngine/Program.cs:215-219` | la **última semana completa** (lunes de esta semana − 7); corriendo el lunes, la semana lunes-domingo que cerró ayer (`MLMConquerorGlobalEdition.CommissionEngine/Jobs/BoostBonusJob.cs:32-34`) | `ALREADY_CALCULATED` se ignora en el log (`:39`) |
| `BoostBonusSweepJob` (`boost-bonus-sweep`) | CommissionEngine | `*/5 * * * *` | `MLMConquerorGlobalEdition.CommissionEngine/Program.cs:221-225` | las **4 semanas completas anteriores**, nunca la actual (`MLMConquerorGlobalEdition.CommissionEngine/Jobs/BoostBonusSweepJob.cs:22`, `:43-50`) | `ALREADY_CALCULATED` y `NO_BOOST_TYPES` no se registran como error (`:61`); `DisableConcurrentExecution(600)` (`:19`) |
| `RebillHoldSweepJob` (`rebill-hold-sweep`) | Billing | `15 * * * *` | `MLMConquerorGlobalEdition.Billing/Program.cs:372-376` | — | solo toca `OnHold` |
| Disparador de recompra (`ICommissionTriggerDispatcher`) | Billing | bajo demanda | `MLMConquerorGlobalEdition.Billing/Program.cs:112` | — | solo toca `OnHold` del miembro |

En la práctica:

- La semana que termina el domingo a las 24:00 (hora de Nueva York) la calcula normalmente **el barrido en su primera pasada del lunes** (la semana pasa a ser "la anterior").
- El job de los lunes a las 02:00 NY calcula esa misma semana, la que cerró ayer; si el barrido ya la calculó, sale con `ALREADY_CALCULATED` y queda como respaldo. Antes corría los domingos a las 03:00 UTC y calculaba la semana que había terminado hace 7 días.
- **Idempotencia** (`CommissionPeriodRuns`): una semana se calcula una vez. Cuenta como calculada si existe la marca o si hay ganancias Boost con ese `PeriodDate` (`CalculateBoostBonusHandler.cs:56-62`). La marca solo se escribe para semanas terminadas, así que calcular la semana en curso a mano no la bloquea (prueba `Boost_la_semana_en_curso_no_se_marca`).
- **Recalcular una semana** exige quitar a mano sus ganancias Boost y su fila de `CommissionPeriodRuns`; no hay endpoint para eso.
- Los crons se interpretan en **hora de Nueva York** (`TimeZone = HoraNuevaYork.Zona`) y la semana se arma con `IDateTimeProvider.Now`, que también es hora de Nueva York (`MLMConquerorGlobalEdition.SharedKernel/HoraNuevaYork.cs`). Antes los crons iban en UTC y la semana salía de la hora del servidor.
- Ninguno de estos registros fija `QueueName` y el servidor del CommissionEngine solo escucha la cola `commissions` (`MLMConquerorGlobalEdition.CommissionEngine/Program.cs:90-94`); dependen del atributo `[Queue("commissions")]` de cada clase (riesgo R5).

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
| `IsActive` | **único interruptor**. Apagar 27 deja solo Gold; apagar los dos hace que el cálculo devuelva `NO_BOOST_TYPES` (el barrido lo ignora). |
| `TriggerOrder > 0` | lo que hace que un tipo de categoría no-signup, no-residual y no-sponsor sea Boost. **No** decide el orden de los niveles. Poner `TriggerOrder > 0` a otro tipo de la categoría 4 lo convertiría en un nivel Boost. |
| `LifeTimeRank` | rango de por vida mínimo del nivel y **orden** de los niveles (ascendente). |
| `NewMembers` | meta del nivel (altas contadas). Con 0, cuentan todas sin tope y califica sin meta. |
| `MaxEnrollmentTeamPointsPerBranch` | tope por pierna como fracción de la meta: `floor(NewMembers × valor)`. |
| `Amount` | monto total del nivel. `Percentage` solo se usa si `Amount` es nulo (`contados × Percentage / 100`), `AmountPromo` no se usa. |
| `Name` | la **pantalla** busca "Gold" y "Platinum" en el nombre: renombrar rompe la pantalla, no el cálculo. |

### 6.2 Reglas en código

| Regla | Valor | Dónde |
|---|---|---|
| Niveles de membresía que cuentan como alta | 3 (Elite), 4 (Turbo) | `CalculateBoostBonusHandler.cs:18`; pantalla `CommissionsService.cs:612` |
| Inicio de semana | lunes | `CalculateBoostBonusHandler.cs:39`, `BoostBonusJob.cs:33`, `BoostBonusSweepJob.cs:43-44`, `CommissionsService.cs:575` |
| Rango que cuenta | de por vida, `AchievedAt < fin de semana` | `CalculateBoostBonusHandler.cs:113-121`; pantalla `CommissionsService.cs:636-643` |
| A quién le cuenta cada alta | `BoostCreditos.DeUnAlta` | `BoostCreditos.cs:21-48` |
| Tope por pierna | `floor(meta × tope)` | `BoostCreditos.cs:54-63` |
| Paga el más alto | el nivel más alto reemplaza al bajo | `CalculateBoostBonusHandler.cs:204-207` |
| Reparto | 50 % redondeado a centavos ahora; el resto, repartido entre los contados | `CalculateBoostBonusHandler.cs:213-223`; `RebillHolds.Split` (`RebillHolds.cs:28-35`) |
| Gracia de la recompra | alta + 1 mes + 14 días | `RebillHolds.cs:15-22` |
| Fechas de pago | 1-15 → día 30; 16-31 → día 15 del mes siguiente | `RebillHolds.cs:90-97` |
| Semanas que mira el barrido | 4 | `BoostBonusSweepJob.cs:22` |

### 6.3 Cómo cambiar un parámetro

- **Montos, metas, tope por pierna, rango exigido:** `UPDATE CommissionTypes SET Amount / NewMembers / MaxEnrollmentTeamPointsPerBranch / LifeTimeRank = ... WHERE Id IN (26, 27)`. Solo afecta a semanas que se calculen después.
- **Encender/apagar:** `CommissionTypes.IsActive`. No hay interruptor en `appsettings`.
- **Inicio de semana, niveles de membresía, gracia, fechas de pago, semanas del barrido:** constantes en código (sección 8).

---

## 7. Dónde revisar si hay un error

| Síntoma | Dónde mirar |
|---|---|
| Una semana pasada no tiene pagos | 1) `SELECT * FROM CommissionPeriodRuns WHERE Bonus = 'Boost' AND PeriodStart = @lunes` (si existe con `RecordsCreated = 0`, se calculó y nadie calificó). 2) Si no existe, Hangfire del CommissionEngine: job `boost-bonus-sweep` (¿corre? ¿en qué cola? riesgo R5) y log `BoostBonusSweep: week ... failed`. 3) ¿Los tipos 26/27 están activos? |
| Un upline esperaba cobrar y no cobró | Pantalla del Boost de esa semana (admin) → altas con `CountsForMe`. Revisar: rango de por vida **antes** del lunes siguiente (`MemberRankHistories.AchievedAt`); si otro ascendiente más cercano con rango se llevó el crédito; tope por pierna; que el alta tenga pedido `Completed` Elite/Turbo y `EnrollDate` dentro de la semana. Los motivos detallados salen en `SkippedReasons` del endpoint manual (por ejemplo "threshold not met (leg A=4, leg B=1)"). |
| Cobró Gold y esperaba Platinum (o al revés) | "Paga el más alto": solo se paga un nivel por upline y semana; ver `SkippedReasons` "paid on the higher level". |
| La pantalla dice "calificado" pero no hay pago | La semana aún no se calculó (`Calculated = false`), o se calculó antes de que el rango quedara registrado, o es la semana en curso. La pantalla y el motor usan `BoostCreditos`, pero la pantalla mira el **nodo vigente** y el motor `HierarchyPath` de `GenealogyTree` (ver R3). |
| La segunda mitad no se libera | Igual que en el FSB: fila `OnHold` con `SourceMemberId` = alta; renovación `Completed` con `MembershipSubscriptionId` entre `EarnedDate` y `RebillDeadline`; `CommissionTriggerQueues`; job `rebill-hold-sweep`. |
| `PaidAmount` de la pantalla no coincide con lo cobrado | Incluye las partes `OnHold` (lo generado, no lo ya pagado) y excluye lo cancelado (`CommissionsService.cs:691-695`). |
| Se pagó dos veces una semana | Buscar ganancias Boost con `PeriodDate` distinto de lunes (R1): el control de duplicado compara el `PeriodDate` exacto. |
| Error `An item with the same key has already been added` en el cálculo | Un miembro con más de una fila en `GenealogyTree` (R2). |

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

| Id | Riesgo | Evidencia |
|---|---|---|
| R1 | El endpoint manual acepta cualquier `periodDate` y lo usa tal cual como inicio de semana; con una fecha que no es lunes calcula otra ventana de 7 días y la comprobación de "ya calculada" (por `PeriodDate` exacto) no la detecta: puede pagar dos veces las mismas altas. | `CalculateBoostBonusHandler.cs:37-40`, `:56-62` |
| R2 | Caminos del árbol leídos con `ToDictionaryAsync(MemberId)` sobre `GenealogyTree` sin elegir el nodo vigente: si un miembro tuviera dos filas vivas, la semana entera falla. En la base LOCAL no hay duplicados (consulta del 29-nov-2026). | `CalculateBoostBonusHandler.cs:103-107`; nodo vigente en `MLMConquerorGlobalEdition.Repository/Queries/GenealogySubtree.cs:28-33` |
| R3 | Motor y pantalla usan la misma regla pero distinta fuente del árbol (motor: `HierarchyPath` de todas las filas; pantalla: `CurrentUnder` del nodo vigente). Si se mueve a alguien de línea, pueden diferir. | `CalculateBoostBonusHandler.cs:103-107` frente a `CommissionsService.cs:608-633` |
| R4 | Las altas se cuentan por "pedido completado Elite/Turbo", sin mirar el estado actual de la suscripción; un alta reembolsada después del cálculo no se descuenta (su parte retenida se perderá sola si no recompra, pero la primera mitad queda). No hay reverso del Boost. | `CalculateBoostBonusHandler.cs:70-81` |
| R5 | `boost-bonus`, `boost-bonus-sweep` (y `rebill-hold-sweep` en el Billing) se registran sin `QueueName`; el servidor solo escucha `commissions` (o las colas `billing*`). Dependen del atributo `[Queue]` de la clase; el comentario del SignupAPI dice que este patrón dejó trabajos parados en `default`. Verificar en el panel de Hangfire. | `CommissionEngine/Program.cs:90-94`, `:215-225`; `SignupAPI/Program.cs:458-463` |
| R6 | La primera mitad toma la fecha de pago del momento del cálculo, no del cierre de la semana: si el barrido se atrasa y calcula una semana vieja, se paga más tarde. | `CalculateBoostBonusHandler.cs:256` |

---

## 8. Dónde modificar

| Quiero cambiar | Archivo / tabla | Pruebas a correr |
|---|---|---|
| Montos, metas, tope por pierna o rango exigido | `CommissionTypes` Id 26 y 27 | `CalculateBoostBonusHandlerTests` (usan sus propios datos), emulador `--boost-semanas` |
| Encender/apagar el Boost o un nivel | `CommissionTypes.IsActive` | — |
| Añadir un nivel (por ejemplo Titanium) | nueva fila en `CommissionTypes` con categoría 4, `TriggerOrder > 0`, `LifeTimeRank`, `NewMembers`, tope y `Amount`; el motor lo toma solo. La **pantalla** solo muestra Gold y Platinum por nombre (`CommissionsService.cs:677-678`, `:708-727`, `:813-814`, DTOs y `BoostBonusReport.razor`) | `CalculateBoostBonusHandlerTests`, `PeriodosDelCarYDelBoostTests` |
| A quién le cuenta cada alta / tope por pierna | `BoostCreditos.cs` (lo comparten motor y pantalla) | `CalculateBoostBonusHandlerTests`, `PeriodosDelCarYDelBoostTests` |
| "Paga el más alto" | `CalculateBoostBonusHandler.cs:175-209` | `Handle_WhenPlatinumIsFirstUplineAndReaches12_PaysOnlyPlatinum`, `Handle_WhenPlatinumIsFirstUplineWith8Signups_EarnsGold` |
| Qué altas cuentan (niveles de membresía) | `CalculateBoostBonusHandler.cs:18`, `:70-81` **y** la pantalla `CommissionsService.cs:612-623` | ídem |
| Rango "antes del cierre" | `CalculateBoostBonusHandler.cs:113-121` y `CommissionsService.cs:636-643` | `DatosDelPeriodoTests.Boost_un_rango_alcanzado_despues_de_la_semana_no_la_califica` |
| Reparto 50/50 | `CalculateBoostBonusHandler.cs:211-224` | `Handle_PaysHalfNowAndHoldsTheOtherHalfPerCountedMember`, `Handle_EachHeldPartWaitsForItsMemberRebillWithTheGrace` |
| Gracia o qué es recompra | `RebillHolds.cs`, `RebillHoldResolver.cs` (afecta también al FSB) | `RebillHoldResolverTests`, emulador por defecto |
| Fechas de pago | `CommissionPaymentDates.Boost` (`RebillHolds.cs:90-97`) | `Handle_WhenEarnedDay1to15_...`, `Handle_WhenEarnedDay16to31_...`, `RebillHoldResolverTests.El_pago_del_Boost_en_febrero_es_el_ultimo_dia` |
| Horario o semanas del barrido | `CommissionEngine/Program.cs:215-225` (zona `HoraNuevaYork.Zona`), `BoostBonusSweepJob.cs:22` | `BoostBonusSweepJobTests`, `PeriodoCalculadoTests` |
| Marca de semana calculada | `CalculateBoostBonusHandler.cs:56-67`, `:268-282`; `CommissionPeriodRun.cs` | `PeriodoCalculadoTests` |
| Lo que muestra la pantalla | `CommissionsService.cs:525-816`, `BoostBonusReport.razor`, textos `SharedComponents/Resources/SharedResources*.resx` (9 idiomas) | `PeriodosDelCarYDelBoostTests` |

---

## 9. Pruebas y verificación

### 9.1 Pruebas existentes

| Proyecto | Archivo | Qué cubre |
|---|---|---|
| `MLMConquerorGlobalEdition.CommissionEngine.Tests` | `Features/CalculateBoostBonusHandlerTests.cs` (19) | sin tipos; ya calculada; sin altas; semana empieza en lunes; alta sin upline con rango; Gold entre Platinum y el alta; tope por pierna; piernas balanceadas; Platinum primero con 12 paga solo Platinum, con 8 gana Gold; rango superior a Platinum cuenta para los dos; cada nivel a un upline distinto; 50 % y partes retenidas por miembro contado; fechas de pago 1-15 / 16-31; cada parte espera la recompra de su miembro |
| | `Features/BoostBonusSweepJobTests.cs` (6) | manda 4 semanas, nunca la actual, las correctas, sigue si una falla |
| | `Features/PeriodoCalculadoTests.cs` (6) | semana pasada sin pagos queda marcada y no se recalcula; la semana en curso no se marca; el job semanal calcula la última semana completa (`El_job_del_domingo_calcula_la_ultima_semana_completa_no_la_que_va_en_curso`, nombre anterior al cambio a los lunes) |
| | `Features/DatosDelPeriodoTests.cs` (5) | un rango alcanzado después de la semana no la califica (y casos del Car) |
| | `Features/RebillHoldResolverTests.cs` (7) | liberar, vencer, recompra tardía, idempotencia, fecha de pago del Boost en febrero |
| `MLMConquerorGlobalEdition.BizCenter.Tests` | `Reportes/PeriodosDelCarYDelBoostTests.cs` (5) | la pantalla de una semana pasada cuenta las altas como el motor; una semana calculada dice lo generado; una prueba `[SqlServerFact]` contra SQL Server |
| `MLMConquerorGlobalEdition.Billing.Tests` | `Services/Recurring/DownstreamTriggersTests.cs` (2) | los dos disparadores de una renovación encolan un solo trabajo por miembro |

```powershell
dotnet test MLMConquerorGlobalEdition.CommissionEngine.Tests --filter "FullyQualifiedName~Boost|FullyQualifiedName~PeriodoCalculadoTests|FullyQualifiedName~DatosDelPeriodoTests|FullyQualifiedName~RebillHoldResolverTests"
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
