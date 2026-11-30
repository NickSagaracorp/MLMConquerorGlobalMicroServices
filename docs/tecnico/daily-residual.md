# Daily Residual y foto diaria de puntos

**Alcance:** cálculo nocturno de la comisión residual diaria (Dual Team Residual), la tabla de pagos `DailyResidualEarnings`, su consolidación semanal, la foto diaria de puntos `DailyPointsSnapshots` (45 días, particionada por día) y las pantallas del BizCenter y del admin que la leen. Las reglas de calificación de rangos (puerta universal, topes por pierna y por rama, requisitos) se explican en [rank-engine.md](rank-engine.md), y el marco general de comisiones (tipos, categorías, `CommissionEarnings`, pagos) en [comisiones-general.md](comisiones-general.md). Aquí no se repiten.

**Última revisión:** 29-nov-2026 (código en `master`, HEAD 65d9ae4: hora de Nueva York de 2f367af; reglas de periodo, candado, marca del día, foto sin tipos activos, `TiposDelResidual` y piernas de días pasados de 063555f; registro del job con `IDailyResidualJob` de 34d64ee).

---

## 1. Qué es y cómo funciona

### 1.1 En lenguaje claro

Cada noche, el motor de comisiones revisa a **todos** los miembros de la base y hace dos cosas con los mismos números:

1. **Paga el residual del día** a cada ambassador activo que califica un rango. El monto es fijo por rango: Silver cobra 4 USD al día, Gold 10 USD, y así hasta Black Royal con 15 000 USD (ver §6.2). Solo se paga el rango **más alto que califica ese día** (el rango *actual*, no el de por vida).
2. **Toma una foto** de los puntos de cada miembro (activos, cancelados, sin membresía y clientes externos): estado, membresía, puerta universal, puntos personales, piernas, Enrollment Team, rango calificado, puntos que contaron, lo ganado, posición en los dos árboles y una copia de sus `MemberStatistics`. Con esa foto, el ambassador puede ver en el BizCenter por qué cobró o no cobró cada uno de los últimos 45 días, y puede ver el árbol binario o el visualizador de inscripción como estaban un día pasado.

Los pagos no van directo a la billetera: quedan `Pending` en `DailyResidualEarnings`, y cada lunes un job los suma por miembro y, si llegan al mínimo (100 USD), los convierte en un solo crédito en `CommissionEarnings` (§5.2).

### 1.2 Quién califica y cuánto cobra

El orden de las condiciones es el del manejador `MLMConquerorGlobalEdition.CommissionEngine/Features/CalculateDailyResidual/CalculateDailyResidualHandler.cs`:

| # | Condición | Dónde | Qué pasa si falla |
|---|-----------|-------|-------------------|
| 1 | El día es **el que acaba de cerrar** (ayer en Nueva York). Sin fecha se toma ese mismo día | `CalculateDailyResidualHandler.cs:50-56`, `ReglasDePeriodo.ValidarDiaDelResidual` (`MLMConquerorGlobalEdition.CommissionEngine/Features/Comun/ReglasDePeriodo.cs:38-51`) | `FUTURE_PERIOD` (futuro), `PERIOD_NOT_CLOSED` (hoy) o `PERIOD_NOT_RECOMPUTABLE` (anterior a ayer), también en `SoloFoto`: ni foto ni pagos |
| 2 | No hay otra corrida del residual en curso: candado de sesión `sp_getapplock` `comisiones:DailyResidual`, sin espera | `CalculateDailyResidualHandler.cs:59-62`, `MLMConquerorGlobalEdition.Repository/Services/Commissions/CandadoDeCalculo.cs:32-53` | `CALCULATION_IN_PROGRESS` |
| 3 | El día no está calculado: no hay marca `DailyResidual` en `CommissionPeriodRuns` con `PeriodStart` = día ni, para días anteriores a la marca, pagos de `DailyResidualEarnings` con `EarnedDate` ese día | `CalculateDailyResidualHandler.cs:66-68`, `YaCalculadoAsync` `:283-291` | `ALREADY_CALCULATED`, también en `SoloFoto` (no reescribe la foto de un día ya calculado) |
| 4 | No hay dos tipos DTR activos con el mismo `CurrentRank` | `CalculateDailyResidualHandler.cs:76-84`, `TiposDelResidual.PorRango` (`MLMConquerorGlobalEdition.Repository/Services/Commissions/TiposDelResidual.cs:28-39`) | `AMBIGUOUS_RESIDUAL_TYPES` con los Ids en conflicto: ni foto ni pagos hasta corregir |
| 5 | Es ambassador (`MemberType.Ambassador`); los clientes externos entran en la foto pero no tienen rango | `CalculateDailyResidualHandler.cs:182` | Fila de foto sin rango, sin pago |
| 6 | Califica algún rango con `RangoActual.Evaluar`: el más alto, recorriendo los rangos de mayor a menor. Calificar exige la **puerta universal** (`MeetsGate`) y los ejes del requisito del rango (Dual Team con topes por pierna, Enrollment Team con topes por rama, puntos personales, externos, volumen) | `CalculateDailyResidualHandler.cs:185`, `MLMConquerorGlobalEdition.Repository/Services/Ranks/RangoActual.cs:29-38`, `MLMConquerorGlobalEdition.Repository/Services/Ranks/RankQualificationService.cs` (detalle en [rank-engine.md](rank-engine.md)) | `QualifiedRankId = null`, sin pago |
| 7 | Estado de cuenta `Active` **y** `MemberStatistics.DualTeamPoints > 0` o `MemberStatistics.EnrollmentPoints > 0` (en bruto, sin topes) | `CalculateDailyResidualHandler.cs:197-199` | Foto con rango, sin pago |
| 8 | Existe un tipo DTR activo cuyo `CurrentRank` es igual al `SortOrder` del rango calificado. Tipo DTR = `ResidualBased = 1`, `IsPaidOnSignup = 0` y `ResidualOverCommissionType = 0` (los de Matching no cuentan) | `CalculateDailyResidualHandler.cs:76-78`, `:200`, `TiposDelResidual.Dtr` (`TiposDelResidual.cs:21-22`) | Sin pago (el rango no tiene tipo o está apagado) |
| 9 | `CommissionType.Amount` (`ActiveAmount`) > 0 | `CalculateDailyResidualHandler.cs:202-203` | Sin pago |

**Sin ningún tipo DTR activo** el día se calcula igual: se escribe la foto, no hay pagos, el día queda marcado y la respuesta lo dice en `SkippedReasons` (`CalculateDailyResidualHandler.cs:74-78`, `:274-276`). Antes terminaba con `NO_RESIDUAL_TYPES` y sin foto.

**Monto** = `CommissionType.Amount` del tipo de ese rango (`CalculateDailyResidualHandler.cs:202`). No hay porcentajes, promociones ni prorrateo. `AmountPromo` no se usa aquí.

**Membresía activa:** el manejador **no** exige membresía activa de forma explícita para pagar; la exige de forma indirecta la puerta universal, que se mide con los puntos de clientes personales (PCP), y estos incluyen la membresía activa propia (ver [rank-engine.md](rank-engine.md)). En la foto, `MembershipLevelId` guarda el nivel más alto de las suscripciones `Active` no borradas (`CalculateDailyResidualHandler.cs:117-124`).

**Puerta universal** (valores actuales en la base local, `GlobalParameters`): `(patrocinados ≥ RankGate.MinSponsoredMembers = 3 Y PCP ≥ RankGate.MinPersonalPointsWithSponsors = 9) O PCP ≥ RankGate.MinPersonalPointsWithoutSponsors = 12`. Si faltan las claves, los valores por defecto son los mismos (`MLMConquerorGlobalEdition.Repository/Services/Ranks/RankGateParameters.cs:14-16`).

### 1.3 Qué es el "rango que persigue" y los "aportes"

Para cada ambassador se calcula también el rango que **persigue**: el siguiente por encima del que califica; el más bajo si no califica ninguno; el mismo si ya es el más alto (`RangoActual.cs:44-52`). Con él se calcula lo que cada miembro **aporta** a su upline y a su sponsor (`CalculateDailyResidualHandler.cs:224-235`):

- `DualTeamPointsToUpline`: la pierna del upline del Dual Team **del lado de este miembro**, limitada al tope por pierna y al umbral `TeamPoints` del rango que persigue el upline (`RangoActual.AporteDePierna`, `RangoActual.cs:55-60`). Ojo: es la pierna completa del upline de ese lado, no solo los puntos de este miembro.
- `EnrollmentPointsToUpline`: los `EnrollmentPoints` del miembro (su rama), limitados al tope por rama y al umbral `EnrollmentTeam` del rango que persigue su sponsor (`RangoActual.AporteDeRama`, `RangoActual.cs:63-68`).

Son columnas informativas: no intervienen en el pago.

### 1.4 Cuándo corre y qué escribe

- **Job:** `DailyResidualJob` (implementa `MLMConquerorGlobalEdition.Repository/Jobs/IDailyResidualJob.cs`), Hangfire, todos los días a las **00:30 hora de Nueva York** (cron `30 0 * * *`, `TimeZone = HoraNuevaYork.Zona`, con horario de verano). El recurrente se registra con la **interfaz** de Repository y con la cola `commissions` explícita (`RecurringJob.AddOrUpdate<IDailyResidualJob>("daily-residual", "commissions", ...)`, `MLMConquerorGlobalEdition.CommissionEngine/Program.cs:221-226`): el planificador de recurrentes corre en el servidor de cada servicio y todos cargan el tipo; la ejecución solo la toma CommissionEngine, el único que escucha `commissions`, donde el contenedor resuelve `DailyResidualJob` (`Program.cs:66-68`). Antes se registraba con la clase de CommissionEngine, otros servicios fallaban con `JobLoadException` y el recurrente quedaba envenenado (sin `NextExecution`). Manda el comando con `PeriodDate` = **el día que acaba de cerrar** (ayer en Nueva York): `ReglasDePeriodo.DiaCerrado(now) = now.Date.AddDays(-1)` (`MLMConquerorGlobalEdition.CommissionEngine/Jobs/DailyResidualJob.cs:32`, `:36-40`). Después del residual, el mismo job corre el Matching Bonus y el Rank Achievement **con ese mismo día** (`DailyResidualJob.cs:57`, `:68`). Sin `PeriodDate` (corrida manual por API) el día es también el que acaba de cerrar (`CalculateDailyResidualHandler.cs:50`); cualquier otro día se rechaza (§1.2, condición 1).
- **Escribe:** `DailyPointsSnapshots` (una fila por miembro para ese día, reemplazando el día entero) y luego, en un solo `SaveChanges`, `DailyResidualEarnings` (una fila por ambassador que cobra, `Status = Pending`, `CreationDate = now`, `Notes = "Daily residual — period yyyy-MM-dd"`) y la marca del día en `CommissionPeriodRuns` (`Bonus = 'DailyResidual'`, `PeriodStart` = día, `RecordsCreated`, `TotalAmount`), que se escribe **aunque nadie cobre** (`CalculateDailyResidualHandler.cs:254-266`). `EarnedDate` = último segundo del día del periodo, `ReglasDePeriodo.FinDelDia` (`CalculateDailyResidualHandler.cs:72`, `ReglasDePeriodo.cs:87`): como solo se calcula el día que cerró, siempre es su 23:59:59. Así el Matching y las pantallas ven el día que cerró y no el de la corrida.
- **Orden:** primero la foto (`CalculateDailyResidualHandler.cs:239`) y después pagos y marca juntos. Si la foto falla, no hay pagos ni marca y el día se puede volver a correr entero (mientras siga siendo "ayer"). Si el guardado de pagos y marca falla después de escribir la foto, la foto queda sin marca y la siguiente corrida del mismo día la reescribe. El índice único `(Bonus, PeriodStart)` de `CommissionPeriodRuns` frena una segunda corrida que se colara.

### 1.5 Diagrama

```mermaid
flowchart TD
    H[Hangfire 00:30 NY<br/>IDailyResidualJob, cola commissions] --> C[CalculateDailyResidualCommand<br/>PeriodDate = ayer NY, el día que cerró]
    M[POST /api/v1/commissions/calculate/daily-residual<br/>SuperAdmin, Admin] --> C
    E[Emulador --medir-foto<br/>SoloFoto = true, se deshace] --> C
    C --> D[LegPointMaintenance.DrainAsync<br/>vacía DualLegDeltas, espera hasta 120 s]
    D --> V{¿Es el día que cerró?}
    V -- no --> X0[FUTURE_PERIOD / PERIOD_NOT_CLOSED /<br/>PERIOD_NOT_RECOMPUTABLE]
    V -- sí --> K0{¿Candado libre?}
    K0 -- no --> X3[CALCULATION_IN_PROGRESS]
    K0 -- sí --> G{¿Marca DailyResidual del día<br/>o pagos con EarnedDate ese día?}
    G -- sí --> X2[ALREADY_CALCULATED<br/>también en SoloFoto]
    G -- no --> T{¿Dos DTR activos<br/>con el mismo CurrentRank?}
    T -- sí --> X1[AMBIGUOUS_RESIDUAL_TYPES<br/>sin foto ni pagos]
    T -- no --> L[Lecturas planas: MemberProfiles, MemberStatistics,<br/>DualTeamTree, GenealogyTree, MembershipSubscriptions,<br/>RankDefinitions + calificación en bloque]
    L --> R[Por miembro: fila de foto;<br/>ambassador: rango actual, rango que persigue;<br/>activo con puntos: pago = Amount del tipo DTR del rango]
    R --> A[Aportes a upline y sponsor]
    A --> W[DailyPointsSnapshotWriter.WriteAsync<br/>carga → SWITCH a la partición del día → saca días viejos]
    W --> S{¿SoloFoto?}
    S -- sí --> F[Fin: sin pagos, día sin marcar]
    S -- no --> P[Un SaveChanges: DailyResidualEarnings Pending<br/>EarnedDate = día 23:59:59<br/>+ marca DailyResidual en CommissionPeriodRuns<br/>aunque no haya pagos]
    P --> MB[Matching Bonus y Rank Achievement<br/>en el mismo job, mismo día]
    P -. lunes 03:00 NY .-> K[DailyResidualConsolidationJob<br/>suma ≥ mínimo → 1 CommissionEarning, filas Paid]
    W -.-> UI[Pantallas: historial 45 días + fila de ahora,<br/>árbol binario y visualizador con ?day=]
```

---

## 2. Partes y relación de proyectos

| Proyecto | Pieza | Archivo |
|----------|-------|---------|
| CommissionEngine (API + Hangfire) | Comando (`PeriodDate`, `SoloFoto`) | `MLMConquerorGlobalEdition.CommissionEngine/Features/CalculateDailyResidual/CalculateDailyResidualCommand.cs:18` |
| | Manejador del cálculo | `MLMConquerorGlobalEdition.CommissionEngine/Features/CalculateDailyResidual/CalculateDailyResidualHandler.cs` |
| | Qué periodo se puede calcular (día cerrado, códigos, fin del día); común a residual, Matching, Presidential y Car | `MLMConquerorGlobalEdition.CommissionEngine/Features/Comun/ReglasDePeriodo.cs` |
| | Job nocturno | `MLMConquerorGlobalEdition.CommissionEngine/Jobs/DailyResidualJob.cs` |
| | Qué resultado hace fallar un job (`ResultadoDelJob`, `CalculoFallidoException`) | `MLMConquerorGlobalEdition.CommissionEngine/Jobs/ResultadoDelJob.cs` |
| | Job semanal de consolidación | `MLMConquerorGlobalEdition.CommissionEngine/Jobs/DailyResidualConsolidationJob.cs` |
| | Registro de jobs y de servicios de rango | `MLMConquerorGlobalEdition.CommissionEngine/Program.cs:62-69`, `:214-262` |
| | Panel de Hangfire con filtro de autorización | `MLMConquerorGlobalEdition.CommissionEngine/Program.cs:205-212` (filtro `MLMConquerorGlobalEdition.BizCenter/Infrastructure/HangfireAdminAuthorizationFilter.cs`) |
| | Endpoint de corrida manual | `MLMConquerorGlobalEdition.CommissionEngine/Controllers/CommissionsController.cs:101-111` |
| Repository | Interfaz del job nocturno (la usa el registro del recurrente) | `MLMConquerorGlobalEdition.Repository/Jobs/IDailyResidualJob.cs` |
| | Candado de cálculo por bono (`sp_getapplock` de sesión) | `MLMConquerorGlobalEdition.Repository/Services/Commissions/CandadoDeCalculo.cs` |
| | Qué tipos son DTR, tipo por rango, conflicto al guardar, tipo de la consolidación | `MLMConquerorGlobalEdition.Repository/Services/Commissions/TiposDelResidual.cs` |
| Domain | Marca de periodo calculado (`CommissionPeriodRun.DailyResidual`) | `MLMConquerorGlobalEdition.Domain/Entities/Commission/CommissionPeriodRun.cs:16` |
| Domain | Entidad foto | `MLMConquerorGlobalEdition.Domain/Entities/Commission/DailyPointsSnapshot.cs` |
| | Entidad pago | `MLMConquerorGlobalEdition.Domain/Entities/Commission/DailyResidualEarning.cs` |
| Repository | Escritor de la foto (particiones, carga, SWITCH, retención) | `MLMConquerorGlobalEdition.Repository/Services/Commissions/DailyPointsSnapshotWriter.cs` |
| | Lectura de la foto para pantallas | `MLMConquerorGlobalEdition.Repository/Services/Commissions/DailyPointsHistoryService.cs` |
| | Historial de pagos (por año/mes) | `MLMConquerorGlobalEdition.Repository/Services/Commissions/DailyResidualReportService.cs` |
| | Gráfico mensual y listado de la categoría | `MLMConquerorGlobalEdition.Repository/Services/Commissions/CommissionsService.cs:291-330` |
| | Regla del rango actual, que persigue y aportes | `MLMConquerorGlobalEdition.Repository/Services/Ranks/RangoActual.cs` |
| | Calificación en bloque y evaluación | `MLMConquerorGlobalEdition.Repository/Services/Ranks/RankQualificationService.cs:65-77`, `:328-359` |
| | Topes por pierna/rama | `MLMConquerorGlobalEdition.Repository/Services/Ranks/RankCaps.cs` |
| | Cola de piernas del binario | `MLMConquerorGlobalEdition.Repository/Services/Teams/LegPointMaintenance.cs:136` |
| | Configuración EF | `MLMConquerorGlobalEdition.Repository/Configurations/Commission/DailyPointsSnapshotConfiguration.cs`, `.../DailyResidualEarningConfiguration.cs` |
| | Migraciones | `MLMConquerorGlobalEdition.Repository/Migrations/20261129032239_FotoDiariaDePuntos.cs`, `20261129140036_FotoDiariaConArbolesYEstadisticas.cs`, `20261128011853_ResidualPorRangoActual.cs` |
| Billing | Consolidación al vuelo para pagar una renovación con saldo | `MLMConquerorGlobalEdition.Billing/Services/Recurring/CommissionBalanceService.cs:60-121`, tipo del crédito `:378-386` |
| BizCenter (API) | Endpoints del miembro del token | `MLMConquerorGlobalEdition.BizCenter/Controllers/CommissionsController.cs`, `.../TeamController.cs` |
| | Manejadores con `?day=` | `MLMConquerorGlobalEdition.BizCenter/Features/Teams/GetDualTreeNode/GetDualTreeNodeHandler.cs:27`, `.../GetDualTreeStats/GetDualTreeStatsHandler.cs:35-47`, `.../GetVisualizerChildren/GetVisualizerChildrenHandler.cs:59` |
| AdminAPI | Endpoints por miembro | `MLMConquerorGlobalEdition.AdminAPI/Controllers/AdminMemberCommissionsController.cs`, `AdminMemberDualTeamController.cs`, `AdminMemberEnrollmentController.cs` |
| SharedComponents (Blazor, un solo componente para los dos portales) | Página de residuales | `MLMConquerorGlobalEdition.SharedComponents/Components/Team/DualTeamResiduals.razor` (incluye los dos de abajo en `:423-424`) |
| | Puntos por día (45 días + ahora) | `MLMConquerorGlobalEdition.SharedComponents/Components/Commissions/DailyPointsHistory.razor` |
| | Historial de pagos | `MLMConquerorGlobalEdition.SharedComponents/Components/Commissions/DailyResidualHistory.razor` |
| | Selector de día de los árboles | `MLMConquerorGlobalEdition.SharedComponents/Components/Common/PointsDaySelector.razor` |
| | Árbol binario y visualizador (`?day=yyyy-MM-dd`) | `.../Components/Team/DualTeamBinaryTree.razor:142`, `:498`; `.../Components/Team/EnrollmentVisualizer.razor:127`, `:261` |
| BizCenterWeb / BizCenterApp | Página `/team/residuals` | `MLMConquerorGlobalEdition.BizCenterWeb/Components/Pages/DualTeamResidualsPage.razor`, `MLMConquerorGlobalEdition.BizCenterApp/Components/Pages/DualTeamResidualsPage.razor` |
| AdminWeb | Pestañas del perfil del miembro | `MLMConquerorGlobalEdition.AdminWeb/Components/Pages/AdminMemberProfile.razor:737-747` |
| EmulacionRecompra | `--medir-foto`, `--foto-desglose` | `MLMConquerorGlobalEdition.EmulacionRecompra/Program.cs:41`, `:450-546` |

Los servicios de pantalla se registran en `MLMConquerorGlobalEdition.BizCenter/Program.cs:124-128` y `MLMConquerorGlobalEdition.AdminAPI/Program.cs:102-106`. Los textos están en `MLMConquerorGlobalEdition.SharedComponents/Resources/SharedResources*.resx` (claves `Points.*`, 9 idiomas).

---

## 3. API

Todas las respuestas van envueltas en `ApiResponse<T>`.

### 3.1 CommissionEngine

| Método | Ruta | Controlador | Autorización | Qué hace |
|--------|------|-------------|--------------|----------|
| POST | `/api/v1/commissions/calculate/daily-residual?periodDate=` | `CommissionsController.CalculateDailyResidual` (`CommissionsController.cs:101-111`) | `SuperAdmin,Admin` | Corre el cálculo completo (foto + pagos + marca). No expone `SoloFoto`. Solo acepta el día que acaba de cerrar (sin `periodDate`, ese mismo); cualquier otro responde 400 con `FUTURE_PERIOD`, `PERIOD_NOT_CLOSED` o `PERIOD_NOT_RECOMPUTABLE`. También 400 con `ALREADY_CALCULATED`, `CALCULATION_IN_PROGRESS` o `AMBIGUOUS_RESIDUAL_TYPES` |
| GET | `/hangfire` (configurable con `Hangfire:DashboardPath`) | Dashboard de Hangfire (`Program.cs:205-212`) | `HangfireAdminAuthorizationFilter`: rol Admin o SuperAdmin; en Development también peticiones locales | Ver y relanzar `daily-residual` y `daily-residual-consolidation` |

### 3.2 BizCenter (miembro del token)

| Método | Ruta | Controlador | Autorización | Lee |
|--------|------|-------------|--------------|-----|
| GET | `/api/v1/bizcenter/commissions/dual-residual/points-history` | `CommissionsController.GetDailyPointsHistory` (`:177-184`) | `[Authorize]` | Foto de 45 días + fila de ahora (`DailyPointsHistoryService.GetHistoryAsync`) |
| GET | `/api/v1/bizcenter/commissions/dual-residual/daily?year=&month=&page=&pageSize=` | `CommissionsController.GetDailyResiduals` (`:159-171`) | `[Authorize]` | `DailyResidualEarnings` del miembro, con totales pagado/pendiente |
| GET | `/api/v1/bizcenter/commissions/dual-residual/chart?months=6` | `CommissionsController` (`:143`) | `[Authorize]` | Suma mensual de `DailyResidualEarnings` (máx. 24 meses) |
| GET | `/api/v1/bizcenter/commissions/dual-residual?page=&pageSize=&year=&month=` | `CommissionsController.GetDualResidual` (`:126-139`) | `[Authorize]` | `CommissionEarnings` de la categoría Dual Team Residual (consolidaciones y débitos) |
| GET | `/api/v1/bizcenter/team/points-days` y `/api/v1/bizcenter/team/enrollment/visualizer/points-days` | `TeamController.GetPointsDays` (`:349-354`) | `[Authorize]` | Días con foto del miembro del token |
| GET | `/api/v1/bizcenter/team/dual-tree/node/{nodeMemberId}?day=` | `TeamController.GetDualTreeNode` (`:246-255`) | `[Authorize]` + `PuedeVerNodoBinarioAsync` | Nodo + 2 niveles; con `day`, puntos y estado de la foto |
| GET | `/api/v1/bizcenter/team/dual-tree/stats/{nodeMemberId}?day=` | `TeamController.GetDualTreeStats` (`:316-324`) | `[Authorize]` + `PuedeVerNodoBinarioAsync` | Piernas con `NextRankLegCap` y `NextRankName`: en vivo, el tope del siguiente rango de hoy (en caché); con `day`, las de la foto con el tope del rango que se perseguía **ese día** (`PursuedRankId`), sin caché, con el mismo servicio que el admin (`DailyPointsHistoryService.GetLegsWithCapAsync`) |
| GET | `/api/v1/bizcenter/team/enrollment/visualizer/children/{parentMemberId}?day=` | `TeamController.GetVisualizerChildren` (`:338-345`) | `[Authorize]` (la propiedad se valida en el manejador) | Hijos; con `day`, `EnrollmentPoints` y estado de la foto |

### 3.3 AdminAPI (miembro de la ruta)

| Método | Ruta | Controlador | Autorización |
|--------|------|-------------|--------------|
| GET | `/api/v1/admin/members/{memberId}/commissions/dual-residual/points-history` | `AdminMemberCommissionsController.GetDailyPointsHistory` (`:120-125`) | `SuperAdmin,Admin` |
| GET | `/api/v1/admin/members/{memberId}/commissions/dual-residual/daily` | `AdminMemberCommissionsController.GetDailyResiduals` (`:106-116`) | `SuperAdmin,Admin` |
| GET | `/api/v1/admin/members/{memberId}/commissions/dual-residual/chart` | `AdminMemberCommissionsController` (`:96`) | `SuperAdmin,Admin` |
| GET | `/api/v1/admin/members/{memberId}/commissions/dual-residual` | `AdminMemberCommissionsController.GetDualResidual` (`:83`) | `SuperAdmin,Admin` |
| GET | `/api/v1/admin/members/{memberId}/team/points-days` | `AdminMemberDualTeamController.GetPointsDays` (`:299-305`) | `SuperAdmin,Admin` |
| GET | `/api/v1/admin/members/{memberId}/team/dual-tree/node/{nodeId}?day=` | `AdminMemberDualTeamController.GetTreeNode` (`:283-296`) | `SuperAdmin,Admin` |
| GET | `/api/v1/admin/members/{memberId}/team/dual-tree/stats/{statsId}?day=` | `AdminMemberDualTeamController.GetTreeStats` (`:309-338`) | `SuperAdmin,Admin` (con `day`, piernas y tope del rango que se perseguía ese día, `GetLegsWithCapAsync` en `:330`, igual que el BizCenter) |
| GET | `/api/v1/admin/members/{memberId}/team/enrollment/visualizer/children/{parentMemberId}?day=` | `AdminMemberEnrollmentController.GetVisualizerChildren` (`:105-116`) | `SuperAdmin,Admin` |
| GET | `/api/v1/admin/members/{memberId}/team/enrollment/visualizer/points-days` | `AdminMemberEnrollmentController.GetPointsDays` (`:120-125`) | `SuperAdmin,Admin` |
| PUT | `/api/v1/admin/commission-types/{id}` | `CommissionTypesController` (`:73-89`) | `SuperAdmin,Admin` | Cambia solo los campos que llegan (`Amount`, `CurrentRank`, `IsActive`, etc.; sirve para reactivar). Rechaza con 400 `AMBIGUOUS_RESIDUAL_TYPES` dejar dos DTR activos con el mismo `CurrentRank` (`TiposDelResidual.ConflictoAlGuardarAsync`, `:83`; el `POST` igual, `:65`). Pantalla `AdminCommissionTypes.razor` |

---

## 4. Tablas

### 4.1 Lo que lee el cálculo

| Tabla | Columnas | Para qué |
|-------|----------|----------|
| `CommissionTypes` | `IsActive`, `ResidualBased`, `IsPaidOnSignup`, `ResidualOverCommissionType` (= 0: no es Matching), `CurrentRank`, `Amount` | Tipos DTR activos y monto por rango |
| `CommissionPeriodRuns` | `Bonus = 'DailyResidual'`, `PeriodStart` | Marca de día calculado (también la escribe) |
| `DailyResidualEarnings` | `EarnedDate` | Marca de respaldo para los días anteriores a la marca en `CommissionPeriodRuns` |
| `MemberProfiles` | `MemberId`, `MemberType`, `Status` | Universo de la foto (todos los perfiles) |
| `MemberStatistics` | `PersonalPoints`, `EnrollmentPoints`, `DualTeamPoints` y el resto que copia la foto | Puntos y estadísticas al corte |
| `DualTeamTree` | `MemberId`, `ParentMemberId`, `Side` (+ piernas, vía calificación) | Upline y pierna |
| `GenealogyTree` | `MemberId`, `ParentMemberId` | Sponsor del Enrollment Tree |
| `MembershipSubscriptions` | `MemberId`, `MembershipLevelId`, `SubscriptionStatus`, `IsDeleted` | Nivel de membresía activa |
| `RankDefinitions` + `RankRequirements` | `Status = Active`, `SortOrder > 0`, primer requisito por `LevelNo` | Rangos evaluables (`RangoActual.cs:18-26`) |
| `GlobalParameters` | `RankGate.*` | Puerta universal |
| `DualLegDeltas` | cola | Se vacía antes de leer (`CalculateDailyResidualHandler.cs:46`) |
| `Orders`, `OrderDetails`, `Products` | vía `GetQualificationInputsForManyAsync` | PCP y volumen de ventas (detalle en [rank-engine.md](rank-engine.md)) |

Con 20 000 miembros o más, la calificación en bloque lee cada tabla una vez de corrido en lugar de consultas `IN` por trozos (`RankQualificationService.cs:76-77`, `FullScanThreshold = 20_000` en `:174`).

### 4.2 `DailyResidualEarnings` (pagos)

Entidad `DailyResidualEarning` (`AuditChangesLongKey`, clave `Id bigint`). Columnas clave:

| Columna | Significado |
|---------|-------------|
| `BeneficiaryMemberId` | Quien cobra |
| `Amount` (18,4) | Monto del día |
| `EarnedDate` | Último segundo del día del periodo (`ReglasDePeriodo.FinDelDia`): solo se calcula el día que cerró, así que siempre es su 23:59:59. Antes era la hora de la corrida. La fecha del periodo va también en `Notes`; la hora de la corrida queda en `CreationDate` |
| `Status` | `Pending = 1`, `Paid = 2`, `Cancelled = 3` |
| `CurrentRankId` | Rango actual por el que se pagó |
| `EligibleDualTeamPoints`, `EligibleEnrollmentTeamPoints` | Puntos que contaron, con topes |
| `PersonalPoints` | Puntos personales al corte |
| `ConsolidatedIntoCommissionEarningId`, `PaymentDate`, `CommentedBy`, `PaymentComment` | Se llenan al consolidar |

Índices (`DailyResidualEarningConfiguration.cs:122-129`): `(BeneficiaryMemberId, Status)`, `(EarnedDate)` y `(BeneficiaryMemberId, EarnedDate) INCLUDE (Amount, Status)`.

**Marca del día en `CommissionPeriodRuns`:** una fila por día calculado con `Bonus = 'DailyResidual'` (`CommissionPeriodRun.DailyResidual`), `PeriodStart` = día, `RecordsCreated` (pagos creados), `TotalAmount`, `CreatedBy` (usuario o `system`) y `CreationDate`. Se escribe en el mismo `SaveChanges` que los pagos, también cuando nadie cobra o todos los DTR están apagados. Índice único `(Bonus, PeriodStart)` (`MLMConquerorGlobalEdition.Repository/Configurations/Commission/CommissionPeriodRunConfiguration.cs:17`). La misma tabla guarda las marcas del Matching, Boost, Car, Presidential y Rank Achievement ([comisiones-general.md](comisiones-general.md)).

### 4.3 `DailyPointsSnapshots` (foto diaria)

- **Clave agrupada:** `PK_DailyPointsSnapshots (MemberId, SnapshotDate)` con `DATA_COMPRESSION = PAGE`, alineada con la partición (`20261129032239_FotoDiariaDePuntos.cs:37-39`). Los 45 días de un miembro salen en una sola búsqueda por rango de la clave. No hay índices secundarios.
- **Partición:** función `pf_DailyPointsSnapshots (date) RANGE RIGHT`, que nace con una sola frontera `'2026-01-01'`; esquema `ps_DailyPointsSnapshots ALL TO ([PRIMARY])` (`FotoDiariaDePuntos.cs:18-19`). El escritor crea una frontera por día y funde las viejas (§5.3).
- **Retención:** `DiasQueSeGuardan = 45` y `DiasAdelantados = 7` (`DailyPointsSnapshotWriter.cs:29-30`). El primer día conservado es `día − 44` (`:43`).
- **Base local hoy (SELECT del 29-nov):** la tabla existe vacía, con una sola frontera (2026-01-01), y no hay tablas `_Carga_` sueltas. En la base local todavía no ha corrido ninguna foto.

Todas las columnas:

| Columna | Tipo SQL | Nulo | Origen | Significado |
|---------|----------|------|--------|-------------|
| `SnapshotDate` | `date` | no | `periodDate` | Día del corte. Clave y columna de partición |
| `MemberId` | `nvarchar(20)` | no | `MemberProfiles` | Miembro |
| `MemberType` | `int` | no | `MemberProfiles.MemberType` | 0 = Ambassador, 1 = ExternalMember |
| `AccountStatus` | `int` | no | `MemberProfiles.Status` | 1 Active, 2 Inactive, 3 Suspended, 4 Terminated, 5 Pending |
| `MembershipLevelId` | `int` | sí | `MembershipSubscriptions` | Nivel de la membresía activa más alta; null si no tenía ninguna |
| `MeetsGate` | `bit` | no | calificación | Pasaba la puerta universal |
| `PersonalCustomerPoints` | `int` | no | calificación | PCP: puntos de su membresía activa y la de sus patrocinados directos |
| `PersonalPoints` | `int` | no | `MemberStatistics` | Puntos personales |
| `LeftLegPoints` / `RightLegPoints` | `int` | no | calificación (`DualTeamTree`) | Piernas del Dual Team, sin topes |
| `EnrollmentPoints` | `int` | no | `MemberStatistics` | Puntos del Enrollment Team, sin topes |
| `QualifiedRankId` | `int` | sí | `RangoActual.Evaluar` | Rango actual calificado (`RankDefinitions.Id`); null si ninguno o no es ambassador |
| `EligibleDualTeamPoints` | `int` | no | resultado de la evaluación | Puntos de Dual Team que contaron para el rango calificado (con topes y hasta el umbral); 0 sin rango |
| `EligibleEnrollmentTeamPoints` | `int` | no | resultado de la evaluación | Ídem Enrollment Team |
| `ResidualAmount` | `decimal(19,4)` | no | tipo DTR | Lo ganado ese día (0 si no cobró). En `SoloFoto`, lo que **habría** ganado |
| `EnrollmentSponsorId` | `nvarchar(20)` | sí | `GenealogyTree.ParentMemberId` | Sponsor en el Enrollment Tree; null en la raíz o fuera del árbol |
| `DualUplineId` | `nvarchar(20)` | sí | `DualTeamTree.ParentMemberId` | Upline directo en el Dual Team; null en la raíz o sin colocar |
| `DualSide` | `tinyint` | sí | `DualTeamTree.Side` | 0 = izquierda, 1 = derecha del upline; null sin upline |
| `PursuedRankId` | `int` | sí | `RangoActual.Persigue` | Rango que perseguía; null si no es ambassador |
| `DualTeamPointsToUpline` | `int` | no | `RangoActual.AporteDePierna` | Lo que la pierna de este lado daba al upline para el rango que el upline perseguía |
| `EnrollmentPointsToUpline` | `int` | no | `RangoActual.AporteDeRama` | Lo que su rama daba al sponsor para el rango que el sponsor perseguía |
| `ExternalCustomerPoints` | `int` | no | `MemberStatistics` | Copia al corte |
| `DualTeamSize` | `int` | no | `MemberStatistics` | Copia al corte |
| `EnrollmentTeamSize` | `int` | no | `MemberStatistics` | Copia al corte |
| `EnrollmentQualifiedTeamMembers` | `int` | no | `MemberStatistics` | Copia al corte |
| `DualTeamPoints` | `int` | no | `MemberStatistics` | Copia al corte (la que decide la condición 5 del pago) |
| `QualifiedSponsoredMembers` | `int` | no | `MemberStatistics` | Copia al corte |
| `QualifiedSponsoredExternalCustomers` | `int` | no | `MemberStatistics` | Copia al corte |
| `EnrollmentTeamGrowth` | `int` | no | `MemberStatistics` | Copia al corte |
| `DualTeamGrowth` | `int` | no | `MemberStatistics.DualteamGrowth` | Copia al corte |
| `EnrollmentTeamPointsGrowth` | `int` | no | `MemberStatistics` | Copia al corte |
| `DualTeamPointsGrowth` | `int` | no | `MemberStatistics` | Copia al corte |
| `CurrentWeekIncomeGrowth` | `decimal(19,4)` | no | `MemberStatistics` | Copia al corte |
| `CurrentMonthIncomeGrowth` | `decimal(19,4)` | no | `MemberStatistics` | Copia al corte |
| `CurrentYearIncomeGrowth` | `decimal(19,4)` | no | `MemberStatistics` | Copia al corte |

Las 15 primeras columnas (hasta `ResidualAmount`) vienen de `FotoDiariaDePuntos`; las 20 siguientes las agrega `FotoDiariaConArbolesYEstadisticas` (`20261129140036_FotoDiariaConArbolesYEstadisticas.cs`). Lo que pasa durante el día (por ejemplo, un upgrade y un downgrade el mismo día) no se ve: la foto es el valor al corte (`DailyPointsSnapshot.cs:12-15`).

---

## 5. Procesos recurrentes

### 5.1 `DailyResidualJob`: residual diario

| Aspecto | Valor |
|---------|-------|
| Registro | `RecurringJob.AddOrUpdate<IDailyResidualJob>("daily-residual", "commissions", job => job.ExecuteAsync(...), "30 0 * * *", new RecurringJobOptions { TimeZone = HoraNuevaYork.Zona, QueueName = "commissions" })` en `MLMConquerorGlobalEdition.CommissionEngine/Program.cs:221-226` (00:30 NY). Con la interfaz de Repository todos los planificadores de Hangfire cargan el tipo (34d64ee); la implementación se resuelve en CommissionEngine (`Program.cs:66-68`). La cola va explícita porque el atributo `[Queue]` de la clase no se lee a través de la interfaz |
| Cola / workers | `commissions` (la única que atiende este servidor); `Hangfire:WorkerCount` (5 por defecto) (`Program.cs:92-96`) |
| Día que calcula | El día que cerró: `ReglasDePeriodo.DiaCerrado(now)` = ayer en Nueva York, pasado como `PeriodDate` al residual, al Matching y al Rank Achievement (`DailyResidualJob.cs:32`, `:36-68`). Sin fecha (corrida manual) calcula el mismo día |
| Concurrencia | Candado `CandadoDeCalculo` (`sp_getapplock` de sesión, recurso `comisiones:DailyResidual`, sin espera). Una segunda corrida a la vez sale con `CALCULATION_IN_PROGRESS` (`CalculateDailyResidualHandler.cs:59-62`) |
| Idempotencia | Marca `DailyResidual` en `CommissionPeriodRuns` (escrita con los pagos, también sin pagos) o, para días anteriores a la marca, algún pago con `EarnedDate` ese día: devuelve `ALREADY_CALCULATED` y **no** reescribe la foto (`CalculateDailyResidualHandler.cs:66-68`, `:283-291`). El job lo registra en el log y sigue con Matching y Rank Achievement (`DailyResidualJob.cs:44-45`) |
| Errores | `ResultadoDelJob.EsError` (`MLMConquerorGlobalEdition.CommissionEngine/Jobs/ResultadoDelJob.cs:39-41`): un error real del residual (incluidos `CALCULATION_IN_PROGRESS`, `AMBIGUOUS_RESIDUAL_TYPES` e `INTERNAL_ERROR`) lanza `CalculoFallidoException`, **no** corre el Matching ni el Rank Achievement y Hangfire marca el job fallido y lo reintenta (`DailyResidualJob.cs:46-52`). Un error del Matching o del Rank Achievement también hace fallar el job, después de correr los dos (`:54-81`). `ALREADY_CALCULATED` no es error. Antes un `Result.Failure` terminaba "bien" en Hangfire, sin reintento |
| Cola de piernas | `LegPointMaintenance.DrainAsync(..., lockTimeoutMs: 120_000)`: aplica los `DualLegDeltas` pendientes antes de leer piernas. Si no consigue el candado o falla, propaga el error (`LegPointMaintenance.cs:128-135`) |

### 5.2 `DailyResidualConsolidationJob`: consolidación semanal

| Aspecto | Valor |
|---------|-------|
| Registro | `"daily-residual-consolidation"`, `"0 3 * * 1"` (lunes 03:00 NY, después del residual del domingo de las 00:30), cola `commissions` explícita, en `Program.cs:258-262` |
| Mínimo | `GlobalParameters.DailyResidualConsolidationMinimum`; si falta, 100 (`DailyResidualConsolidationJob.cs:30-31`, `:229-238`). Hoy vale **100** en la base local; lo siembra `MLMConquerorGlobalEdition.Repository/Seeders/RecurringBillingSeeder.cs:48` |
| Corte | Solo las filas `Pending` con `Id ≤ MAX(Id)` al empezar (`:60-71`) |
| Lógica | Agrupa por miembro; si la suma ≥ mínimo, inserta un `CommissionEarning` (SqlBulkCopy) y marca las filas `Paid` con un solo `UPDATE ... OPENJSON`, por tandas de 5 000 miembros, cada una en su transacción |
| Tipo del crédito | `TiposDelResidual.TipoDeConsolidacionAsync` (`TiposDelResidual.cs:65-80`): el DTR del rango más bajo (hoy el 7, "DTR - Silver"), **activo o no** (lo consolidado ya se ganó), nunca un tipo de Matching. Solo se busca si hay algo que consolidar; sin ningún DTR en la base el job falla con un mensaje claro (`DailyResidualConsolidationJob.cs:79-80`, `:241-243`). Antes era el primer tipo residual activo por Id (podía ser un Matching) y, sin ninguno, el Id 1 |
| Idempotencia y errores | Solo toca `Pending`; una tanda que falla se deshace y sus filas siguen `Pending`. Al terminar, si alguna tanda falló, el job lanza para que Hangfire lo marque y lo reintente (`:133-137`) |
| Al vuelo | `CommissionBalanceService.ConsolidateDailyResidualAsync` hace lo mismo para un miembro cuando paga una renovación con saldo (`MLMConquerorGlobalEdition.Billing/Services/Recurring/CommissionBalanceService.cs:60-121`), con la misma elección de tipo (`TipoDeConsolidacionONullAsync`); sin ningún DTR conserva el respaldo histórico del Id 1 para no frenar un cobro (`:378-386`) |

### 5.3 Escritura de la foto y retención de 45 días

`DailyPointsSnapshotWriter.WriteAsync` (`DailyPointsSnapshotWriter.cs:45-107`), solo en SQL Server:

1. **Particiones adelantadas** (`:110-124`): asegura una frontera por cada día desde `día` hasta `día + 7`, con `ALTER PARTITION SCHEME ... NEXT USED [PRIMARY]` y `SPLIT RANGE`. Así, partir la última partición nunca mueve filas.
2. **Tabla de carga** `dbo.DailyPointsSnapshots_Carga_yyyyMMdd` (`:68`, `:130-140`): `DROP TABLE IF EXISTS`, `SELECT TOP (0) * INTO` (montón) y un `CHECK` que limita `SnapshotDate` a ese día (lo exige `SWITCH`).
3. **Carga** con `SqlBulkCopy` (`CheckConstraints | TableLock`, lotes de 50 000) (`:187-223`). El mapeo de columnas es por nombre (`Estructura()`, `:225-262`).
4. **Clave agrupada después** (`:146-150`): `PRIMARY KEY CLUSTERED (MemberId, SnapshotDate) WITH (DATA_COMPRESSION = PAGE, SORT_IN_TEMPDB = ON)`, de una sola vez.
5. **Entrada**, en una transacción propia (o en la del llamador, si existe) con la estrategia de ejecución de EF (`:75-91`): `TRUNCATE TABLE ... WITH (PARTITIONS (p))` del día (`:160-165`) y `ALTER TABLE carga SWITCH TO DailyPointsSnapshots PARTITION p` (`:153-158`). Las lecturas solo esperan este cambio de metadatos.
6. `finally`: `DROP TABLE IF EXISTS` de la carga; si falla, se ignora y la próxima corrida de **ese mismo día** la borra (`:93-99`).
7. **Días viejos** (`:168-185`): para cada frontera anterior a `día − 44`, `TRUNCATE` de las particiones `1..p` y `MERGE RANGE`. Es cambiar metadatos, no borrar filas.

Fuera de SQL Server (pruebas en memoria), hace `RemoveRange` del día y de lo anterior al límite, y después `AddRange` (`:50-59`).

### 5.4 Modo `SoloFoto`

`CalculateDailyResidualCommand(PeriodDate, SoloFoto: true)` (`CalculateDailyResidualCommand.cs:12-16`):

- Pasa por las mismas reglas que la corrida normal: solo el día que acaba de cerrar, candado y marca. Un día ya calculado devuelve `ALREADY_CALCULATED` y **no** reescribe su foto (esa foto es la que justificó el pago).
- Escribe la foto con el mismo cálculo, incluido `ResidualAmount` con lo que habría ganado cada uno.
- **No** crea pagos y **no** marca el día (`CalculateDailyResidualHandler.cs:241-250`).
- El job nocturno y el endpoint nunca lo usan. Solo lo usa el emulador.

### 5.5 Emulador (medición)

`dotnet run --project MLMConquerorGlobalEdition.EmulacionRecompra -- --medir-foto [--foto-desglose] [--escala]`

- Toda la corrida va dentro de una transacción que se deshace al final con `ROLLBACK` sin límite de tiempo (`Program.cs:63`, `:587-593`). `--guardar` confirma, y no se permite junto con `--escala` (`:54-58`). **No combinar `--guardar` con `--medir-foto`**: dejaría escrita la foto de ayer.
- `--medir-foto` escribe la foto de **ayer** con `SoloFoto` y mide el historial de 45 días, el selector de días, las piernas del día, el nodo binario y el visualizador para la raíz y para un miembro mediano (raíz + 4 niveles) (`:450-546`). El reloj del emulador también va en hora de Nueva York (`HoraNuevaYork.Ahora`). Como `SoloFoto` pasa por las reglas de periodo y la marca, en una base donde el residual de ayer ya se calculó responde `ALREADY_CALCULATED` y no mide la escritura.
- `--foto-desglose` mide por separado la calificación de todos, la cola de piernas, las lecturas y la escritura sola (`:484-517`).

---

## 6. Reglas de negocio y parámetros

### 6.1 Dónde vive cada cosa

| Regla / parámetro | Dónde vive | Valor actual | Cómo cambiarlo |
|-------------------|-----------|--------------|----------------|
| Encender/apagar el residual completo o un rango | `CommissionTypes.IsActive` de los tipos DTR (Id 7 a 25) | Todos en 1 (base local) | Admin → Commission Types (`PUT /api/v1/admin/commission-types/{id}`, también para reactivar) o `UPDATE` en la base. **Nunca con appsettings.** Si se apagan **todos**, el día se calcula igual: foto sin pagos y día marcado |
| Monto por rango | `CommissionTypes.Amount` | Tabla §6.2 | Admin o base; aplica desde la siguiente corrida |
| Qué tipo paga qué rango | `CommissionTypes.CurrentRank` = `RankDefinitions.SortOrder`, solo en tipos DTR (`ResidualOverCommissionType = 0`) | 1..19 | Admin o base. Dos DTR activos con el mismo `CurrentRank`: el admin no deja guardarlo (`AMBIGUOUS_RESIDUAL_TYPES`) y, si se cuela por SQL, el residual no calcula el día y responde ese mismo código con los Ids (`TiposDelResidual.PorRango`) |
| Seed de los tipos DTR | `MLMConquerorGlobalEdition.Repository/Configurations/CommissionTypeSeedConfiguration.cs:251-269`; `CurrentRank` lo fija la migración `20261128011853_ResidualPorRangoActual.cs` | — | Cambiar el seed solo con una migración nueva; en producción manda la base |
| Columnas de `CommissionTypes` que el residual **no** usa | `TeamPoints`, `MaxTeamPointsPerBranch`, `EnrollmentTeam`, `PaymentDelayDays`, `IsEnrollmentBased`, `AmountPromo` | — | Son históricas o informativas: cambiarlas no altera el residual. Los umbrales reales están en `RankRequirements`. `ResidualOverCommissionType` sí se usa, pero solo para distinguir un DTR (0) de un Matching (> 0) |
| Qué día se puede calcular | `ReglasDePeriodo.ValidarDiaDelResidual` (`ReglasDePeriodo.cs:38-51`) | Solo ayer NY | Código. El residual lee el estado de hoy: un día anterior se pagaría con datos de hoy |
| Requisitos y topes de cada rango | `RankRequirements` (primer requisito por `LevelNo`); seed en `MLMConquerorGlobalEdition.Repository/Configurations/RankRequirementConfiguration.cs:49-301` | Silver ET 18 (tope 0,66 por rama); Gold ET 72; Platinum ET 175; desde Titanium DT 350 / ET 175 con tope 0,5 por pierna y por rama, hasta Black Royal DT 700 000 / ET 350 000 | Ver [rank-engine.md](rank-engine.md). Cambiarlos afecta también al motor de rangos |
| Rangos evaluables | `RankDefinitions.Status = Active` y `SortOrder > 0` (Lifestyle Consultant, `SortOrder 0`, queda fuera) | 19 rangos | Base |
| Puerta universal | `GlobalParameters` `RankGate.MinSponsoredMembers`, `RankGate.MinPersonalPointsWithSponsors`, `RankGate.MinPersonalPointsWithoutSponsors` | 3 / 9 / 12 | Admin → Global Parameters o base |
| Condición de pago (activo y puntos de equipo > 0) | `CalculateDailyResidualHandler.cs:197-199` | — | Código |
| Rango que persigue y aportes | `RangoActual.Persigue`, `AporteDePierna`, `AporteDeRama` (`RangoActual.cs:44-68`) | — | Código |
| Mínimo de consolidación | `GlobalParameters.DailyResidualConsolidationMinimum` | 100 | Admin → Global Parameters o base |
| Días de retención / días adelantados | `DailyPointsSnapshotWriter.DiasQueSeGuardan` / `DiasAdelantados` (`:29-30`) | 45 / 7 | Código |
| Horario | `MLMConquerorGlobalEdition.CommissionEngine/Program.cs:221-226`, `:258-262` | 00:30 NY diario (el día de ayer); lunes 03:00 NY la consolidación. Zona `HoraNuevaYork.Zona`, cola `commissions` | Código (se re-registra al arrancar el servicio) |
| Espera de la cola de piernas | `CalculateDailyResidualHandler.cs:46` | 120 s | Código |
| Umbral de lectura completa en la calificación | `RankQualificationService.FullScanThreshold` (`:174`) | 20 000 | Código |

### 6.2 Montos actuales (base LOCAL, `SELECT` del 29-nov-2026)

| Id | Tipo | `CurrentRank` | USD/día |
|----|------|---------------|---------|
| 7 | DTR - Silver | 1 | 4 |
| 8 | DTR - Gold | 2 | 10 |
| 9 | DTR - Platinum | 3 | 15 |
| 10 | DTR - Titanium | 4 | 25 |
| 11 | DTR - Jade | 5 | 40 |
| 12 | DTR - Pearl | 6 | 80 |
| 13 | DTR - Emerald | 7 | 150 |
| 14 | DTR - Ruby | 8 | 300 |
| 15 | DTR - Sapphire | 9 | 500 |
| 16 | DTR - Diamond | 10 | 750 |
| 17 | DTR - Double Diamond | 11 | 1 000 |
| 18 | DTR - Triple Diamond | 12 | 1 500 |
| 19 | DTR - Blue Diamond | 13 | 2 000 |
| 20 | DTR - Black Diamond | 14 | 3 000 |
| 21 | DTR - Royal | 15 | 4 000 |
| 22 | DTR - Double Royal | 16 | 5 000 |
| 23 | DTR - Triple Royal | 17 | 7 500 |
| 24 | DTR - Blue Royal | 18 | 10 000 |
| 25 | DTR - Black Royal | 19 | 15 000 |

Todos con `IsActive = 1`, `IsPaidOnSignup = 0`, `ResidualOverCommissionType = 0` y categoría 3. Consulta para verificar en cualquier base (la segunda debe volver vacía):

```sql
SELECT Id, Name, IsActive, CurrentRank, Amount
FROM CommissionTypes WHERE ResidualBased = 1 AND IsPaidOnSignup = 0 AND ResidualOverCommissionType = 0 ORDER BY CurrentRank;

SELECT CurrentRank, COUNT(*) FROM CommissionTypes
WHERE IsActive = 1 AND ResidualBased = 1 AND IsPaidOnSignup = 0 AND ResidualOverCommissionType = 0 AND CurrentRank > 0
GROUP BY CurrentRank HAVING COUNT(*) > 1;
```

---

## 7. Dónde revisar si hay un error

| Síntoma | Dónde mirar |
|---------|-------------|
| No se pagó el residual de un día a nadie | 1) Dashboard de Hangfire, job `daily-residual`: ¿corrió?, ¿falló? (un error real ahora deja el job fallido con `CalculoFallidoException`). ¿Tiene `NextExecution`? Si está vacío, el recurrente quedó envenenado de antes de 34d64ee (ver §7.1, riesgo 9). 2) Log del CommissionEngine: `DailyResidual failed: [código] ...` o `DailyResidual yyyy-MM-dd: ALREADY_CALCULATED`. 3) La marca: `SELECT * FROM CommissionPeriodRuns WHERE Bonus = 'DailyResidual' ORDER BY PeriodStart DESC` (`RecordsCreated = 0` = día calculado sin pagos). 4) `SELECT CAST(EarnedDate AS date) d, COUNT(*), SUM(Amount) FROM DailyResidualEarnings GROUP BY CAST(EarnedDate AS date) ORDER BY d DESC`. 5) ¿Se apagaron los tipos? La respuesta lo dice en `SkippedReasons` |
| `AMBIGUOUS_RESIDUAL_TYPES` | Dos tipos DTR activos con el mismo `CurrentRank` (el mensaje trae los Ids). Apagar uno o cambiar su `CurrentRank` (consulta de §6.2) y volver a correr el día **antes de que acabe el día siguiente** |
| `PERIOD_NOT_RECOMPUTABLE`, `PERIOD_NOT_CLOSED`, `FUTURE_PERIOD` | Solo se calcula el día que acaba de cerrar. Un día que no se calculó a tiempo ya no se puede calcular (ver §7.1, riesgo 10) |
| `CALCULATION_IN_PROGRESS` | Hay otra corrida del residual con el candado (job y endpoint, o dos instancias). Esperar a que termine; Hangfire reintenta el job solo. Ver quién lo tiene: `SELECT * FROM sys.dm_tran_locks WHERE resource_type = 'APPLICATION'` |
| No se le pagó a un miembro concreto | Su fila en la foto de ese día: `SELECT * FROM DailyPointsSnapshots WHERE MemberId = '...' AND SnapshotDate = '...'`. Revisar en orden `MemberType`, `AccountStatus` (= 1), `MeetsGate`, `QualifiedRankId`, `DualTeamPoints`/`EnrollmentPoints` > 0 y `ResidualAmount`. Con rango y `ResidualAmount = 0`: falta un tipo activo con ese `CurrentRank` o su `Amount` es 0. Desde las pantallas: admin → perfil → Dual Team → Residuals → "Puntos por día" |
| Se cobró dos veces el mismo día | `DailyResidualEarnings` por `BeneficiaryMemberId` y `Notes` (la fecha del periodo va en `Notes`). Desde 063555f no debería pasar: candado, marca en el mismo guardado que los pagos e índice único `(Bonus, PeriodStart)`. Los pagos anteriores a esos cambios pueden llevar la fecha de la corrida en lugar de la del periodo |
| La foto no tiene el día | ¿Terminó con un código de periodo, `CALCULATION_IN_PROGRESS`, `AMBIGUOUS_RESIDUAL_TYPES` o `ALREADY_CALCULATED`? En esos casos no escribe la foto. ¿Lanzó excepción la escritura? (log y Hangfire). `SELECT SnapshotDate, COUNT(*) FROM DailyPointsSnapshots GROUP BY SnapshotDate ORDER BY 1`. `SoloFoto` solo sirve para el día que cerró y sin marca; no regenera la foto de un día ya calculado |
| La foto tiene un día con la fecha "equivocada" | CORREGIDO: antes el día era `Now.Date` del servidor a las 02:00 UTC y dependía de la zona horaria del servidor. Ahora el job corre a las 00:30 NY y escribe el día de ayer en Nueva York, sin depender del servidor. Si aún pasa, mirar el log `DailyResidualJob started at ... for yyyy-MM-dd` y si hubo una corrida manual con `periodDate` (§7.1) |
| Quedó una tabla `DailyPointsSnapshots_Carga_yyyyMMdd` suelta | La corrida se cortó entre la carga y el `finally` (proceso muerto, timeout). Se borra sola si vuelve a correr **ese mismo día**. Si no, comprobar que no hay ninguna corrida en curso y `DROP TABLE dbo.DailyPointsSnapshots_Carga_yyyyMMdd`. Listar: `SELECT name FROM sys.tables WHERE name LIKE 'DailyPointsSnapshots[_]Carga%'` |
| Error en `SWITCH` ("partition ... not empty", "check constraint", "filegroup") | El `TRUNCATE` del día y el `SWITCH` van en la misma transacción. Revisar si alguien cambió columnas, índices o compresión de `DailyPointsSnapshots` sin tocar el escritor: la carga se crea con `SELECT TOP (0) *` y su clave se crea a mano (`DailyPointsSnapshotWriter.cs:146-150`). Un índice nuevo en la tabla principal obliga a crearlo también en la carga |
| Hay más de 45 días o crece sin parar | Fronteras: `SELECT CAST(v.value AS date) FROM sys.partition_range_values v JOIN sys.partition_functions f ON f.function_id = v.function_id WHERE f.name = 'pf_DailyPointsSnapshots' ORDER BY 1`. Los días viejos solo salen cuando corre el escritor |
| Desaparecieron días recientes de la foto | Antes, una corrida con `periodDate` futuro borraba todo lo anterior a `futuro − 44`; desde 063555f un día futuro se rechaza (`FUTURE_PERIOD`). Si pasa, revisar fronteras de partición y si alguien corrió el escritor a mano |
| Lock / timeout al empezar | `LegPointMaintenance.DrainAsync` no consiguió el candado de la cola en 120 s. Revisar `DualLegDeltas`, `DualLegDeltaDeadLetters` y el job `apply-dual-leg-deltas` del BizCenter (cada minuto) |
| El residual paga un rango distinto al de la pantalla de rangos | El residual paga el rango **actual** (`RangoActual`), no el de por vida. Comparar `QualifiedRankId` de la foto con el dashboard de rangos ([rank-engine.md](rank-engine.md)) |
| La consolidación no pasa a `CommissionEarnings` | ¿La suma del miembro es ≥ `DailyResidualConsolidationMinimum`? Log `DailyResidualConsolidationJob: completed — consolidated=..., skipped=..., failed=...`. Las filas de una tanda con error siguen `Pending` y el job queda fallido en Hangfire. Si falla con "No daily residual commission type exists", no hay ningún tipo DTR en la base |
| Pantalla de "puntos por día" lenta | Día pasado: lectura por la clave (medido de 0,00 a 0,12 s con el millón). Lo lento suele ser la **fila de ahora**, que calcula en vivo la calificación del miembro (`DailyPointsHistoryService.EnVivoAsync`, `DailyPointsHistoryService.cs:129-162`). Medir con `--medir-foto` y `--sql-lentos` en el emulador |
| Árbol o visualizador de un día pasado con ceros | Quien no tiene foto ese día se muestra con 0 puntos y estado `unqualified` (`DailyPointsHistoryService.cs:186-193` y `ApplyToVisualizerAsync`, `:235-255`). Revisar si el día existe en la foto |
| Piernas de un día pasado con un tope distinto al de hoy | Es lo esperado: el tope es el del rango que se perseguía ese día (`PursuedRankId` de la foto, `DailyPointsHistoryService.GetLegsWithCapAsync`, `:216-233`), igual en el BizCenter y el admin. Sin foto ese día: piernas en 0 y sin tope |
| La foto tarda mucho más de 67 s | Usar `--foto-desglose`: calificación, lecturas o escritura. Revisar `tempdb` (`SORT_IN_TEMPDB`) y el modelo de recuperación (la carga con `TABLOCK` sobre un montón es de registro mínimo solo en `SIMPLE` o `BULK_LOGGED`) |

### 7.1 Riesgos conocidos del código

1. **Corrida manual con `periodDate` = día pasado D** — **CORREGIDO (29-nov-2026, commit 063555f).** Solo se calcula el día que acaba de cerrar (`ReglasDePeriodo.ValidarDiaDelResidual`); un día anterior responde `PERIOD_NOT_RECOMPUTABLE`, así que ya no se paga un día pasado con los datos de hoy (lo que quedaba abierto del arreglo de `EarnedDate` de 2f367af).
2. **`periodDate` futuro** en el endpoint manual — **CORREGIDO (29-nov-2026, commit 063555f).** Un día futuro responde `FUTURE_PERIOD` (y hoy, `PERIOD_NOT_CLOSED`), también en `SoloFoto`: la limpieza de 45 días ya no puede borrar la foto real.
3. **Dos corridas a la vez** (job y endpoint) — **CORREGIDO (29-nov-2026, commit 063555f).** Candado `CandadoDeCalculo` (`sp_getapplock` de sesión por bono) antes de mirar la marca; la segunda sale con `CALCULATION_IN_PROGRESS` y no toca la tabla `_Carga_`. El índice único `(Bonus, PeriodStart)` de `CommissionPeriodRuns` es la segunda barrera.
4. **Un día sin ningún pago no queda marcado** — **CORREGIDO (29-nov-2026, commit 063555f).** La marca `DailyResidual` se escribe en `CommissionPeriodRuns` en el mismo guardado que los pagos, también con cero pagos; volver a correr ese día da `ALREADY_CALCULATED`.
5. **Zona horaria** — **CORREGIDO (29-nov-2026, commit 2f367af).** Antes el cron estaba en UTC y el día se tomaba de la hora del servidor. Ahora el cron va en `HoraNuevaYork.Zona` (00:30 NY), `Now` es hora de Nueva York sin depender del servidor (`MLMConquerorGlobalEdition.SharedKernel/HoraNuevaYork.cs`) y el job calcula y fecha el día que cerró (ayer), igual que mide el emulador con `--medir-foto`.
6. **Apagar todos los tipos DTR apagaba también la foto** — **CORREGIDO (29-nov-2026, commit 063555f).** Sin DTR activos el día se calcula igual: foto sin pagos, día marcado y aviso en `SkippedReasons`; el historial y el selector de día siguen teniendo ese día.
7. **Piernas de un día pasado distintas en los dos portales** — **CORREGIDO (29-nov-2026, commit 063555f).** BizCenter y admin usan el mismo servicio (`DailyPointsHistoryService.GetLegsWithCapAsync`) con el tope del rango que se perseguía ese día (`PursuedRankId` de la foto); el BizCenter devuelve además el tope en vivo cuando no hay `day`.
8. **Dashboard de Hangfire sin filtro de autorización** — **CORREGIDO (29-nov-2026, commit 063555f).** Usa `HangfireAdminAuthorizationFilter` del BizCenter: Admin o SuperAdmin, y solo en Development también peticiones locales (`Program.cs:205-212`).
9. **Recurrente `daily-residual` envenenado por `JobLoadException`** — **CORREGIDO en el código (29-nov-2026, commit 34d64ee); queda un paso de despliegue abierto.** Se registraba con la clase de CommissionEngine; cuando otro servicio tomaba el turno del planificador no podía cargar el tipo y a los 5 intentos el recurrente quedaba sin `NextExecution` (no corrían residual, Matching ni Rank Achievement). Ahora se registra con `IDailyResidualJob` (Repository) y cola `commissions` explícita. **Abierto:** en las bases donde ya quedó envenenado hay que limpiar los registros de Hangfire después de desplegar (SQL en el mensaje del commit 34d64ee y en [rank-engine.md](rank-engine.md)). Los demás recurrentes que siguen con este fallo (por ejemplo `boost-bonus-sweep` del CommissionEngine) se listan en [README.md](README.md).
10. **Un día que no se calcula a tiempo se pierde** — **ABIERTO (consecuencia aceptada de 063555f).** El residual lee el estado de hoy, así que solo se puede calcular el día que acaba de cerrar. Si el job de las 00:30 y sus reintentos fallan hasta la medianoche siguiente (por ejemplo, por `AMBIGUOUS_RESIDUAL_TYPES` sin corregir), ese día queda sin pagos, sin foto y sin marca, y responde `PERIOD_NOT_RECOMPUTABLE`. Recuperarlo exigiría calcular con la foto o con datos históricos, que hoy no existe. Vigilar el job fallido en el panel de Hangfire.
11. **Consolidación al vuelo sin ningún DTR** — **ABIERTO (a propósito).** La semanal falla con mensaje claro, pero `CommissionBalanceService` conserva el respaldo del Id 1 para no frenar el cobro de una renovación (`CommissionBalanceService.cs:378-386`). Solo pasa si se borran todos los tipos DTR de la base.

---

## 8. Dónde modificar

| Quiero cambiar… | Archivo / tabla | Pruebas a correr |
|-----------------|-----------------|------------------|
| El monto de un rango | `CommissionTypes.Amount` (admin o base). Para el seed de bases nuevas: `CommissionTypeSeedConfiguration.cs:251-269` + migración | `CalculateDailyResidualHandlerTests` |
| Encender/apagar el residual o un rango | `CommissionTypes.IsActive` (nunca appsettings) | `CalculateDailyResidualHandlerTests.Con_todos_los_tipos_apagados_escribe_la_foto_sin_pagos_y_marca_el_dia` |
| Qué tipo paga qué rango | `CommissionTypes.CurrentRank`; qué es un DTR y el conflicto de rangos en `TiposDelResidual.cs` | `CalculateDailyResidualHandlerTests.Dos_tipos_activos_con_el_mismo_rango_es_un_error_de_configuracion_claro`, `Un_tipo_de_Matching_no_cuenta_como_tipo_del_residual`, `CommissionTypesControllerTests` (AdminAPI) |
| Requisitos o topes de un rango | `RankRequirements` (y su seed `RankRequirementConfiguration.cs`); fórmula de topes en `RankCaps.cs` | `CalculateDailyResidualHandlerTests` (topes, Titanium, rango más alto) y las pruebas del motor de rangos ([rank-engine.md](rank-engine.md)) |
| La puerta universal | `GlobalParameters RankGate.*`; la fórmula en `RankQualificationService` | `CalculateDailyResidualHandlerTests.Sin_la_puerta_universal_no_hay_rango_ni_residual` + pruebas de rango |
| La condición de pago (estado, puntos > 0, exigir membresía) | `CalculateDailyResidualHandler.cs:197-199` | `CalculateDailyResidualHandlerTests` |
| La regla del rango que se persigue | `RangoActual.Persigue` (`RangoActual.cs:44-52`) | `CalculateDailyResidualHandlerTests.La_foto_guarda_sponsor_upline_pierna_...` |
| Cómo se calcula el aporte a upline/sponsor | `RangoActual.AporteDePierna` / `AporteDeRama` (`RangoActual.cs:55-68`) y su uso en `CalculateDailyResidualHandler.cs:224-235` | Ídem |
| Días de retención de la foto | `DailyPointsSnapshotWriter.DiasQueSeGuardan` (`:29`). Lo usan el escritor, el historial y el selector (`DailyPointsSnapshotWriter.PrimerDiaConservado` en `DailyPointsHistoryService.cs:92`, `:166`). Revisar los textos `Points.HistoryTitle` ("últimos 45 días") en los 9 `.resx` | `CalculateDailyResidualHandlerTests.La_foto_de_un_dia_se_reemplaza_y_la_de_hace_mas_de_45_dias_sale`, `FotoDiariaDePuntosTests` (incluida la de SQL Server) |
| Agregar una columna a la foto | Entidad `DailyPointsSnapshot.cs`, configuración, migración, el armado en el manejador (`CalculateDailyResidualHandler.cs:146-178`) **y** el escritor: `Estructura()` y la fila de `CargarAsync` (`DailyPointsSnapshotWriter.cs:205-220`, `:225-262`). Si falta en el escritor, la columna queda en su valor por defecto sin error | `FotoDiariaDePuntosTests.En_SQL_Server_reescribir_un_dia_...` (verifica que las columnas viajan en la carga masiva) |
| Agregar un índice a `DailyPointsSnapshots` | Migración **y** `IndexarCargaAsync` (`DailyPointsSnapshotWriter.cs:146-150`): `SWITCH` exige los mismos índices en la carga | Prueba de SQL Server de `FotoDiariaDePuntosTests` |
| Horario o registro de los jobs | `MLMConquerorGlobalEdition.CommissionEngine/Program.cs:221-226`, `:258-262` (zona `HoraNuevaYork.Zona`, cola `commissions`, `daily-residual` con `IDailyResidualJob`); el día que calcula, `ReglasDePeriodo.DiaCerrado` | `DailyResidualJobTests`, `RegistroDelResidualTests`, `RegistroDeLosJobsTests` (y revisar en el dashboard después de desplegar) |
| Qué día se puede calcular | `ReglasDePeriodo.ValidarDiaDelResidual` (`ReglasDePeriodo.cs:38-51`) | `CalculateDailyResidualHandlerTests.Solo_se_calcula_el_dia_que_acaba_de_cerrar`, `Sin_fecha_calcula_el_dia_que_acaba_de_cerrar` |
| Qué resultado hace fallar el job | `ResultadoDelJob.Esperados` (`ResultadoDelJob.cs:29-36`) y `DailyResidualJob.cs:40-81` | `JobsQueFallanTests` |
| Mínimo de consolidación | `GlobalParameters.DailyResidualConsolidationMinimum` | `DailyResidualConsolidationJobTests` |
| Tipo con que se acredita la consolidación | `TiposDelResidual.TipoDeConsolidacionAsync` (`TiposDelResidual.cs:65-80`), usado por la semanal y por Billing | `JobsQueFallanTests.La_consolidacion_acredita_en_el_DTR_del_rango_mas_bajo_...`, `Sin_ningun_DTR_la_consolidacion_falla_...`, `UnSoloMotorDeRenovacionTests` (Billing) |
| Qué muestra la pantalla de puntos por día | `DailyPointsHistoryService.cs` (DTO `DailyPointsRowView`) y `DailyPointsHistory.razor` | `FotoDiariaDePuntosTests` |
| Cómo se pinta un día pasado en los árboles | `DailyPointsHistoryService.ApplyToDualTreeAsync` / `ApplyToVisualizerAsync` (`:174-255`); piernas y tope de un día pasado, `GetLegsWithCapAsync` (`:216-233`) | `FotoDiariaDePuntosTests` (árbol binario, visualizador y `Las_piernas_de_un_dia_pasado_traen_el_tope_del_rango_que_perseguia_ese_dia_igual_en_los_dos_portales`) |
| La marca de "día calculado" | `YaCalculadoAsync` (`CalculateDailyResidualHandler.cs:283-291`) y el guardado de pagos y marca (`:254-266`); tabla `CommissionPeriodRuns` (`20261128233821_MarcaDePeriodoCalculado.cs`) | `CalculateDailyResidualHandlerTests.No_se_calcula_dos_veces_el_mismo_dia`, `Un_dia_sin_pagos_queda_marcado_y_no_se_vuelve_a_calcular`, `Los_pagos_y_la_marca_del_dia_van_juntos`, `Solo_la_foto_no_reescribe_la_foto_de_un_dia_ya_calculado` |
| El candado | `CandadoDeCalculo.cs` (uno por bono, sin espera) | `SqlServerCandadoDeCalculoTests.Una_segunda_corrida_del_mismo_bono_no_entra_hasta_que_termina_la_primera` (SQL Server) |

---

## 9. Pruebas y rendimiento

### 9.1 Pruebas existentes

| Proyecto / clase | Pruebas | Base |
|------------------|---------|------|
| `MLMConquerorGlobalEdition.CommissionEngine.Tests/Features/CalculateDailyResidualHandlerTests.cs` | `Con_todos_los_tipos_apagados_escribe_la_foto_sin_pagos_y_marca_el_dia`, `Un_dia_sin_pagos_queda_marcado_y_no_se_vuelve_a_calcular`, `Los_pagos_y_la_marca_del_dia_van_juntos`, `No_se_calcula_dos_veces_el_mismo_dia`, `Paga_Silver_cuando_califica_Silver_y_guarda_la_foto_del_rango_actual`, `Los_puntos_por_encima_del_tope_de_una_rama_no_cuentan`, `Titanium_pide_tambien_Enrollment_Team`, `Paga_solo_el_rango_mas_alto_que_califica`, `Sin_la_puerta_universal_no_hay_rango_ni_residual`, `Los_clientes_externos_no_cobran_residual`, `La_foto_del_dia_lleva_a_todos_los_miembros_con_los_numeros_del_pago`, `La_foto_guarda_sponsor_upline_pierna_estadisticas_y_lo_que_cada_uno_aporta_al_rango_que_persigue_su_upline`, `Solo_la_foto_escribe_la_foto_con_lo_que_ganaria_y_no_crea_pagos_ni_marca_el_dia`, `Solo_la_foto_no_reescribe_la_foto_de_un_dia_ya_calculado`, `Dos_tipos_activos_con_el_mismo_rango_es_un_error_de_configuracion_claro`, `Un_tipo_de_Matching_no_cuenta_como_tipo_del_residual`, `El_dia_que_cerro_calculado_al_dia_siguiente_fecha_el_pago_dentro_de_ese_dia`, `Sin_fecha_calcula_el_dia_que_acaba_de_cerrar`, `Solo_se_calcula_el_dia_que_acaba_de_cerrar` (futuro, hoy y anterior a ayer), `La_foto_de_un_dia_se_reemplaza_y_la_de_hace_mas_de_45_dias_sale` | En memoria |
| `MLMConquerorGlobalEdition.CommissionEngine.Tests/Jobs/DailyResidualJobTests.cs` | `El_dia_cerrado_es_el_anterior_a_la_corrida` (incluye cambio de mes, de año y la noche del cambio a horario de verano), `Pasa_el_dia_cerrado_a_los_tres_calculos` (residual, Matching y Rank Achievement reciben el mismo día) | En memoria (mocks) |
| `MLMConquerorGlobalEdition.CommissionEngine.Tests/Jobs/JobsQueFallanTests.cs` | Un error real del residual falla el job y no corre Matching ni Rank Achievement; otra corrida en curso falla el job; el día ya calculado no es error; un error del Matching falla el job después del Rank Achievement; tipo de la consolidación (DTR del rango más bajo, sin DTR falla) | En memoria (mocks) |
| `MLMConquerorGlobalEdition.CommissionEngine.Tests/Jobs/RegistroDelResidualTests.cs`, `RegistroDeLosJobsTests.cs` | `daily-residual` se registra con `IDailyResidualJob` y cola `commissions`; todos los recurrentes con cola explícita; el panel tiene el filtro Admin/SuperAdmin | Sin base (revisan el código y los tipos) |
| `MLMConquerorGlobalEdition.CommissionEngine.Tests/Features/SqlServerCandadoDeCalculoTests.cs` | `Una_segunda_corrida_del_mismo_bono_no_entra_hasta_que_termina_la_primera` | SQL Server |
| `MLMConquerorGlobalEdition.Domain.Tests/HoraNuevaYorkTests.cs` | Hora de Nueva York: UTC−5 en invierno y UTC−4 en verano, entrada y salida del horario de verano, cambio de mes distinto al de UTC, `AUtc` inversa de `DesdeUtc`, zona propia de respaldo | Sin base |
| `MLMConquerorGlobalEdition.CommissionEngine.Tests/Features/SqlServerVaciarAntesDeLeerTests.cs` | `El_residual_diario_vacia_la_cola_antes_de_calcular` | SQL Server, en una transacción que se deshace |
| `MLMConquerorGlobalEdition.CommissionEngine.Tests/Features/DailyResidualConsolidationJobTests.cs` | 7 pruebas de la consolidación (mínimo, campos de pago, idempotencia, varios miembros, reloj) | En memoria |
| `MLMConquerorGlobalEdition.BizCenter.Tests/Reportes/FotoDiariaDePuntosTests.cs` | `El_historial_trae_la_fila_de_ahora_y_los_45_dias_del_mas_nuevo_al_mas_viejo`, `El_arbol_binario_de_un_dia_pasado_muestra_los_puntos_y_el_estado_de_ese_dia`, `El_visualizador_de_un_dia_pasado_muestra_los_puntos_de_inscripcion_de_ese_dia`, `Las_piernas_de_un_dia_pasado_traen_el_tope_del_rango_que_perseguia_ese_dia_igual_en_los_dos_portales` (en memoria) y `En_SQL_Server_reescribir_un_dia_lo_reemplaza_y_el_de_hace_mas_de_45_dias_sale` (`[SqlServerFact]`: reemplazo del día, salida de los 45, fronteras de partición y columnas de la carga masiva) | Mixta |
| `MLMConquerorGlobalEdition.BizCenter.Tests/Reportes/DailyResidualHistoryTests.cs`, `DailyResidualReportServiceTests.cs`, `ResidualesDiariosEndpointTests.cs`, `SqlServerResidualesTests.cs` | Historial de pagos por año/mes, totales y endpoint | Mixta |

Las pruebas `[SqlServerFact]` se saltan si no hay SQL Server alcanzable o si la base no está migrada. Por defecto usan `Server=.;Database=MLMConquerorGlobalEditionDb;integrated security=true;...`; la variable `MLM_TEST_SQLSERVER` cambia la cadena (`MLMConquerorGlobalEdition.BizCenter.Tests/Reportes/SqlServerReportes.cs:45-53`). Cada prueba abre una transacción y la deshace. **Ojo:** la prueba del escritor escribe días de 2031, y dentro de su transacción la limpieza de 45 días vacía todas las particiones anteriores; al deshacerse, no queda nada. No apuntar `MLM_TEST_SQLSERVER` a la base de escala ni a una remota.

Cómo correrlas:

```powershell
dotnet test MLMConquerorGlobalEdition.CommissionEngine.Tests --filter "FullyQualifiedName~CalculateDailyResidualHandlerTests|FullyQualifiedName~DailyResidualJobTests|FullyQualifiedName~DailyResidualConsolidationJobTests|FullyQualifiedName~SqlServerVaciarAntesDeLeerTests|FullyQualifiedName~JobsQueFallanTests|FullyQualifiedName~RegistroDelResidualTests|FullyQualifiedName~RegistroDeLosJobsTests|FullyQualifiedName~SqlServerCandadoDeCalculoTests"
dotnet test MLMConquerorGlobalEdition.Domain.Tests --filter "FullyQualifiedName~HoraNuevaYorkTests"
dotnet test MLMConquerorGlobalEdition.BizCenter.Tests --filter "FullyQualifiedName~FotoDiariaDePuntosTests|FullyQualifiedName~DailyResidual|FullyQualifiedName~Residuales"
```

### 9.2 Rendimiento medido (base de escala, 1 000 003 miembros, emulador `--medir-foto --foto-desglose`)

| Paso | Tiempo |
|------|--------|
| Foto completa (armar y escribir), `SoloFoto` | **67 s** (antes 126 s) |
| Calificación de todos (`GetQualificationInputsForManyAsync`) | ~22 s |
| Escritura sola (carga + clave + SWITCH + limpieza) | ~22 s (antes 53 s, cuando se cargaba directo en la tabla y las lecturas esperaban todo ese tiempo) |
| Lecturas planas (perfiles, estadísticas, árboles, membresías) | ~23 s |
| Pantallas de un día pasado (historial, selector, piernas, nodo, visualizador) para la raíz y un miembro mediano | 0,00 a 0,12 s |

Fuentes: mensaje del commit 73c13a9 y comentarios de `DailyPointsSnapshotWriter.cs:20-23` y `CalculateDailyResidualHandler.cs:88-89`. El desglose de las lecturas (~23 s) es la diferencia aproximada entre el total y los otros dos pasos; no aparece como una medición separada en el código. La fila "de ahora" del historial calcula en vivo y no está incluida en el rango de 0,00 a 0,12 s.
