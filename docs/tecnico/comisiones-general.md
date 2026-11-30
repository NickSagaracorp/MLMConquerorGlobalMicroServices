# Motor de comisiones: infraestructura común

**Alcance:** lo que comparten todas las comisiones: el proyecto CommissionEngine (arranque, jobs, controlador, consultas), las tablas de tipos, categorías y ganancias, la marca de periodo calculado, los estados de una ganancia, el pago (payout), los reversos y las pantallas que muestran comisiones. Cada comisión concreta tiene su documento (ver §10).

**Última revisión:** 29-nov-2026, después de los commits 2f367af, 28e8862, 23ce3cb, 98bd329, 063555f y 34d64ee (horarios y fechas en hora de Nueva York)

---

## 1. Qué es y cómo funciona

Una **comisión** es una fila en `CommissionEarnings`: a quién se le paga (`BeneficiaryMemberId`), por qué (`CommissionTypeId`), quién o qué pedido la originó (`SourceMemberId`, `SourceOrderId`), cuánto (`Amount`) y en qué estado está (`Status`). Todos los cálculos, estén en el proyecto que estén, terminan escribiendo filas ahí (o en `DailyResidualEarnings`, en el caso del residual diario, que después se consolida en `CommissionEarnings`).

Las reglas de cada comisión viven en `CommissionTypes`: monto fijo o porcentaje, días de espera para pagar, si está activa, rango o nivel de membresía que exige, y a qué tipo se revierte. **`CommissionTypes.IsActive` es el único interruptor** para encender o apagar una comisión; ningún cálculo lee `appsettings` para eso (comprobado: ningún `appsettings*.json` de la solución tiene banderas de comisiones).

Hay dos familias de cálculo:

| Familia | Dónde corre | Cuándo |
|---|---|---|
| **En el alta** (Sponsor/Member Bonus, Builder Bonus, Fast Start) | `MLMConquerorGlobalEdition.SignupAPI` (servicios llamados al activar el alta) y sus barridos Hangfire | En el momento en que el pedido de alta pasa a `Completed`, más barridos cada 5 y 10 minutos |
| **Por periodo** (Daily Residual, Matching, Rank Achievement, Boost, Car, Presidential) | `MLMConquerorGlobalEdition.CommissionEngine` (jobs Hangfire en la cola `commissions`) | Diario, semanal o mensual, más barridos de recuperación |

El **pago** lo hace `MLMConquerorGlobalEdition.Billing` (orquestador de payout hacia la billetera/pasarela del miembro) o, de forma manual, el admin. El pago automático está apagado por decisión de negocio (§5).

```mermaid
flowchart LR
    subgraph Alta["SignupAPI (alta)"]
        A1[CompleteSignup / ConfirmCryptoPayment / Entrax] --> A2[SignupActivationService.ActivateAsync]
        A2 --> A3[SponsorBonusService<br/>BonoDePatrocinio: Member + Builder]
        A2 --> A4[FastStartBonusService<br/>FastStartReglas]
        A5[BuilderBonusSweepJob 10 min<br/>misma regla, solo pedidos de alta] --> A3b[(recupera Member/Builder)]
        A6[FastStartBonusSweepJob 5 min]
    end
    subgraph Motor["CommissionEngine (periodos)"]
        M1[DailyResidualJob 00:30 NY<br/>día = ayer] --> M2[Residual + Matching + Rank Achievement]
        M3[Boost / Car / Presidential jobs + barridos]
    end
    A3 --> CE[(CommissionEarnings)]
    A3b --> CE
    A4 --> CE
    A6 --> CE
    M2 --> DRE[(DailyResidualEarnings)]
    M2 --> CE
    M3 --> CE
    DRE -->|consolidación semanal| CE
    CE -->|Pending y PaymentDate vencida| P[Billing: PayoutOrchestrator]
    P -->|gateway OK| PAID[Status = Paid]
    CE -->|cancelación, devolución, contracargo,<br/>suspensión o terminación ≤ 14 días del cobro| R[SignupCommissionReversal: Cancelled o contra-asiento negativo]
```

Ciclo de vida de una ganancia (`MLMConquerorGlobalEdition.Domain/Enums/CommissionEarningStatus.cs:3`):

```mermaid
stateDiagram-v2
    [*] --> Pending: cálculo normal
    [*] --> OnHold: 2ª mitad de Fast Start / Boost
    OnHold --> Pending: llegó la recompra
    OnHold --> Cancelled: venció RebillDeadline / reverso del alta
    Pending --> Paid: payout OK / admin "pay" (SuperAdmin, con motivo) / consolidación
    Pending --> Cancelled: reverso en ventana / admin cancela
    Paid --> Paid: reverso = fila NUEVA negativa (tipo ReverseId o, si es 0, el mismo tipo)
```

| Valor | Nombre | Significado |
|---|---|---|
| 1 | `Pending` | Ganada, aún no pagada. Entra al payout cuando `PaymentDate <= fecha de proceso` (las negativas entran siempre). |
| 2 | `Paid` | Pagada. No se puede cancelar: `CommissionEarning.Cancel` lanza `CommissionAlreadyPaidException` (`MLMConquerorGlobalEdition.Domain/Entities/Commission/CommissionEarning.cs:33`). Para deshacerla se crea una fila negativa. |
| 3 | `Cancelled` | Anulada antes de pagarse. |
| 4 | `OnHold` | Segunda mitad retenida de Fast Start o Boost hasta la recompra; usa `RebillDeadline`. Ver `comisiones-fast-start.md` y `comisiones-boost.md`. |

## 2. Partes que lo componen y relación de proyectos

| Proyecto | Papel | Archivos clave |
|---|---|---|
| `MLMConquerorGlobalEdition.CommissionEngine` | Calcula las comisiones por periodo; expone rutas para relanzar cálculos a mano | `Program.cs`, `Controllers/CommissionsController.cs`, `Features/*`, `Features/Comun/ReglasDePeriodo.cs` (qué periodo se puede calcular), `Jobs/*`, `Jobs/ResultadoDelJob.cs` (cuándo un job falla) |
| `MLMConquerorGlobalEdition.SignupAPI` | Calcula las comisiones del alta y dispara su reverso al cancelar | `Services/SponsorBonusService.cs`, `Services/FastStartBonusService.cs`, `Services/SignupActivationService.cs`, `Jobs/BuilderBonusSweepJob.cs`, `Jobs/FastStartBonusSweepJob.cs`, `Jobs/ProcessScheduledCancellationsJob.cs` |
| `MLMConquerorGlobalEdition.Billing` | Paga (payout), libera/cancela mitades retenidas, encola disparadores de comisiones tras renovaciones | `Services/Payout/PayoutOrchestrator.cs`, `Jobs/CommissionPayoutJob.cs`, `Jobs/RebillHoldSweepJob.cs`, `Jobs/PayoutReconciliationJob.cs`, `Services/Recurring/HighVolume/DownstreamTriggers.cs`, `Services/Recurring/CommissionBalanceService.cs` |
| `MLMConquerorGlobalEdition.AdminAPI` | Administra tipos y categorías, alta/cancelación/pago manual de comisiones, payouts, vistas por miembro | `Controllers/CommissionTypesController.cs`, `Controllers/CommissionCategoriesController.cs`, `Controllers/AdminCommissionsController.cs`, `Controllers/AdminMemberCommissionsController.cs`, `Controllers/AdminPayoutsController.cs` |
| `MLMConquerorGlobalEdition.BizCenter` | Vistas de comisiones del miembro que llama | `Controllers/CommissionsController.cs` |
| `MLMConquerorGlobalEdition.Repository` | Entidades configuradas, seeds, consultas compartidas, las reglas únicas que comparten varios servicios y el servicio de lectura de comisiones que usan admin y BizCenter | `Configurations/CommissionTypeSeedConfiguration.cs`, `Configurations/CommissionEarningConfiguration.cs`, `Services/Commissions/CommissionsService.cs`, `Services/Commissions/BonoDePatrocinio.cs` (Member/Builder), `Services/Commissions/FastStartReglas.cs`, `Services/Commissions/SignupCommissionReversal.cs` (reverso único del alta), `Services/Commissions/CandadoDeCalculo.cs` (candado `sp_getapplock` por bono), `Services/Commissions/TiposDelResidual.cs`, `Services/Commissions/RebillHolds.cs`, `Services/Commissions/RebillHoldResolver.cs`, `Queries/OrderMembershipLevelQueries.cs`, `Queries/PedidosDeAlta.cs`, `Queries/CaminosVigentes.cs` |
| `MLMConquerorGlobalEdition.Domain` | Entidades `CommissionType`, `CommissionEarning`, `CommissionCategory`, `CommissionPeriodRun`, `DailyResidualEarning`, `CommissionTriggerQueue` | `Entities/Commission/*` |
| `MLMConquerorGlobalEdition.SharedComponents`, `AdminWeb`, `BizCenterWeb`, `BizCenterApp` | Pantallas | §2.1 |

**Quién dispara, quién calcula, quién paga:**

| Paso | Quién |
|---|---|
| Dispara cálculos del alta | `SignupActivationService.ActivateAsync` (`MLMConquerorGlobalEdition.SignupAPI/Services/SignupActivationService.cs:39`, llama al Sponsor/Builder en `:114` y al Fast Start en `:118`), llamado desde `CompleteSignupHandler` y, vía `ActivatePendingSignupAsync`, desde `ConfirmCryptoPaymentHandler` y `EntraxSignupSettlement` |
| Dispara cálculos por periodo | Hangfire del CommissionEngine (`MLMConquerorGlobalEdition.CommissionEngine/Program.cs:221-262`) |
| Calcula | Handlers MediatR del CommissionEngine (`Features/Calculate*`, `Features/EvaluateRankAchievements`) y servicios del SignupAPI; las reglas compartidas viven en Repository (`BonoDePatrocinio`, `FastStartReglas`) |
| Paga | `PayoutOrchestrator.ExecutePayoutAsync` (`MLMConquerorGlobalEdition.Billing/Services/Payout/PayoutOrchestrator.cs:54`) vía admin o Billing; o `PayCommissionsHandler` (marca Paid sin mover dinero; solo SuperAdmin, con motivo y auditoría) |
| Revierte | `SignupCommissionReversal` (Repository), llamado por la cancelación inmediata y la programada (SignupAPI), la devolución total desde el admin (Billing), la devolución o contracargo avisados por la pasarela (SharedAPICenter), la suspensión o terminación desde el admin (AdminAPI) y la ruta manual `reverse/sponsor-bonus` del CommissionEngine (§6.6) |

Las rutas `calculate/*` y `reverse/*` del CommissionEngine **no tienen llamadores dentro de la solución** (búsqueda de `commissions/calculate` y `commissions/reverse`: solo aparecen en el controlador). AdminAPI solo conoce la URL del motor para el chequeo de salud (`MLMConquerorGlobalEdition.AdminAPI/appsettings.json:74`, `Controllers/SystemHealthController.cs:56`). Se usan a mano (Swagger) para recálculos.

### 2.1 Pantallas

| Portal | Ruta | Archivo | Qué muestra |
|---|---|---|---|
| Admin | `/admin/commissions` | `MLMConquerorGlobalEdition.AdminWeb/Components/Pages/AdminCommissions.razor` | Grid de todas las ganancias, alta manual, cancelar, marcar pagada (pide motivo de al menos 10 caracteres, `:225-231`, y lo manda en `:355-356`) |
| Admin | `/admin/config/commission-types` | `MLMConquerorGlobalEdition.AdminWeb/Components/Pages/AdminCommissionTypes.razor` | Tipos: montos, `IsActive` (también reactivar), demora de pago, `LifeTimeRank`, `CurrentRank`, `ResidualOverCommissionType`, `ResidualPercentage`; al guardar manda todos los campos del tipo (`:225`, `:274-275`) |
| Admin | `/admin/config/commission-categories` | `MLMConquerorGlobalEdition.AdminWeb/Components/Pages/AdminCommissionCategories.razor` | Categorías |
| Admin | `/admin/billing/payouts`, `/admin/billing/payout-batches`, `/admin/billing/payout-audit`, `/admin/billing/payout-gateways`, `/admin/config/payout-frequency` | `AdminPayoutsDashboard.razor`, `AdminPayoutBatches.razor`, `AdminPayoutAudit.razor`, `AdminPayoutGateways.razor`, `AdminPayoutFrequency.razor` | Pagos |
| Admin | `/admin/reports/earnings-lifetime`, `/admin/reports/earnings-window` | `AdminEarningsReport.razor` | Reporte de ganancias |
| Admin | `/admin/config/products/{ProductId}/commissions`, `/admin/events/promos/{PromoId}/commissions`, `/admin/tokens/types/{TokenTypeId}/commissions` | `AdminProductCommissions.razor`, `AdminPromoProductCommissions.razor`, `AdminTokenTypeCommissions.razor` | Comisiones por producto, promo y tipo de token |
| BizCenter (Web y App) | `/commissions`, `/commissions/fast-start`, `/commissions/boost`, `/commissions/car-bonus`, `/commissions/presidential`, `/team/residuals` | `MLMConquerorGlobalEdition.BizCenterWeb/Components/Pages/*.razor` y sus pares en `BizCenterApp` | Resumen y detalle del miembro |

Los componentes comunes (se programan una vez y sirven a los dos portales) están en `MLMConquerorGlobalEdition.SharedComponents/Components/Commissions/`: `CommissionsDashboard.razor`, `CommissionEarningsTable.razor`, `FastStartBonusReport.razor`, `BoostBonusReport.razor`, `CarBonusReport.razor`, `PresidentialBonusReport.razor`, `DailyResidualHistory.razor`, `DailyPointsHistory.razor`. Los datos salen de `ICommissionsService` (`MLMConquerorGlobalEdition.Repository/Services/Commissions/CommissionsService.cs:15`), el mismo para admin y BizCenter. Ojo: la lista de comisiones agrupa por fecha (Pending por `EarnedDate`+`PaymentDate`, el resto por `PaymentDate`) y el detalle se abre con `GetBreakdownAsync` (`CommissionsService.cs:56-119` y `:160`).

El botón ForcePay de `CommissionEarningsTable.razor` (`:48-51`, método `ForcePay` en `:167-169`) **está roto**: manda `{ CommissionId = id }` a `POST /api/v1/admin/commissions/pay`, que espera `CommissionIds` (lista) y `Reason` y además exige SuperAdmin; la petición falla (403 sin SuperAdmin; con SuperAdmin, `NO_IDS_PROVIDED`) y el botón no revisa la respuesta. Para marcar pagada se usa la pantalla `/admin/commissions` (§11).

## 3. API

### 3.1 CommissionEngine — `api/v1/commissions` (`MLMConquerorGlobalEdition.CommissionEngine/Controllers/CommissionsController.cs:43-44`)

Toda la clase exige `[Authorize]` (JWT RS256 validado con la llave pública, `Program.cs:107-139`). Las de cálculo exigen `CalculoRoles = SuperAdmin,Admin` (`CommissionsController.cs:48`).

| Método | Ruta | Línea | Autorización | Feature |
|---|---|---|---|---|
| GET | `/api/v1/commissions/rules` | `:57` | autenticado | `GetCommissionRules`: tipos con `IsActive = 1` y su categoría, ordenados por categoría y nombre (`Features/GetCommissionRules/GetCommissionRulesHandler.cs:18-24`) |
| GET | `/api/v1/commissions/collection/{collectionId}?page&pageSize` | `:69` | autenticado | `GetCommissionCollection`: ganancias por `PeriodDate` exacto (`yyyy-MM-dd`) o mes (`yyyy-MM`), paginadas por `EarnedDate` desc; formato inválido → `INVALID_COLLECTION_ID` (`Features/GetCommissionCollection/GetCommissionCollectionHandler.cs:20-70`) |
| POST | `/api/v1/commissions/calculate/fast-start-bonus` | `:84` | SuperAdmin, Admin | `CalculateFastStartBonus` |
| POST | `/api/v1/commissions/calculate/daily-residual?periodDate` | `:101` | SuperAdmin, Admin | `CalculateDailyResidual` (solo el día que acaba de cerrar) |
| POST | `/api/v1/commissions/calculate/boost-bonus?periodDate` | `:118` | SuperAdmin, Admin | `CalculateBoostBonus` (semana cerrada; `WEEK_NOT_CLOSED` si no) |
| POST | `/api/v1/commissions/calculate/presidential-bonus?periodDate` | `:134` | SuperAdmin, Admin | `CalculatePresidentialBonus` (solo meses cerrados) |
| POST | `/api/v1/commissions/calculate/matching-bonus?periodDate` | `:150` | SuperAdmin, Admin | `CalculateMatchingBonus` (solo días cerrados) |
| POST | `/api/v1/commissions/calculate/sponsor-bonus` | `:166` | SuperAdmin, Admin | `CalculateSponsorBonus` (ver `comisiones-sponsor-bonus.md`) |
| POST | `/api/v1/commissions/reverse/sponsor-bonus` | `:183` | SuperAdmin, Admin | `ReverseSponsorBonus`: reverso único del alta (ver `comisiones-sponsor-bonus.md`) |
| GET | `/health` | `Program.cs:264` | anónimo | Conexión a la base |
| — | `/hangfire` (o `Hangfire:DashboardPath`) | `Program.cs:204-212` | `HangfireAdminAuthorizationFilter` del BizCenter (`MLMConquerorGlobalEdition.BizCenter/Infrastructure/HangfireAdminAuthorizationFilter.cs:9`): Admin o SuperAdmin; libre solo en Development | Panel de Hangfire |

Códigos de periodo comunes (`MLMConquerorGlobalEdition.CommissionEngine/Features/Comun/ReglasDePeriodo.cs:21-25`): `FUTURE_PERIOD`, `PERIOD_NOT_CLOSED`, `PERIOD_NOT_RECOMPUTABLE` (residual de un día anterior a ayer), `ALREADY_CALCULATED` y `CALCULATION_IN_PROGRESS` (otra corrida tiene el candado del bono, `CandadoDeCalculo`). El Boost usa además `WEEK_NOT_CLOSED` y el residual `AMBIGUOUS_RESIDUAL_TYPES` (dos DTR activos con el mismo `CurrentRank`).

Car y Rank Achievement no tienen ruta de cálculo en este controlador: solo corren por job (Car) o dentro de `DailyResidualJob` (Rank Achievement). La prueba `MLMConquerorGlobalEdition.CommissionEngine.Tests/RolesDeCalculoTests.cs` vigila los roles de estas rutas.

Respuesta común de los cálculos: `CalculationResultResponse` (`MLMConquerorGlobalEdition.CommissionEngine/DTOs/CalculationResultResponse.cs`) con `CommissionType`, `RecordsCreated`, `TotalAmountCalculated`, `PeriodDate`, `BatchId` y `SkippedReasons` (por qué no se pagó). Un `Result.Failure` sale como 400 con `ErrorCode`.

### 3.2 AdminAPI

| Método | Ruta | Archivo:línea | Autorización |
|---|---|---|---|
| GET/POST/PUT/DELETE | `/api/v1/admin/commission-types[/{id}]` (PUT parcial: solo cambia lo que llega; DELETE = `IsActive = false`, no borra) | `MLMConquerorGlobalEdition.AdminAPI/Controllers/CommissionTypesController.cs:14-15`, `:27`, `:49`, `:59`, `:73`, `:91` | SuperAdmin, Admin |
| GET/POST/PUT/DELETE | `/api/v1/admin/commission-categories[/{id}]` | `Controllers/CommissionCategoriesController.cs:12-13` | SuperAdmin, Admin |
| GET | `/api/v1/admin/commissions`, POST `/commissions/grid`, GET `/commissions/stats` | `Controllers/AdminCommissionsController.cs:26`, `:47`, `:65` | SuperAdmin, Admin |
| POST | `/api/v1/admin/commissions` (alta manual, `IsManualEntry = true`) | `:78` | SuperAdmin, Admin |
| DELETE | `/api/v1/admin/commissions/{commissionId}` (cancela si no es Paid ni Cancelled) | `:91` | SuperAdmin, Admin |
| POST | `/api/v1/admin/commissions/pay` (marca Paid sin mover dinero; cuerpo `{ commissionIds: [...], reason }`, motivo de al menos 10 caracteres; `NO_IDS_PROVIDED`, `REASON_REQUIRED`) | `:106-107` | **solo SuperAdmin** |
| POST | `/api/v1/admin/commissions/import-csv` (devuelve 501, no implementado) | `:120` | SuperAdmin, Admin |
| POST | `/api/v1/admin/commissions/fsb-countdown/backfill` (crea los contadores del Fast Start que falten, ver `comisiones-fast-start.md`) | `:133` | SuperAdmin, Admin |
| GET | `/api/v1/admin/members/{memberId}/commissions/...` (summary, history, breakdown, dual-residual, fast-start, boost, car, presidential) | `Controllers/AdminMemberCommissionsController.cs:23-24` y siguientes | SuperAdmin, Admin |
| POST | `/api/v1/admin/members/{memberId}/payout` | `Controllers/AdminPayoutsController.cs:130` | SuperAdmin, Admin, BillingManager |
| varios | `/api/v1/admin/payouts/...` (pending, stats, audit, batches, reconcile, mark-paid, cancel) | `Controllers/AdminPayoutsController.cs:150-380` | SuperAdmin, Admin, BillingManager |
| GET/POST | `/api/v1/admin/ranks/reports/seniority`, `/seniority/grant` (Rank Seniority manual) | `Controllers/AdminRankReportsController.cs:13-14`, `:36`, `:52` | SuperAdmin, Admin |

### 3.3 BizCenter, Billing y SignupAPI

| Método | Ruta | Archivo:línea | Autorización |
|---|---|---|---|
| GET | `/api/v1/bizcenter/commissions[...]` (lista, summary, history, breakdown, dual-residual, fast-start, boost, presidential, car) | `MLMConquerorGlobalEdition.BizCenter/Controllers/CommissionsController.cs:46-47`, `:66-306` | Autenticado; el miembro sale del token (la rama del Car pasa por `IDownlineGuard`) |
| POST | `/api/v1/billing/wallets/payout` | `MLMConquerorGlobalEdition.Billing/Controllers/BillingController.cs:143-144` | `TesoreriaRoles` = SuperAdmin, Admin, BillingManager (`:54-55`) |
| POST | `/api/v1/members/{memberId}/membership/cancel` (dispara el reverso de las comisiones del alta) | `MLMConquerorGlobalEdition.SignupAPI/Controllers/MembershipController.cs:29-30`, `:59` | Autenticado y dueño (ver comentario del controlador) |

## 4. Tablas

### 4.1 `CommissionTypes` (entidad `MLMConquerorGlobalEdition.Domain/Entities/Commission/CommissionType.cs`)

| Columna | Uso |
|---|---|
| `Id` | Fijo; **no cambiar** (los `ReverseId` y constantes del código dependen de él: p. ej. Car = 85 en `MLMConquerorGlobalEdition.Domain/Constants/CarBonus.cs:11`) |
| `CommissionCategoryId` | Categoría (FK a `CommissionCategories`, `Restrict`) |
| `Name`, `Description` | Texto que ven admin y miembro |
| `Amount` | Monto fijo estándar. `ActiveAmount` lo devuelve tal cual (`CommissionType.cs:36`) |
| `AmountPromo` | Monto en promo del Member/Builder cuando la promo del pedido tiene regla de producto para su categoría (`BonoDePatrocinio.Monto`, `MLMConquerorGlobalEdition.Repository/Services/Commissions/BonoDePatrocinio.cs:58-79`); nulo o 0 = monto estándar. También `GetEffectiveAmount(promoActive: true)` (`CommissionType.cs:29-30`) |
| `Percentage` | Porcentaje cuando no hay monto (Presidential 20 %) |
| `PaymentDelayDays` | `PaymentDate = EarnedDate + N días` |
| `IsActive` | **Interruptor único** |
| `IsPaidOnSignup`, `IsSponsorBonus`, `TriggerOrder`, `LevelNo`, `LifeTimeRank`, `CurrentRank`, `ResidualBased`, `ResidualOverCommissionType`, `NewMembers`, `PersonalPoints`, `TeamPoints`, etc. | Filtros con los que cada handler elige "sus" tipos (§6.2) |
| `ReverseId` | Tipo que se usa para la fila negativa al revertir una ganancia ya pagada (0 = sin reverso) |
| `IsRealTime`, `IsPaidOnRenewal` | Existen en la entidad pero ningún cálculo los lee (solo mapeos/DTOs) |

Precisión: `Amount` y `AmountPromo` `decimal(12,2)`, `Percentage` `decimal(10,2)` (`MLMConquerorGlobalEdition.Repository/Configurations/CommissionTypeConfiguration.cs:15-17`).

### 4.2 `CommissionCategories`

Seed en `MLMConquerorGlobalEdition.Repository/Configurations/CommissionCategoryConfiguration.cs:18-27`. Valores en la base local (todas `IsActive = 1`):

| Id | Nombre | Contiene |
|---|---|---|
| 1 | Enrollment Bonuses | Member Bonus (Sponsor Bonus) |
| 2 | Fast Start Bonus | FSB ventanas 1-3 |
| 3 | Dual Team Residuals | Residual diario por rango |
| 4 | Leadership Bonuses | Boost, Presidential, Car |
| 5 | Reversals | Tipos negativos de reverso |
| 6 | Builder Bonus | Builder estándar |
| 7 | Builder Bonus Turbo | Builder Turbo |
| 8 | Deductions | Admin Fee, Token Deduction |
| 9 | Rank Seniority Bonus | Antigüedad por rango (manual desde admin) |
| 10 | Rank Achievement Bonus | Logro de rango |

`CommissionCategories.IsActive` **no la filtra ningún cálculo**; apagar una categoría no apaga sus tipos.

### 4.3 `CommissionEarnings` (entidad `MLMConquerorGlobalEdition.Domain/Entities/Commission/CommissionEarning.cs`)

| Columna | Uso |
|---|---|
| `Id` (string) | Clave |
| `BeneficiaryMemberId` | Quien cobra |
| `SourceMemberId`, `SourceOrderId` | Quién/qué pedido la originó (nulos en comisiones de periodo sin pedido) |
| `CommissionTypeId` | Tipo |
| `Amount` | `decimal(18,4)`; negativo en reversos y en débitos por renovación pagada con comisiones |
| `Status` | §1 |
| `EarnedDate`, `PaymentDate`, `PeriodDate` | Cuándo se ganó, desde cuándo es pagable, a qué periodo pertenece (día, lunes de la semana o día 1 del mes) |
| `RebillDeadline` | Solo en `OnHold` |
| `IsManualEntry`, `CsvImportBatchId`, `Notes` | Alta manual, importación, explicación (la promo aplicada, el reverso, el pedido) |
| `IsDeleted`, `RowVersion` | Borrado lógico (filtro global `!IsDeleted`) y concurrencia |

Índices (`MLMConquerorGlobalEdition.Repository/Configurations/CommissionEarningConfiguration.cs:14-33`):

| Índice | Para qué |
|---|---|
| `(BeneficiaryMemberId, Status)` | Saldos y payout por miembro |
| `PeriodDate` | `collection/{id}` y cálculos por periodo |
| `IX_CommissionEarnings_Status_EarnedDate` (filtrado `IsDeleted = 0`) | Grid del admin |
| **`(SourceOrderId, CommissionTypeId)` ÚNICO** con filtro `SourceOrderId IS NOT NULL` (`:20-21`) | Red de idempotencia: un pedido no puede generar dos ganancias del mismo tipo. Si un cálculo intenta duplicar, el `SaveChanges` falla con violación de índice único |
| `IX_CommissionEarnings_EarnedDate_Beneficiary` | Reporte de ganancias |
| `IX_CommissionEarnings_OnHold_Deadline` (filtrado `Status = 4`) | Barrido de mitades retenidas |

### 4.4 `CommissionPeriodRuns` (marca de periodo calculado)

Entidad `MLMConquerorGlobalEdition.Domain/Entities/Commission/CommissionPeriodRun.cs`. Una fila por `(Bonus, PeriodStart)` con índice único (`MLMConquerorGlobalEdition.Repository/Configurations/Commission/CommissionPeriodRunConfiguration.cs:17`). `Bonus` (`CommissionPeriodRun.cs:12-20`) ∈ `Boost` (lunes de la semana), `Car` y `Presidential` (día 1 del mes), `DailyResidual` y `Matching` (el día; desde 063555f) y `RankAchievement` (el día evaluado; desde 34d64ee); `RecordsCreated`, `TotalAmount`.

Sirve para que un periodo **que ya corrió sin pagar a nadie** no se recalcule en cada barrido. Los handlers consideran un periodo calculado si hay ganancias de sus tipos con ese `PeriodDate` **o** si existe la marca, y devuelven `ALREADY_CALCULATED` (p. ej. `MLMConquerorGlobalEdition.CommissionEngine/Features/CalculateBoostBonus/CalculateBoostBonusHandler.cs:68-75`, `CalculateCarBonusHandler.cs:71-78`, `CalculatePresidentialBonusHandler.cs:92-98`, `CalculateDailyResidualHandler.cs:66-67` y `:283-286`, `CalculateMatchingBonusHandler.cs:75-76`). El residual escribe su marca en el mismo guardado que los pagos, también en un día sin pagos (`CalculateDailyResidualHandler.cs:255-257`); el Matching espera a que exista la marca `DailyResidual` del día (`CalculateMatchingBonusHandler.cs:197-198`); el Rank Achievement usa la suya para saber qué días no se evaluaron (ver `rank-engine.md`). Solo se marca un periodo que ya terminó (prueba `PeriodoCalculadoTests`). Las pantallas la usan para decir "calculado / en curso / sin calcular" (`CommissionsService.cs:703-704`, `:924-925`).

Junto a la marca, Daily Residual, Matching, Presidential y Car toman un **candado por bono** (`CandadoDeCalculo`, `MLMConquerorGlobalEdition.Repository/Services/Commissions/CandadoDeCalculo.cs`, `sp_getapplock` de sesión sobre `comisiones:{Bono}`, sin espera): si el job y la ruta manual, o dos instancias, chocan, la segunda sale con `CALCULATION_IN_PROGRESS` y no paga dos veces (prueba `SqlServerCandadoDeCalculoTests`).

Para **forzar un recálculo** de un periodo hay que borrar sus ganancias de ese periodo **y** su fila en `CommissionPeriodRuns` (solo en local o con aprobación; en producción, nunca sin decidirlo con negocio porque puede haber pagos hechos).

En la base local la tabla está vacía (consulta del 29-nov).

### 4.5 Otras tablas que tocan las comisiones

| Tabla | Entidad | Uso |
|---|---|---|
| `DailyResidualEarnings` | `Domain/Entities/Commission/DailyResidualEarning.cs` | Libro del residual diario; se consolida en una fila de `CommissionEarnings` (job semanal o pago de renovación con comisiones). Ver `daily-residual.md` |
| `DailyPointsSnapshots` | `Domain/Entities/Commission/DailyPointsSnapshot.cs` | Foto diaria de puntos del residual. Ver `daily-residual.md` |
| `CommissionTriggerQueue` | `Domain/Entities/Commission/CommissionTriggerQueue.cs` | Señal de renovación cobrada → disparadores de FSB/Boost (la consume `DownstreamTriggers`, `MLMConquerorGlobalEdition.Billing/Services/Recurring/HighVolume/DownstreamTriggers.cs:105-126`) |
| `MemberCommissionCountDowns` | `Domain/Entities/Commission/MemberCommissionCountDown.cs` | Ventanas del Fast Start. Ver `comisiones-fast-start.md` |
| `PayoutAttempts`, `PayoutAttemptEarnings` | Billing | Intento de pago inmutable y qué ganancias reservó |
| `Wallets`, `MemberWalletApiLogs` | Wallet | Billetera aprobada y preferida del miembro; bitácora de llamadas a la pasarela |
| `CorporatePromos`, `ProductCommissionPromos` | `Domain/Entities/Events/CorporatePromo.cs`, `Domain/Entities/Orders/ProductCommissionPromo.cs` | Multiplicadores y montos de promo (Sponsor/Builder) |
| `GlobalParameters` | — | `DailyResidualConsolidationMinimum` (mínimo para consolidar, por defecto 100; `MLMConquerorGlobalEdition.CommissionEngine/Jobs/DailyResidualConsolidationJob.cs:30-31`) |

## 5. Procesos recurrentes

Todos los cron están en **hora de Nueva York** (`TimeZone = HoraNuevaYork.Zona`, America/New_York con horario de verano) y las fechas de negocio que escriben los cálculos también (`IDateTimeProvider.Now` = `HoraNuevaYork.Ahora`), sin depender de la zona del servidor. La fuente única es `MLMConquerorGlobalEdition.SharedKernel/HoraNuevaYork.cs` (`Zona`, `Ahora`, `Hoy`, `DesdeUtc`, `AUtc`; si el sistema no reconoce "America/New_York" usa "Eastern Standard Time" y, si no hay datos de zonas, una zona propia con la regla de EE. UU. desde 2007). `IDateTimeProvider.UtcNow` sigue siendo UTC real, solo para JWT, protocolos, cookies y cachés. Antes los cron iban en UTC (`TimeZoneInfo.Utc`) y el negocio en la hora del servidor.

Orden nocturno resultante (NY): 00:30 residual del día que cerró + Matching + Rank Achievement → 01:00 Presidential (día 1) → 01:30 Car (día 1) → 02:00 Boost (lunes, la semana que cerró ayer) → 02:30 barrido del Car → 03:00 consolidación del residual (lunes) → 03:30 barrido de rangos (RankEngine). Los periodos cerrados (día, semana, mes) se calculan después de la medianoche de Nueva York del día siguiente al cierre.

### 5.1 CommissionEngine (`MLMConquerorGlobalEdition.CommissionEngine/Program.cs`)

El servidor Hangfire de este servicio solo atiende la cola `commissions` (`:93-95`, `WorkerCount` = `Hangfire:WorkerCount`, por defecto 5). Las clases se registran como scoped (`:66-74`); el residual se registra además con la interfaz `MLMConquerorGlobalEdition.Repository.Jobs.IDailyResidualJob` (`:68`). Al arrancar aplica migraciones pendientes (`:184-188`).

Desde 063555f/34d64ee todos los registros llevan **cola explícita** `QueueName = "commissions"` (no dependen del atributo `[Queue]`), y `daily-residual` se registra con `IDailyResidualJob` de Repository (`:221-226`) para que cualquier planificador de Hangfire que comparta la base pueda cargar su tipo: con la clase del CommissionEngine, otro servicio que tomaba el turno fallaba con `JobLoadException` y el recurrente quedaba envenenado (`Queue = default`, sin `NextExecution`). Los demás recurrentes del motor siguen registrados con la clase concreta: `boost-bonus-sweep` todavía aparece con `JobLoadException` en el Hangfire local y se arregla con el mismo patrón (§11).

**Un error real hace fallar el job** (`Jobs/ResultadoDelJob.cs:26-48`): antes `ErrorHandlingBehavior` convertía la excepción en `INTERNAL_ERROR`, el job solo lo escribía en el log y Hangfire lo daba por bueno. Ahora el job lanza `CalculoFallidoException` (Hangfire lo marca fallido, lo muestra en el panel y lo reintenta; los cálculos son idempotentes por su marca). No lanzan los resultados esperados: `ALREADY_CALCULATED`, el bono apagado (`NO_BOOST_TYPES`, `NO_CAR_BONUS_TYPE`, `NO_PRESIDENTIAL_TYPES`) y, en Presidential y Car, `CALCULATION_IN_PROGRESS`. Prueba `Jobs/JobsQueFallanTests.cs`; registro de colas en `Jobs/RegistroDeLosJobsTests.cs`.

| Job (id) | Clase | Cron (America/New_York) | Línea | Qué hace | Idempotencia |
|---|---|---|---|---|---|
| `daily-residual` | `Jobs/DailyResidualJob.cs` (vía `IDailyResidualJob`) | `30 0 * * *` (00:30) | `:221-226` | Residual diario del día que cerró (ayer NY), luego Matching y Rank Achievement del mismo día, en ese orden; el día va explícito a los tres | Marcas `DailyResidual`, `Matching`, `RankAchievement` y candado; ver `daily-residual.md`, `comisiones-matching.md`, `rank-engine.md` |
| `boost-bonus` | `Jobs/BoostBonusJob.cs` | `0 2 * * 1` (lunes 02:00) | `:228-232` | La semana lunes-domingo que cerró ayer | `ALREADY_CALCULATED` por ganancias o marca |
| `boost-bonus-sweep` | `Jobs/BoostBonusSweepJob.cs` | `*/5 * * * *` | `:234-238` | Reintenta las 4 semanas completas anteriores (`LookbackWeeks = 4`, `:22`) | Igual; `[DisableConcurrentExecution(600)]` |
| `presidential-bonus` | `Jobs/PresidentialBonusJob.cs` | `0 1 1 * *` (día 1, 01:00) | `:240-244` | Mes que cerró | Marca `Presidential` y candado |
| `car-bonus` | `Jobs/CarBonusJob.cs` | `30 1 1 * *` (día 1, 01:30) | `:246-250` | Mes que cerró | Marca `Car` y candado |
| `car-bonus-sweep` | `Jobs/CarBonusSweepJob.cs` | `30 2 * * *` (02:30) | `:252-256` | Solo recupera el mes anterior (`LookbackMonths = 1`, `:21`) | `[DisableConcurrentExecution(3600)]` |
| `daily-residual-consolidation` | `Jobs/DailyResidualConsolidationJob.cs` | `0 3 * * 1` (lunes 03:00, después del residual del domingo) | `:258-262` | Consolida residuales pendientes ≥ mínimo en una ganancia del DTR del rango más bajo (`TiposDelResidual`, nunca un Matching); sin DTR falla con mensaje claro | Marca las filas consolidadas como Paid |

### 5.2 SignupAPI (`MLMConquerorGlobalEdition.SignupAPI/Program.cs`, cola `signups`)

| Job | Cron (America/New_York) | Línea | Qué hace |
|---|---|---|---|
| `process-scheduled-cancellations` | `0 1 * * *` (01:00) | `:450-454` | Cancela membresías con fecha de cancelación de hoy o antes (NY) y revierte las comisiones del alta si su cobro fue hace 14 días o menos (`SignupCommissionReversal`) |
| `fsb-sweep` (`FastStartBonusSweepJob`) | `*/5 * * * *` | `:456-460` | Recupera Fast Start (ver `comisiones-fast-start.md`) |
| `builder-bonus-sweep` | `*/10 * * * *` | `:468-472` | Recupera Member Bonus y Builder de los **pedidos de alta** (`PedidosDeAlta`) `Completed` de los últimos 7 días con la regla única `BonoDePatrocinio` (ver `comisiones-sponsor-bonus.md`) |

Todos llevan `QueueName = "signups"`. Aun así, `fsb-sweep` y `builder-bonus-sweep` (y `contest-points-sweep` y `entrax-signup-sweep`) aparecen con `JobLoadException` en el Hangfire local porque otro servicio que comparte la base toma el turno del planificador y no conoce la clase del SignupAPI; pendiente de pasarlos a una interfaz de Repository como `IDailyResidualJob` (§11).

### 5.3 Billing (`MLMConquerorGlobalEdition.Billing/Program.cs`)

| Job | Cron (America/New_York) | Línea | Qué hace |
|---|---|---|---|
| `commission-payout` | **desregistrado a propósito** | `:415` (`RemoveIfExists`) y `:416-420` (comentado, viernes 08:00 NY si se reactiva) | `CommissionPayoutJob` (`Jobs/CommissionPayoutJob.cs`) sigue registrado como servicio (`:139`) para correrlo a mano. Decisión de negocio: `PaymentDate` es informativa y el pago es manual |
| `rebill-hold-sweep` | `15 * * * *` | `:372-376` | Libera (`OnHold → Pending`) o cancela mitades retenidas (`RebillHoldResolver`); cola explícita `billing` desde 063555f |
| `payout-reconciliation` | `*/30 * * * *` | `:378-382` | Resuelve intentos de pago colgados en Pending preguntando a la pasarela (sin `QueueName`; aparece con `JobLoadException` en el Hangfire local, §11) |
| `deferred-payout-accounts` | `*/15 * * * *` | `:387-391` | Cuentas de payout diferidas (sin `QueueName`; mismo síntoma) |

## 6. Reglas de negocio y parámetros

### 6.1 Encender o apagar una comisión

- **Dónde:** `CommissionTypes.IsActive` del tipo (o de todos los tipos de la comisión).
- **Cómo:** pantalla `/admin/config/commission-types` → `PUT /api/v1/admin/commission-types/{id}`. El PUT es **parcial** (desde 063555f): solo cambia los campos que llegan en el cuerpo (`MLMConquerorGlobalEdition.AdminAPI/DTOs/Commissions/UpdateCommissionTypeDto.cs:14-57`, `Mappings/AdminMappingExtensions.cs:340-373`); `Description`, `Amount` y `AmountPromo` cuentan si vinieron aunque sea con `null` (así `{ "amountPromo": null }` termina una promo). Sirve para reactivar un tipo con `{ "isActive": true }`. La pantalla manda siempre todos los campos, incluidos `LifeTimeRank`, `CurrentRank`, `ResidualOverCommissionType` y `ResidualPercentage` (antes guardar el Presidential le ponía `LifeTimeRank = 0` y guardar un Matching lo apagaba). `IsSponsorBonus` **no** se edita desde ahí. `DELETE` solo pone `IsActive = false`.
- **Validación:** POST y PUT rechazan dos DTR activos con el mismo `CurrentRank` (`AMBIGUOUS_RESIDUAL_TYPES`, `TiposDelResidual.ConflictoAlGuardarAsync`, `CommissionTypesController.cs:65-66` y `:83-84`).
- **Efecto:** inmediato en el siguiente cálculo; los handlers leen la base en cada corrida (no hay caché de tipos en los motores; AdminAPI borra `CacheKeys.CommissionTypes` al guardar).
- Apagar un tipo de **reverso** (29-32, 41-46) hace que el reverso de una ganancia ya pagada no cree el contra-asiento (`SignupCommissionReversal` lo anota en `Skipped` y la ruta manual lo devuelve en `SkippedReasons`).

### 6.2 Cómo elige cada cálculo sus tipos

| Comisión | Filtro sobre `CommissionTypes` | Archivo:línea |
|---|---|---|
| Member Bonus (Sponsor): alta, barrido y ruta manual | `IsActive && IsSponsorBonus`, categoría 1 y `LevelNo = nivel del pedido` (el de menor Id si hubiera dos) | `MLMConquerorGlobalEdition.Repository/Services/Commissions/BonoDePatrocinio.cs:54-55`, `:99-102` |
| Builder: alta, barrido y ruta manual | igual, categorías 6 y 7, el de mayor `LifeTimeRank <= rango de por vida` del upline | `BonoDePatrocinio.cs:115-120` |
| Fast Start (alta, barrido, relleno y motor) | `IsActive && IsPaidOnSignup && !IsSponsorBonus && TriggerOrder 1-3` | `MLMConquerorGlobalEdition.Repository/Services/Commissions/FastStartReglas.cs:206-208` |
| Daily Residual | DTR: `ResidualBased && !IsPaidOnSignup && ResidualOverCommissionType = 0` (los Matching no cuentan), activos; uno por `CurrentRank` | `MLMConquerorGlobalEdition.Repository/Services/Commissions/TiposDelResidual.cs:22`, `Features/CalculateDailyResidual/CalculateDailyResidualHandler.cs:76-82` |
| Matching | `IsActive && ResidualBased && ResidualOverCommissionType > 0` | `Features/CalculateMatchingBonus/CalculateMatchingBonusHandler.cs:54` |
| Boost | `IsActive && !IsPaidOnSignup && !ResidualBased && !IsSponsorBonus && TriggerOrder > 0` | `Features/CalculateBoostBonus/CalculateBoostBonusHandler.cs:55` |
| Presidential | `IsActive && CommissionCategoryId = 4 && Percentage > 0 && LifeTimeRank > 0 && !IsPaidOnSignup` | `Features/CalculatePresidentialBonus/CalculatePresidentialBonusHandler.cs:71` |
| Car | `Id = 85 && IsActive && CommissionCategoryId = 4` | `Features/CalculateCarBonus/CalculateCarBonusHandler.cs:20`, `:51` (Id en `Domain/Constants/CarBonus.cs:11`) |
| Rank Achievement | `IsActive && CommissionCategoryId = 10 && LifeTimeRank > 0` | `Features/EvaluateRankAchievements/EvaluateRankAchievementsHandler.cs:105` |

Consecuencia: cambiar banderas (`IsPaidOnSignup`, `ResidualBased`, `TriggerOrder`...) de un tipo puede hacer que **otro** cálculo lo tome. Antes de tocar una bandera, revisar esta tabla.

### 6.3 Valores actuales (base LOCAL, `SELECT` del 29-nov-2026)

| Ids | Tipo | Monto | Demora (días) | Activo | Notas |
|---|---|---|---|---|---|
| 1, 2, 3 | Member Bonus VIP / Elite / Turbo | 20 / 40 / 40 | 4 | Sí | `LevelNo` 2/3/4, `ReverseId` 29/30/31 |
| 4, 5, 6 | Fast Start ventanas 1-3 | 150 | 4 | Sí | `TriggerOrder` 1/2/3 |
| 7-25 | DTR Silver … Black Royal | 4 … 15 000 por día | 4 | Sí | `ResidualBased` |
| 26, 27 | Boost Gold / Platinum | 600 / 1 200 | 15 | Sí | `TriggerOrder` 1/2, `LifeTimeRank` 2/3 |
| 28 | Presidential | 20 % | 15 | Sí | `LifeTimeRank` 5 |
| 29-32 | Reversos Member VIP/Elite/Turbo, FSB | — | 0 | Sí | Categoría 5 |
| 33, 34 | Builder VIP / Elite | 25 / 60 | 4 | Sí | `ReverseId` 41/42 |
| 35, 36, 37 | Builder Turbo, Builder Turbo VIP, Builder Turbo Elite | 120 / 30 / 80 | 4 | **No** | |
| 38 | Builder Turbo – Turbo | 60 | 4 | Sí | `ReverseId` 46 |
| 39, 40 | Admin Fee 5 %, Token Deduction 1 | — | 0 | Sí | No encontré código de cálculo que los lea por Id |
| 41-46 | Reversos Builder | — | 0 | Sí | |
| 47-65 | Builder Elite por rango (Silver … Black Royal) | 10 … 125 | 4 | Sí | `LevelNo` 3, `ReverseId` 0 |
| 66-84 | Builder Turbo por rango | 10 … 125 | 4 | Sí | `LevelNo` 4, `ReverseId` 0 |
| 85 | Car | 500 | 15 | Sí | |
| 86-104 | Rank Seniority por rango | 100 | 0 | Sí | Se otorga a mano desde admin |
| 105-123 | Rank Achievement por rango | 0,00 en el tipo | 0 | Sí | El monto vive en otro sitio; ver `rank-engine.md` |

No hay ningún tipo con `ResidualOverCommissionType > 0` en local, así que el Matching no tiene tipos que pagar ahí.

**El seed no es la verdad.** `CommissionTypeSeedConfiguration.cs` (`MLMConquerorGlobalEdition.Repository/Configurations/`) tiene los valores iniciales, pero la base ya difiere: p. ej. el seed pone `PaymentDelayDays = 0` al Fast Start y la base tiene 4; el seed deja activos los tipos 35-37 y la base no; los nombres usan guion largo en el seed y guion corto en la base. La descripción sembrada del tipo 3 (Member Bonus Turbo) todavía dice "combined $80" (`CommissionTypeSeedConfiguration.cs:169-176`, con un comentario que lo advierte), aunque la regla vigente paga $40; cambiarla requiere migración y queda abierto (§11). Para saber el valor vigente, consultar la base: `SELECT * FROM CommissionTypes ORDER BY Id`. Cambiar el seed genera una migración que **sobrescribe** la fila en todas las bases al aplicarse: no se usa para ajustar montos.

### 6.4 Montos y promociones

- Monto: `Amount` si existe; si no, `Percentage × base / 100` redondeado a 2 decimales.
- Promos del Member/Builder: **una sola regla** en las tres vías (alta, barrido y ruta manual) desde 98bd329, anclada en la fecha del pedido de alta (`Orders.OrderDate`): si la promo que cubre esa fecha tiene regla de producto (`ProductCommissionPromos`) con el disparador de la categoría para un producto del pedido, se paga `AmountPromo` (nulo o 0 = monto estándar, nunca 0); si no, el multiplicador de la promo corporativa (`SponsorBonusMultiplier` para la categoría 1, `BuilderBonusMultiplier` para 6 y 7) cuando es > 1. Entre varias promos gana la de inicio más reciente que afecte al pedido (`BonoDePatrocinio.cs:58-79`, `:169-220`). Detalle en `comisiones-sponsor-bonus.md`.

### 6.5 Pago (payout)

`PayoutOrchestrator.ExecutePayoutAsync` (`MLMConquerorGlobalEdition.Billing/Services/Payout/PayoutOrchestrator.cs:54`):

1. Toma la billetera `Approved` del miembro, la preferida primero; sin billetera → `NO_PAYOUT_WALLET`; sin identificador → `NO_PAYOUT_ACCOUNT` (`:59-69`).
2. Con el candado de fondos del miembro (`IMemberFundsGate`), lee las ganancias `Pending` con `PaymentDate <= processDate` **o** `Amount < 0`, que no estén reservadas por otro intento no fallido (`:86-98`). Candado ocupado → `MEMBER_FUNDS_BUSY`.
3. **Suma neta ≤ 0** (los negativos pesan igual o más que lo ganado): no desembolsa, no crea intento ni reserva nada, lo registra con `LogWarning` y devuelve `Outcome = Pending` con `GatewayErrorCode = NON_POSITIVE_NET` (`:108-119`, constante en `:34`). Las ganancias siguen `Pending` y entran en el siguiente payout (desde 063555f; prueba en `PayoutOrchestratorTests`).
4. Crea `PayoutAttempt` (monto = suma) y una `PayoutAttemptEarning` por ganancia (`:124` y siguientes).
5. Valida/suscribe la cuenta en la pasarela y desembolsa (`DisburseAsync`, `:187`). Si falla: el intento queda `Failed` y las ganancias siguen `Pending` (se liberan al no estar reservadas por un intento no fallido).
6. Éxito: `FinalizeSuccessAsync` marca las ganancias `Paid` y emite recibo (`:195`, definido en `:204`).

Quién lo llama: `POST /api/v1/admin/members/{memberId}/payout` con `ProcessDate` opcional (por defecto la hora de Nueva York, `AdminPayoutsController.cs:138`), `POST /api/v1/billing/wallets/payout` (fecha = ahora, `MLMConquerorGlobalEdition.Billing/Features/Payout/PayoutHandler.cs:24`), `CommissionPayoutJob` si se lanza a mano, y la conciliación de lotes (`PayoutReconciliationService.cs:75`).

Otras vías que dejan `Paid`: `POST /api/v1/admin/commissions/pay` (`MLMConquerorGlobalEdition.AdminAPI/Features/Commissions/PayCommissions/PayCommissionsHandler.cs:38-83`: pone `Paid` y `PaymentDate = ahora` **sin mover dinero**; solo SuperAdmin, motivo obligatorio de al menos 10 caracteres y una fila de `AuditTracking` por comisión con acción `MarkedPaidWithoutPayout`, estado anterior, monto y motivo, en el mismo guardado), la consolidación del residual (`DailyResidualConsolidationJob.cs:201` y `:220`, sobre `DailyResidualEarnings`) y la renovación pagada con comisiones (`CommissionBalanceService.cs:110`; además crea un débito negativo `Pending`, `:143-160`).

### 6.6 Reversos

**Reverso único del alta** (desde 23ce3cb): `SignupCommissionReversal` (`MLMConquerorGlobalEdition.Repository/Services/Commissions/SignupCommissionReversal.cs:55`) es la única lógica que revierte lo que generó un alta, la usen el servicio que la use. Solo actúa si el cobro del alta fue hace **14 días o menos** (`WindowDays`, `:58`; `IsWithinWindow`, `:77`); después no se revierte nada.

- **Pedido del alta:** el primer pedido del miembro por `OrderDate`, `CreationDate` e `Id` (`FindSignupOrderAsync`, `:84-88`), no el `LastOrderId` de la suscripción, que pisa cada renovación. Si el disparador trae un pedido (devolución, contracargo, ruta manual) y no es ese, no hace nada (`NotSignupOrder`).
- **Fecha del cobro** (`ChargedAtAsync`, `:95-116`): la activación `Pending → Active` de la suscripción (`MembershipStatusHistories`); si no hay, el primer pago cobrado del pedido que no creó el webhook; si tampoco, `OrderDate`.
- **Qué revierte** (`:155-227`): Member Bonus y Builder de todos los niveles (también los tipos por rango 47-84 con `ReverseId = 0`), el Fast Start en el que contó el miembro (primera mitad y todas sus partes retenidas) y, del Boost, la parte retenida del miembro y el bono entero si sin él ya no se llega a la meta del nivel pagado.
- **Cómo** (`:239-332`): `Pending` u `OnHold` → `Cancelled` en sitio con la marca `[signup-reversal]` en `Notes`; `Paid` → contra-asiento negativo `Pending` con el tipo de `ReverseId` si está activo (con el pedido, salvo choque con el índice único), o del mismo tipo y sin pedido si `ReverseId = 0`; un tipo de reverso apagado no crea el contra-asiento y lo anota en `Skipped`. Idempotente: lo cancelado no se toca, el contra-asiento cita `earning {Id}` y no se repite, y reconoce los reversos anteriores por pedido y tipo de reverso.
- **No guarda:** guarda quien llama, en el mismo guardado que la cancelación o el cambio de estado.

| Disparador | Dónde llama a `SignupCommissionReversal` |
|---|---|
| Cancelación de membresía por el miembro con efecto hoy | `MLMConquerorGlobalEdition.SignupAPI/Features/Membership/Commands/CancelMembership/CancelMembershipHandler.cs:76-77` |
| Cancelación programada que vence (job 01:00 NY) | `MLMConquerorGlobalEdition.SignupAPI/Jobs/ProcessScheduledCancellationsJob.cs:144-146` |
| Devolución **total** desde el admin, si el pedido es el del alta | `MLMConquerorGlobalEdition.Billing/Features/Refund/RefundHandler.cs:133-135` (bajo el candado de puntos del miembro, junto con la cancelación de la suscripción) |
| Devolución o contracargo **total** avisados por la pasarela, si el pedido es el del alta | `MLMConquerorGlobalEdition.SharedAPICenter/Features/ProcessRefundWebhook/ProcessRefundWebhookHandler.cs:103-105` |
| Suspensión o terminación desde el admin (no al volver a Active) | `MLMConquerorGlobalEdition.AdminAPI/Features/Members/UpdateMemberStatus/UpdateMemberStatusHandler.cs:159-164` |
| Manual (`POST /api/v1/commissions/reverse/sponsor-bonus`) | `MLMConquerorGlobalEdition.CommissionEngine/Features/ReverseSponsorBonus/ReverseSponsorBonusHandler.cs:47-48` |

Otros reversos fuera del alta:

| Disparador | Qué revierte | Dónde |
|---|---|---|
| Admin cancela una ganancia | Esa ganancia (si no está Paid) | `MLMConquerorGlobalEdition.AdminAPI/Features/Commissions/CancelCommission/CancelCommissionHandler.cs:26-46` |
| Mitad retenida sin recompra | La segunda mitad `OnHold` | `RebillHoldSweepJob` / `RebillHoldResolver` |

Regla común del contra-asiento: fila nueva con `Amount` negativo en `Pending`, que el siguiente payout descuenta (entra aunque su `PaymentDate` no haya llegado). Una devolución parcial no cancela la membresía ni revierte comisiones.

## 7. Dónde revisar si hay un error

| Síntoma | Dónde mirar |
|---|---|
| Una comisión no se calcula nunca | `SELECT Id, Name, IsActive FROM CommissionTypes` (¿activo?); filtros de §6.2; `SkippedReasons` de la respuesta de la ruta `calculate/*`; logs del job en el panel Hangfire del servicio que corresponde |
| Un job no corre | Panel `/hangfire` del servicio (Admin o SuperAdmin): ¿existe el recurrente?, ¿cola correcta? (CommissionEngine solo atiende `commissions`, `Program.cs:95`; SignupAPI `signups`); cron en hora de Nueva York (`HoraNuevaYork.Zona`). Si el recurrente muestra `JobLoadException`, `Queue = default` o `NextExecution` vacío, otro servicio que comparte la base tomó el turno y no conoce la clase: hay que registrarlo con una interfaz de Repository (como `IDailyResidualJob`) y cola explícita, y limpiar el registro envenenado tras desplegar (SQL en `rank-engine.md`) |
| Un job aparece fallido en Hangfire | Es a propósito si el cálculo dio un error real (`CalculoFallidoException`, `Jobs/ResultadoDelJob.cs`); el mensaje trae el código. Hangfire lo reintenta |
| La ruta `calculate/*` devuelve `CALCULATION_IN_PROGRESS` | Otra corrida del mismo bono tiene el candado (`CandadoDeCalculo`): esperar a que termine el job o la otra instancia |
| Un periodo no se recalcula aunque cambié datos | `SELECT * FROM CommissionPeriodRuns WHERE Bonus = '...'` (Boost, Car, Presidential, DailyResidual, Matching, RankAchievement) y ganancias con ese `PeriodDate`: el handler devuelve `ALREADY_CALCULATED` |
| Error al guardar con "duplicate key" en `IX_CommissionEarnings_SourceOrderId_CommissionTypeId` | Dos cálculos intentaron el mismo `(SourceOrderId, CommissionTypeId)`; buscar `SELECT * FROM CommissionEarnings WHERE SourceOrderId = '...'` |
| Monto inesperado | `CommissionTypes.Amount/AmountPromo/Percentage` del tipo; `Notes` de la ganancia (anota la promo); `CorporatePromos` y `ProductCommissionPromos` activos en la fecha |
| `PaymentDate` inesperada | `CommissionTypes.PaymentDelayDays` al momento del cálculo (no se recalcula después) |
| El miembro no ve una comisión en BizCenter | Que `BeneficiaryMemberId` sea su `MemberId`; `IsDeleted = 0`; la lista agrupa por fechas (`CommissionsService.cs:58-123`) |
| Payout no paga nada | `Wallets` del miembro (`Status = Approved`, `AccountIdentifier`); ganancias `Pending` con `PaymentDate <= fecha`; `PayoutAttemptEarnings` de intentos no fallidos que las reservan; `MemberWalletApiLogs`; si la respuesta trae `NON_POSITIVE_NET`, los negativos (reversos, débitos) pesan igual o más que lo ganado y se espera a que lo ganado los supere |
| Una comisión pagada sin payout | `SELECT * FROM AuditTracking WHERE EntityName = 'CommissionEarning' AND Action = 'MarkedPaidWithoutPayout'` (quién, cuándo, motivo) |
| Payout quedó en Pending | `PayoutReconciliationJob` cada 30 min; `/admin/billing/payout-audit` |
| Una ganancia del alta no se revirtió | Cobro del alta hace más de 14 días (activación `Pending → Active` en `MembershipStatusHistories`, o primer pago cobrado, o `OrderDate`); el pedido de la devolución no es el primero del miembro; la devolución fue parcial; tipo de reverso inactivo (la ruta manual lo devuelve en `SkippedReasons`); volver a Active no devuelve nada. Las filas revertidas llevan `[signup-reversal]` en `Notes` |
| Mitad retenida no se libera | `RebillDeadline`, `RebillHoldSweepJob` cada hora en Billing |

Consultas útiles (solo lectura):

```sql
-- Ganancias de un pedido con su tipo
SELECT e.Id, e.CommissionTypeId, t.Name, e.BeneficiaryMemberId, e.Amount, e.Status, e.EarnedDate, e.PaymentDate, e.Notes
FROM CommissionEarnings e JOIN CommissionTypes t ON t.Id = e.CommissionTypeId
WHERE e.SourceOrderId = @orderId;

-- Saldo pendiente de un miembro
SELECT Status, COUNT(*), SUM(Amount) FROM CommissionEarnings
WHERE BeneficiaryMemberId = @memberId AND IsDeleted = 0 GROUP BY Status;
```

## 8. Dónde modificar

| Quiero cambiar | Dónde | Pruebas a correr |
|---|---|---|
| Encender/apagar una comisión | `CommissionTypes.IsActive` (pantalla de tipos) | Ninguna de código; verificar con la ruta `calculate/*` o el job |
| Monto, porcentaje o demora | `CommissionTypes.Amount` / `Percentage` / `PaymentDelayDays` (pantalla de tipos) | — |
| Horario o cola de un job del motor | `MLMConquerorGlobalEdition.CommissionEngine/Program.cs:221-262` (cron en `HoraNuevaYork.Zona`, `QueueName = "commissions"`) | `PeriodoCalculadoTests` si cambia qué periodo calcula el job; `DailyResidualJobTests` para el día del residual; `RegistroDeLosJobsTests` |
| Qué resultados hacen fallar un job | `MLMConquerorGlobalEdition.CommissionEngine/Jobs/ResultadoDelJob.cs:29-36` y el segundo argumento de `EsError` en cada job | `Jobs/JobsQueFallanTests.cs` |
| Qué periodo acepta cada cálculo | `MLMConquerorGlobalEdition.CommissionEngine/Features/Comun/ReglasDePeriodo.cs` | Pruebas del handler de cada bono |
| Arreglar un recurrente con `JobLoadException` | Interfaz en `MLMConquerorGlobalEdition.Repository/Jobs/` (como `IDailyResidualJob`), registro con esa interfaz y `QueueName` explícito en el `Program.cs` del servicio; después limpiar el registro envenenado | `RegistroDeLosJobsTests` (patrón) |
| Ventana de recuperación de barridos | `BoostBonusSweepJob.cs:22`, `CarBonusSweepJob.cs:21`, `BuilderBonusSweepJob.cs:27` | `BoostBonusSweepJobTests`, `BuilderBonusSoloCalificadosTests` |
| Encender el payout automático | `MLMConquerorGlobalEdition.Billing/Program.cs:415-420` (requiere decisión de negocio) | Billing.Tests de payout |
| Regla del payout (qué ganancias entran, neto ≤ 0) | `PayoutOrchestrator.cs:90-119` | `PayoutOrchestratorTests` |
| Marcar pagada sin payout (rol, motivo, auditoría) | `AdminCommissionsController.cs:106-107`, `PayCommissionsHandler.cs` | `PayCommissionsHandlerTests` |
| Ventana de 14 días, qué revierte y cómo | Un solo sitio: `SignupCommissionReversal.cs` (`WindowDays`, `:58`) | `SignupCommissionReversalTests`, `CancelMembershipHandlerTests`, `CancelacionProgramadaRevierteComisionesDelAltaTests`, `DevolucionRevierteComisionesDelAltaTests`, `DevolucionDeLaPasarelaRevierteComisionesDelAltaTests`, `SuspensionYTerminacionRevierteComisionesDelAltaTests`, `ReverseSponsorBonusHandlerTests` |
| Edición de tipos desde el admin | `UpdateCommissionTypeDto.cs`, `AdminMappingExtensions.cs:340-373`, `AdminCommissionTypes.razor` | `CommissionTypesControllerTests` |
| Nuevo tipo de comisión | Fila en `CommissionTypes` (admin o migración con seed) + filtro en el handler que lo pagará; revisar §6.2 para no colisionar | Pruebas del handler |
| Lo que muestran las pantallas | `MLMConquerorGlobalEdition.Repository/Services/Commissions/CommissionsService.cs` y `SharedComponents/Components/Commissions/*` | `MLMConquerorGlobalEdition.BizCenter.Tests` (p. ej. `Reportes/CommissionsServiceRelojTests.cs`) |

## 9. Pruebas

| Proyecto | Archivos relevantes |
|---|---|
| `MLMConquerorGlobalEdition.CommissionEngine.Tests` | `Features/Calculate*HandlerTests.cs` (uno por comisión), `Features/SponsorBonusReglaUnicaTests.cs`, `GetCommissionCollectionHandlerTests.cs`, `GetCommissionRulesHandlerTests.cs`, `PeriodoCalculadoTests.cs` (marca de periodo), `BoostBonusSweepJobTests.cs`, `Jobs/DailyResidualJobTests.cs` (día que calcula el job nocturno), `Jobs/JobsQueFallanTests.cs` (error real hace fallar el job), `Jobs/RegistroDeLosJobsTests.cs` (colas explícitas), `DailyResidualConsolidationJobTests.cs`, `RebillHoldResolverTests.cs`, `EvaluateRankAchievementsHandlerTests.cs`, `DatosDelPeriodoTests.cs`, `SqlServerVaciarAntesDeLeerTests.cs`, `SqlServerCandadoDeCalculoTests.cs`, `RolesDeCalculoTests.cs` |
| `MLMConquerorGlobalEdition.Signups.Tests` | `Services/SponsorBonusServiceTests.cs`, `Services/BonoDePatrocinioReglaUnicaTests.cs`, `Services/BuilderBonusSoloCalificadosTests.cs`, `Services/SignupCommissionReversalTests.cs`, `Services/FastStartBonusServiceTests.cs`, `Jobs/FastStartBonusSweepJobTests.cs`, `Jobs/FastStartReglaUnicaTests.cs`, `Jobs/CancelacionProgramadaRevierteComisionesDelAltaTests.cs`, `Features/Membership/CancelMembershipHandlerTests.cs`, `Webhooks/DevolucionDeLaPasarelaRevierteComisionesDelAltaTests.cs` |
| `MLMConquerorGlobalEdition.AdminAPI.Tests` | `Features/Commissions/CreateCommissionHandlerTests.cs`, `GetAdminCommissionsHandlerTests.cs`, `Features/Commissions/PayCommissionsHandlerTests.cs`, `Controllers/CommissionTypesControllerTests.cs`, `Features/Members/SuspensionYTerminacionRevierteComisionesDelAltaTests.cs`, `Features/CorporatePromos/CorporatePromosHandlerTests.cs` |
| `MLMConquerorGlobalEdition.Billing.Tests` | Payout (`Services/PayoutOrchestratorTests.cs`, incluye neto ≤ 0), devolución (`Features/DevolucionRevierteComisionesDelAltaTests.cs`) y cobro recurrente |
| `MLMConquerorGlobalEdition.Domain.Tests` | `HoraNuevaYorkTests.cs` (hora de Nueva York, horario de verano, cambio de mes distinto al de UTC, zona de respaldo) |

La mayoría usa EF InMemory (`MLMConquerorGlobalEdition.CommissionEngine.Tests/Helpers/InMemoryDbHelper.cs`). Las marcadas `[SqlServerFact]` usan la base local (o `MLM_TEST_SQLSERVER`) y se marcan **saltadas** si no hay SQL Server; el helper se comparte desde `MLMConquerorGlobalEdition.BizCenter.Tests/Reportes/SqlServerReportes.cs` (enlazado en el `.csproj` de CommissionEngine.Tests, línea 35).

```bash
dotnet test MLMConquerorGlobalEdition.CommissionEngine.Tests
dotnet test MLMConquerorGlobalEdition.Signups.Tests --filter "FullyQualifiedName~SponsorBonus|FullyQualifiedName~BuilderBonus"
dotnet test MLMConquerorGlobalEdition.CommissionEngine.Tests --filter "FullyQualifiedName~PeriodoCalculado"
```

**Emulador** `MLMConquerorGlobalEdition.EmulacionRecompra` (herramienta interna): usa el código real de los handlers dentro de una transacción que **se deshace al final** (`Program.cs:63`, `:586-593`). Opciones en la cabecera (`Program.cs:23-47`): `--medir`, `--medir-barridos` (Boost, Car y Presidential dos veces; la segunda debe salir por la marca), `--medir-pantallas`, `--medir-foto`, `--boost-semanas`, `--rangos`, `--escala` (lee la base de escala, solo con la transacción que se deshace). Excepción: `--guardar` confirma los cambios en la base **local** (no se permite con `--escala`, `:54-58`). Desde 063555f mide con relojes de cierre de periodo (el cálculo ve "ahora" después del cierre del día, la semana o el mes que mide, como el job). No cubre Sponsor/Builder.

```bash
dotnet run --project MLMConquerorGlobalEdition.EmulacionRecompra -- --medir-barridos
```

## 10. Índice de tipos de comisión

| Comisión | Tipos (Id) | Quién calcula | Documento |
|---|---|---|---|
| Sponsor Bonus (Member Bonus) | 1-3; reversos 29-31 | Regla única `BonoDePatrocinio` (Repository): SignupAPI `SponsorBonusService` + `BuilderBonusSweepJob`; ruta manual del CommissionEngine | [comisiones-sponsor-bonus.md](comisiones-sponsor-bonus.md) |
| Fast Start Bonus | 4-6; reverso 32 | Regla única `FastStartReglas` (Repository): SignupAPI `FastStartBonusService` + `FastStartBonusSweepJob`; CommissionEngine `CalculateFastStartBonus`; relleno del admin | [comisiones-fast-start.md](comisiones-fast-start.md) |
| Builder Bonus y Builder Turbo | 33-38, 47-84; reversos 41-46 | Regla única `BonoDePatrocinio`: SignupAPI `SponsorBonusService` + `BuilderBonusSweepJob`; ruta manual del CommissionEngine | [comisiones-fast-start.md](comisiones-fast-start.md) |
| Boost Bonus | 26-27 | CommissionEngine `CalculateBoostBonus` | [comisiones-boost.md](comisiones-boost.md) |
| Car Bonus | 85 | CommissionEngine `CalculateCarBonus` | [comisiones-car.md](comisiones-car.md) |
| Presidential Bonus | 28 | CommissionEngine `CalculatePresidentialBonus` | [comisiones-presidential.md](comisiones-presidential.md) |
| Matching Bonus | tipos con `ResidualOverCommissionType > 0` (ninguno en local) | CommissionEngine `CalculateMatchingBonus` | [comisiones-matching.md](comisiones-matching.md) |
| Rank Achievement Bonus | 105-123 | CommissionEngine `EvaluateRankAchievements` | [rank-engine.md](rank-engine.md) |
| Daily Residual (Dual Team Residual) | 7-25 | CommissionEngine `CalculateDailyResidual` + consolidación | [daily-residual.md](daily-residual.md) |
| Rank Seniority Bonus | 86-104 | AdminAPI `GrantRankSeniorityBonus` (manual) | Sin documento asignado |
| Admin Fee, Token Deduction | 39-40 | No encontré cálculo que los use; la comisión administrativa del pago está en la configuración de pasarelas (`AdminPayoutsController.cs:73-75`) | Sin documento asignado |

## 11. Dudas y riesgos abiertos

1. **Devoluciones, contracargos y suspensión/terminación desde admin no revertían comisiones.** **CORREGIDO (29-nov-2026, commit 23ce3cb):** todos pasan por `SignupCommissionReversal` y revierten las comisiones del alta si el cobro fue hace 14 días o menos (§6.6).
2. **Builder por rango (47-84) tiene `ReverseId = 0`**: si ya se pagó, el reverso lo saltaba en silencio. **CORREGIDO (29-nov-2026, commit 23ce3cb):** recibe un contra-asiento negativo del mismo tipo y sin pedido.
3. **Cron en UTC, negocio en hora de servidor.** **CORREGIDO (29-nov-2026, commit 2f367af):** crons y fechas de negocio van en hora de Nueva York desde `HoraNuevaYork` y no dependen de la zona del servidor (§5; el caso más grave era el Presidential de invierno, ver [comisiones-presidential.md §5.1](comisiones-presidential.md)).
4. **`POST /admin/commissions/pay`** marca `Paid` sin desembolso ni reserva. **CORREGIDO (29-nov-2026, commit 063555f):** sigue sin mover dinero a propósito, pero es solo de SuperAdmin, exige motivo y deja una fila de auditoría por comisión (§6.5).
5. **Payout con suma ≤ 0** sin guarda antes de desembolsar. **CORREGIDO (29-nov-2026, commit 063555f):** con neto ≤ 0 no desembolsa ni reserva, lo registra y devuelve `NON_POSITIVE_NET` (§6.5).
6. **Panel Hangfire del CommissionEngine sin filtro de autorización propio.** **CORREGIDO (29-nov-2026, commit 063555f):** usa `HangfireAdminAuthorizationFilter` del BizCenter, Admin o SuperAdmin (`Program.cs:204-212`).
7. **Jobs del motor que fallaban en silencio** (el error se convertía en `INTERNAL_ERROR` y Hangfire lo daba por bueno) y registros sin cola explícita. **CORREGIDO (29-nov-2026, commits 063555f y 34d64ee):** `ResultadoDelJob` hace fallar el job ante un error real, todos los registros del motor llevan `QueueName` y `daily-residual` se registra con `IDailyResidualJob` de Repository (§5.1).
8. **Abierto: otros recurrentes con `JobLoadException` en el Hangfire local.** CommissionEngine `boost-bonus-sweep`; SignupAPI `builder-bonus-sweep`, `contest-points-sweep`, `entrax-signup-sweep`, `fsb-sweep`; Billing `annual-fee-stale-pending`, `deferred-payout-accounts`, `exchange-rate-refresh`, `payout-reconciliation`; Tickets `auto-close`, `metrics-aggregator`. Motivo: siguen registrados con la clase del servicio y otro planificador que comparte la base no la carga. Se arreglan con el mismo patrón que `daily-residual` (interfaz en Repository y cola explícita) y, tras desplegar, hay que limpiar los registros envenenados (SQL en el commit 34d64ee y en [rank-engine.md](rank-engine.md)).
9. **Abierto: botón ForcePay de `CommissionEarningsTable` roto** (§2.1): manda `CommissionId` en vez de `CommissionIds` y no manda `Reason`, así que la petición falla. Motivo: no se tocó en 063555f; hay que mandar la lista y un motivo (y mostrarlo solo a SuperAdmin) o quitar el botón.
10. **Abierto, a propósito: `CommissionPayoutJob` desregistrado** (`commission-payout`, §5.3). Decisión de negocio: el pago es manual desde el admin; se reactiva solo si negocio lo decide.
11. **Abierto: descripción sembrada del Member Bonus Turbo con "$80"** (§6.3). Motivo: corregirla en el seed genera una migración que sobrescribe la fila en todas las bases; se puede corregir a mano desde la pantalla de tipos mientras tanto.
12. `CommissionCategories.IsActive`, `CommissionTypes.IsRealTime` e `IsPaidOnRenewal` no tienen efecto en los cálculos (abierto; sin decisión de quitarlas o usarlas).
