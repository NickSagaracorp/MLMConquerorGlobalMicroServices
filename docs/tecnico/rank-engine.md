# Motor de rangos (Rank Engine) y Rank Achievement Bonus

**Alcance:** cómo se calcula, guarda, re-evalúa y consume el rango de un ambassador (calificado, de por vida, el que persigue), los topes por pierna y por rama, la cola y el barrido de evaluación, los certificados, las pantallas de rangos, y el Rank Achievement Bonus (bono por lograr un rango calificándolo días seguidos). No cubre el cálculo del Daily Residual ni la mecánica común de comisiones: ver [comisiones-general.md](comisiones-general.md) y [daily-residual.md](daily-residual.md).

**Última revisión:** 29-nov-2026, HEAD `65d9ae4` (incluye las correcciones del commit `34d64ee`; horarios y fechas en hora de Nueva York)

Todas las rutas de archivo son relativas a la raíz del repositorio. Los valores de la escalera se leyeron con `SELECT` de la base LOCAL (`MLMConquerorGlobalEditionDb`, última migración `20261129140036_FotoDiariaConArbolesYEstadisticas`) y coinciden con los seeds.

---

## 1. Qué es y cómo funciona

### 1.1. Los cinco "rangos" de un miembro

En el código conviven varias nociones de rango. Confundirlas es la causa más común de "la pantalla dice una cosa y la comisión otra".

| Concepto | Qué es | Dónde se calcula / guarda | ¿Puede bajar? |
|---|---|---|---|
| **Rango calificado (actual)** | El rango más alto (`SortOrder > 0`, activo) cuyo requisito cumple HOY la foto del miembro. Se calcula en vivo; no se guarda salvo en la foto diaria del residual. | `MLMConquerorGlobalEdition.Repository/Services/Ranks/RangoActual.cs:29` (residual y foto) y `MLMConquerorGlobalEdition.Repository/Services/Ranks/RankComputationService.cs:19` (pantallas) | Sí, cada día |
| **Rango de por vida (lifetime)** | La fila viva (`IsDeleted = 0`) de mayor `SortOrder` en `MemberRankHistories`. El motor solo inserta rangos por encima del actual, así que no baja nunca. | `MLMConquerorGlobalEdition.RankEngine/Features/EvaluateRank/EvaluateRankHandler.cs:59` y `MLMConquerorGlobalEdition.Repository/Queries/MemberRankQueries.cs:106` (`GetLifetimeRanksAsync`) | Solo por override del admin (§3.3), que borra lógicamente las filas de encima |
| **Rango vigente del historial** | La fila viva de `MemberRankHistories` con el `AchievedAt` más reciente. Coincide con el de por vida (el override del admin deja los dos en el rango fijado). Lo usan reportes "Current Rank" y el panel global del admin. | `MLMConquerorGlobalEdition.Repository/Queries/MemberRankQueries.cs:60` (`CurrentRankRows`); todas parten de `LiveRankHistories` (`:56`) | Solo por acción manual |
| **Rango que persigue** | El siguiente por encima del calificado; el más bajo (Silver) si no califica ninguno; el mismo si ya está en el tope. Lo usa la foto diaria para calcular aportes al upline. | `MLMConquerorGlobalEdition.Repository/Services/Ranks/RangoActual.cs:44` | Sigue al calificado |
| **Rango logrado para el bono** | El `SortOrder` más alto por el que ya se pagó (o se sembró) el Rank Achievement Bonus. | `MemberRankAchievementStates.HighestAwardedSortOrder` (`MLMConquerorGlobalEdition.Domain/Entities/Rank/MemberRankAchievementState.cs:15`) | No |

Diferencia clave: el **ascenso de por vida es inmediato** (basta una evaluación en que califique), mientras que el **Rank Achievement Bonus exige calificar días seguidos** (`LifetimeHoldingDuration`). Un miembro puede verse "Jade de por vida" y no haber cobrado aún el bono de Jade. Decisión de Nick (29-nov-2026): es correcto así; el rango de por vida es solo lograr el rango y el bono de ese rango es por días seguidos.

### 1.2. Cómo se califica un rango

Cada rango tiene filas en `RankRequirements`; **solo cuenta la de menor `LevelNo`** (`EvaluateRankHandler.cs:94-97`, `RangoActual.cs:21`). La evaluación es una función pura sobre una "foto" (`RankQualificationInputs`, `MLMConquerorGlobalEdition.Repository/Services/Ranks/RankQualificationInputs.cs:8`):

`MLMConquerorGlobalEdition.Repository/Services/Ranks/RankQualificationService.cs:328-358`

```
califica = PuertaUniversal
         ∧ (TeamPoints ≤ 0        ∨ DT_elegible ≥ TeamPoints)
         ∧ (EnrollmentTeam ≤ 0    ∨ ET_elegible ≥ EnrollmentTeam)
         ∧ (ExternalMembers ≤ 0   ∨ externos ≥ ExternalMembers)
         ∧ (PersonalPoints ≤ 0    ∨ MemberStatistics.PersonalPoints ≥ PersonalPoints)
         ∧ (SalesVolume ≤ 0       ∨ ventas ≥ SalesVolume)
```

Un umbral `≤ 0` desactiva ese eje.

| Eje | De dónde sale el dato | Archivo |
|---|---|---|
| **Puerta universal** | `(patrocinados ≥ MinSponsoredMembers ∧ PCP ≥ MinPersonalPointsWithSponsors) ∨ PCP ≥ MinPersonalPointsWithoutSponsors`. Hoy: `(≥3 ∧ ≥9) ∨ ≥12`. Patrocinados = todos los `MemberProfiles` con `SponsorMemberId` = el miembro (cualquier tipo y estado). | `RankQualificationService.cs:365-373`, parámetros en `RankGateParameters.cs:10-16` |
| **PCP** (Personal Customer Points) | Suma de `Products.QualificationPoins` de las líneas del `LastOrderId` de cada suscripción `Active` del propio miembro y de sus patrocinados directos (pedidos distintos). | `MLMConquerorGlobalEdition.Repository/Services/Ranks/PersonalCustomerPointsService.cs:17-51` |
| **Dual Team (DT)** | `DualTeamTree.LeftLegPoints` / `RightLegPoints` (decimal truncado a int). | `RankQualificationService.cs:291-294` |
| **Enrollment Team (ET)** | Cada hijo directo en `GenealogyTree` (`ParentMemberId`) es una rama; su valor es `MemberStatistics.EnrollmentPoints` del hijo (0 si no tiene fila). | `MLMConquerorGlobalEdition.Repository/Services/Ranks/EnrollmentTeamPointsService.cs:16-36` |
| **PersonalPoints** | `MemberStatistics.PersonalPoints` (lo que aportan sus suscripciones activas). | `RankQualificationService.cs:298-300` |
| **ExternalMembers** | Patrocinados directos con `MemberType = ExternalMember`. | `RankQualificationService.cs:302-303` |
| **SalesVolume** | Suma de `Orders.TotalAmount` en estado `Completed` del miembro. | `RankQualificationService.cs:305-307` |

**Columnas que NO se evalúan** aunque existan y se editen en el admin: `SponsoredMembers` (lo gobierna solo la puerta), `PlacementQualifiedTeamMembers`, `EnrollmentQualifiedTeamMembers`, `DailyBonus`, `MonthlyBonus`. La pantalla de requisitos del admin las marca como **(info)** en la tabla y en un bloque "Informative only — no effect" del formulario (`MLMConquerorGlobalEdition.AdminWeb/Components/Pages/AdminRankRequirements.razor`), y al editar conserva `MonthlyBonus` (antes lo mandaba en 0). `RankBonus` y `LifetimeHoldingDuration` solo los usa el Rank Achievement Bonus (§1.6).

### 1.3. Topes por pierna (DT) y por rama (ET)

Única copia de las cuentas: `MLMConquerorGlobalEdition.Repository/Services/Ranks/RankCaps.cs`.

| Cálculo | Fórmula | Archivo |
|---|---|---|
| Tope de pierna DT | `round(MaxTeamPointsPerBranch × TeamPoints)`; 0 = sin tope | `RankCaps.cs:17-20` |
| DT elegible | `min( min(izq, tope) + min(der, tope), TeamPoints )` | `RankCaps.cs:32-43` |
| Tope de rama ET | `round(MaxEnrollmentTeamPointsPerBranch × EnrollmentTeam)`; 0 = sin tope | `RankCaps.cs:26-29` |
| ET elegible | `min( Σ min(rama, tope), EnrollmentTeam )` | `RankCaps.cs:57-68` |
| ¿Cruza un umbral DT? (vaciado de piernas, §1.5) | algún requisito con DT elegible nuevo ≥ `TeamPoints` y viejo < `TeamPoints` | `RankCaps.cs:50-54` (`CrossesDualTeamThreshold`); el SQL del vaciado repite la cuenta (paso 7 de `LegPointMaintenance.cs:557`) |
| Aporte de una pierna al upline (foto diaria) | `min(min(pierna, tope), TeamPoints)` del rango que persigue el upline | `RangoActual.cs:55-60` |
| Aporte de una rama al sponsor (foto diaria) | `min(min(rama, tope), EnrollmentTeam)` del rango que persigue el sponsor | `RangoActual.cs:63-68` |

`Math.Round` de .NET redondea al par en los .5 (87,5 → 88).

Ejemplos con los valores actuales:

- **Titanium** (DT 350, tope 0,5 → 175 por pierna): piernas 300/100 → 175 + 100 = 275 < 350 → no califica DT aunque el total bruto sea 400.
- **Silver** (ET 18, tope 0,66 → 12 por rama): ramas 10 y 10 → 20, se recorta a 18 → califica ET. Una sola rama de 30 → 12 → no califica.

### 1.4. Evaluación y ascenso (`EvaluateRankHandler`)

`MLMConquerorGlobalEdition.RankEngine/Features/EvaluateRank/EvaluateRankHandler.cs:49-231`

1. Lee el rango de por vida (mayor `SortOrder` en historial, sin borrados) (`:59-66`).
2. Candidatos: rangos activos con `SortOrder` mayor (`:69-74`). Si no hay, termina.
3. Carga la foto UNA vez y evalúa todos los candidatos (`:99-100`, `RankQualificationService.cs:40-60`).
4. Toma el candidato calificado de mayor `SortOrder`, sin cortar en el primero que falla (`:111-117`): la calificación no se asume monótona.
5. **Salto de rangos:** inserta una fila en `MemberRankHistories` por cada rango intermedio que también califica, encadenando `PreviousRankId` y sumando 1 s a cada `AchievedAt` (`:142-177`). Si ninguno intermedio califica, inserta solo el más alto (`:183-196`).
6. Invalida la caché `member:{id}:rank` (`:201`) y encola notificaciones (push, correo, push a 10 niveles de upline de inscripción + padre binario) en Hangfire, cola `rank` (`:207-218`, `:244-263`).
7. **No genera certificados** (se generan bajo demanda, §2.4).

El handler no filtra por tipo ni estado del miembro: la cola puede evaluar a cualquiera que aparezca en ella; el barrido nocturno solo evalúa ambassadors activos.

```mermaid
sequenceDiagram
    participant J as ProcessRankQueueJob / Sweep / POST evaluate
    participant H as EvaluateRankHandler
    participant Q as RankQualificationService
    participant DB as SQL Server
    participant HF as Hangfire (cola rank)
    J->>H: EvaluateRankCommand(memberId)
    H->>DB: MemberRankHistories (máx SortOrder)
    H->>DB: RankDefinitions + Requirements (SortOrder > actual)
    H->>Q: QualifiesForAllRanksAsync(primer requisito de cada rango)
    Q->>DB: puerta, piernas, ramas, estadísticas, externos, ventas (una foto)
    Q-->>H: resultado por rango
    alt califica alguno
        H->>DB: INSERT MemberRankHistories (uno por rango alcanzado)
        H->>HF: NotifyRankAchieved / SendRankAchievedEmail / NotifyUpline
    else no califica
        H-->>J: RankAchieved = false
    end
```

### 1.5. Cuándo se re-evalúa

```mermaid
flowchart LR
    A[Alta de miembro o ambassador<br/>SignupAPI] -->|Enrollment, 10 niveles de inscripción| Q[(RankEvaluationQueue)]
    B[Colocación en binario<br/>SignupAPI / PlacementService] -->|Placement, solo el padre directo| Q
    C[ApplyMemberStatisticDeltasJob<br/>cada minuto, SignupAPI] -->|Enrollment, el propio + 10 ascendientes, sin duplicar pendientes| Q
    D[Billing DownstreamTriggers<br/>cambios de membresía] -->|MembershipChange, 10 niveles| Q
    Q --> P[ProcessRankQueueJob<br/>cada 5 min, RankEngine]
    S[RankEvaluationSweepJob<br/>03:30 NY] -->|fase 1: pendientes 48 h<br/>fase 2: todos los ambassadors activos| E[EvaluateRankHandler]
    P --> E
    M[POST /api/v1/ranks/evaluate/id<br/>Admin] --> E
    L[(DualLegDeltas)] -.vaciado antes de evaluar.-> P
    L -.vaciado completo antes.-> S
    V[Vaciado de piernas<br/>LegPointMaintenance, cada minuto en BizCenter] -->|LegPoints, solo quien cruza un umbral DT, sin duplicar pendientes| Q
    E --> H[(MemberRankHistories)]
```

| Disparador | Quién encola | A quién | Archivo |
|---|---|---|---|
| Alta de miembro | SignupAPI | Línea de inscripción del sponsor, hasta 10 niveles | `MLMConquerorGlobalEdition.SignupAPI/Features/Signups/Commands/SignupMember/SignupMemberHandler.cs:205` |
| Alta de ambassador | SignupAPI | Ídem | `MLMConquerorGlobalEdition.SignupAPI/Features/Signups/Commands/SignupAmbassador/SignupAmbassadorHandler.cs:322` |
| Colocación | SignupAPI | Solo el padre directo en el binario | `MLMConquerorGlobalEdition.SignupAPI/Features/Placement/Commands/PlaceMember/PlaceMemberHandler.cs:164` |
| Mover raíz provisional | Repository | Padre nuevo | `MLMConquerorGlobalEdition.Repository/Services/Teams/PlacementService.cs:218` |
| Aplicar deltas de estadísticas | SignupAPI (job) | Propio + hasta 10 ascendientes vivos; no duplica una entrada `Enrollment` pendiente | `MLMConquerorGlobalEdition.Repository/Jobs/ApplyMemberStatisticDeltasJob.cs:338` |
| Activación/cancelación de membresía (lote) | Billing | Hasta 10 niveles de inscripción | `MLMConquerorGlobalEdition.Billing/Services/Recurring/HighVolume/DownstreamTriggers.cs:84` |
| Vaciado de piernas del binario | Repository (`LegPointMaintenance`, lo llaman `ApplyDualLegDeltasJob`, la cola de rango y el barrido) | Solo quien cruzó en la tanda el umbral de Dual Team de algún rango activo (`TriggerEvent = 4 LegPoints`, `CreatedBy = leg-drain`); no duplica una entrada pendiente; se encola después de confirmar la tanda, fuera de su transacción, y un fallo solo se registra | `MLMConquerorGlobalEdition.Repository/Services/Teams/LegPointMaintenance.cs:217,226` |
| Barrido nocturno | RankEngine (job en Repository) | Todos los ambassadors activos | `MLMConquerorGlobalEdition.Repository/Jobs/RankEvaluationSweepJob.cs:120` |
| Manual | Admin | Uno | `MLMConquerorGlobalEdition.RankEngine/Controllers/RanksController.cs:85` |

El límite de 10 niveles es `GenealogyUpline.EnrollmentLevels` (`MLMConquerorGlobalEdition.Domain/Services/GenealogyUpline.cs:9`).

El vaciado de piernas del binario (`DualLegDeltas`) **encola** la evaluación de quien cruza un umbral de Dual Team (desde `34d64ee`): un miembro cuyas piernas crecen por actividad profunda en el binario ya no espera al barrido de las 03:30. Solo encola los cruces, no a cada ascendiente tocado (con líneas de miles de niveles serían miles de entradas por minuto). Los demás ejes (ET, puerta) siguen llegando por los disparadores de la tabla.

### 1.6. Rank Achievement Bonus (por días seguidos)

`MLMConquerorGlobalEdition.CommissionEngine/Features/EvaluateRankAchievements/EvaluateRankAchievementsHandler.cs:79-168`. Corre cada noche dentro de `DailyResidualJob`, después del residual y del Matching, con el mismo día que ellos (`MLMConquerorGlobalEdition.CommissionEngine/Jobs/DailyResidualJob.cs:68`).

1. `day` = fecha de `PeriodDate` o, sin él, de `IDateTimeProvider.Now` (hora de Nueva York) (`:82`). El job nocturno de las 00:30 NY manda `PeriodDate` = el día que cerró (ayer NY), el mismo que el residual y el Matching.
2. **Orden de días:** si ya hay una marca `CommissionPeriodRuns` con `Bonus = 'RankAchievement'` de un día posterior, falla con `DAY_ALREADY_SUPERSEDED` (`:96-99`): rehacer un día anterior reiniciaba las rachas.
3. **Días sin evaluar** (`:112-134`): desde el último día marcado (o, sin marcas, la última `LastQualifiedDate` guardada) hasta el día anterior a `day`, cada día que falte se recupera en orden:
   - con la foto diaria de ese día (`DailyPointsSnapshots`, la que escribió el residual) se evalúa como si hubiera corrido y se marca (`FotosDelDiaAsync`, `:284`). La foto guarda puerta, PCP, PersonalPoints, piernas y sponsor de inscripción (las ramas salen de los renglones con ese sponsor); externos y ventas, si algún rango los pidiera, salen de la carga en vivo (hoy todos están en 0);
   - sin foto, el día es **neutro** (`DiaNeutro`, `:261-268`): no corta la racha ni cuenta como día calificado; las rachas vivas se corren un día (`StreakStart` y `LastQualifiedDate` + 1) y conservan los días que llevaban.
4. Evalúa `day` con la foto en vivo: ambassadors activos con `DualTeamPoints > 0 ∨ EnrollmentPoints > 0` en `MemberStatistics` (`:138-145`) que aún tienen rangos por lograr (`Pendientes`, `:171`), con la misma carga en bloque que el residual (`GetQualificationInputsForManyAsync`, `:148`).
5. **Racha** (`MemberRankStreaks`) por cada rango por encima de `HighestAwardedSortOrder` (`EvaluarDia`, `:177-214`):
   - no califica ese día → se borra la racha;
   - califica y no había racha → empieza (`StreakStart = LastQualifiedDate = day`);
   - califica y `LastQualifiedDate = day-1` → sigue;
   - califica y `LastQualifiedDate` es más vieja → reinicia;
   - `LastQualifiedDate = day` → no cambia (idempotente en el mismo día).
6. **Logro en orden** (`:217-232`): recorre los rangos abiertos de abajo arriba; se detiene en el primero sin racha de ese día o con `días < max(1, LifetimeHoldingDuration)`. Cada rango logrado borra su racha y genera las cuotas del bono si `RankBonus > 0` y existe un tipo de comisión activo de categoría 10 con `LifeTimeRank = SortOrder` (`:103-105`, `:229-232`).
7. Actualiza `MemberRankAchievementStates` (`:235-246`) y borra toda racha con `LastQualifiedDate < day` (incluye a quien no se evaluó ese día) (`:250-254`).
8. Deja la marca del día en `CommissionPeriodRuns` (`Bonus = 'RankAchievement'`, `PeriodStart = day`, registros y total; índice único `(Bonus, PeriodStart)`) en el mismo guardado que rachas y ganancias (`Marcar`, `:270`; `:151-155`). El resumen (`SkippedReasons`) dice cuántos días se recuperaron con foto y cuántos fueron neutros.
9. Cuotas (`Installments`, `:329`): `SortOrder` 1-9 → 1 pago en `day + 1 mes`; 10-14 (Diamond) → 2 cuotas; 15-19 (Royal) → 4 cuotas; las cuotas se pagan el día 10 de cada mes siguiente. Constantes en `MLMConquerorGlobalEdition.Domain/Constants/RankAchievementBonus.cs:12-21`.
10. Punto de partida: la migración `MLMConquerorGlobalEdition.Repository/Migrations/20261128140448_RecompraYLogroDeRango.cs:215-223` sembró `MemberRankAchievementStates` con el rango de por vida de cada uno (`IsBaseline = 1`) para no pagar de golpe lo logrado antes. El override del admin (§3.3) también lo ajusta.

```mermaid
stateDiagram-v2
    [*] --> SinRacha
    SinRacha --> EnRacha: califica hoy
    EnRacha --> EnRacha: califica y ayer también calificó
    EnRacha --> EnRacha: califica tras un hueco (reinicia StreakStart)
    EnRacha --> SinRacha: no califica / ambassador no evaluado ese día
    EnRacha --> EnRacha: día sin corrida y sin foto (neutro: se corre un día)
    EnRacha --> Logrado: días ≥ max(1, LifetimeHoldingDuration) y el rango anterior ya logrado
    Logrado --> [*]: CommissionEarnings (cuotas) + HighestAwardedSortOrder
```

La mecánica de `CommissionEarnings` (estados, pagos, retenciones) está en [comisiones-general.md](comisiones-general.md).

---

## 2. Partes y relación de proyectos

| Proyecto | Papel en rangos |
|---|---|
| `MLMConquerorGlobalEdition.RankEngine` | API de rangos (puerto local 7009), `EvaluateRankHandler`, notificaciones (`Jobs/RankNotificationJobs.cs`), certificados PDF. Registra y ejecuta los jobs de cola y barrido, pero sus clases viven en Repository; la evaluación les llega por `IEvaluadorDeRango` → `Services/EvaluadorDeRango.cs` (MediatR a `EvaluateRankHandler`, `Program.cs:76`). Su servidor Hangfire solo escucha la cola `rank` (`Program.cs:93-94`). |
| `MLMConquerorGlobalEdition.Repository` | Regla única: `Services/Ranks/*` (calificación, topes, `RangoActual`, resumen para pantallas, `IEvaluadorDeRango`), `Queries/MemberRankQueries.cs` (rango vigente / de por vida, sobre `LiveRankHistories`), jobs `Jobs/ProcessRankQueueJob.cs` y `Jobs/RankEvaluationSweepJob.cs` (aquí para que cualquier servidor de Hangfire cargue su tipo), `Jobs/IDailyResidualJob.cs`, jobs de deltas y `LegPointMaintenance`. |
| `MLMConquerorGlobalEdition.Domain` | Entidades `Entities/Rank/*`, `RankEvaluationTrigger`, `GenealogyUpline`, constantes del bono. |
| `MLMConquerorGlobalEdition.SignupAPI` | Encola por altas y colocaciones; ejecuta `ApplyMemberStatisticDeltasJob`. |
| `MLMConquerorGlobalEdition.Billing` | Encola por cambios de membresía (`DownstreamTriggers`). |
| `MLMConquerorGlobalEdition.BizCenter` | Ejecuta `ApplyDualLegDeltasJob`; API del Rank Dashboard del miembro; llama a RankEngine para generar certificados (`Services/RankEngineClient.cs`) y los lee de S3 con sus credenciales (`Services/CertificatePdfReader.cs`). |
| `MLMConquerorGlobalEdition.CommissionEngine` | Consume el rango: residual (rango calificado), Boost, Presidential (de por vida), Rank Achievement Bonus. |
| `MLMConquerorGlobalEdition.AdminAPI` | CRUD de rangos y requisitos, panel de rangos (`GetRankDashboardHandler`), override de rango de por vida (`Features/Ranks/SetLifetimeRank/SetLifetimeRankHandler.cs`), reportes. |
| `SharedComponents` / `BizCenterWeb` / `AdminWeb` / `AdminApp` | Pantallas (§2.3). |
| `MLMConquerorGlobalEdition.RankEngine` → GET `/ranks/progress` | Barra de progreso con la regla única (`Features/GetRankProgress/GetRankProgressHandler.cs`, §3.1). |

```mermaid
flowchart TB
    subgraph Encolan
        SU[SignupAPI]
        BI[Billing]
        RJ[Repository.Jobs<br/>ApplyMemberStatisticDeltasJob]
    end
    subgraph Evalúa
        RE[RankEngine<br/>EvaluateRankHandler]
    end
    subgraph Regla única
        RS[Repository/Services/Ranks<br/>RankQualificationService · RankCaps · RangoActual]
    end
    subgraph Consumen
        CE[CommissionEngine<br/>Residual · Boost · Presidential · Rank Achievement]
        BC[BizCenter API<br/>Rank Dashboard]
        AA[AdminAPI<br/>paneles y reportes]
    end
    SU --> Q[(RankEvaluationQueue)]
    BI --> Q
    RJ --> Q
    Q --> RE
    RE --> RS
    RE --> H[(MemberRankHistories)]
    CE --> RS
    CE --> H
    BC --> RS
    AA --> RS
    AA --> H
```

### 2.1. Quién consume el resultado

| Consumidor | Qué rango usa | Archivo |
|---|---|---|
| Daily Residual | Calificado (`RangoActual.Evaluar`) y el que persigue, aportes por pierna/rama | `MLMConquerorGlobalEdition.CommissionEngine/Features/CalculateDailyResidual/CalculateDailyResidualHandler.cs:120-229` (detalle en [daily-residual.md](daily-residual.md)) |
| Foto diaria / pantallas de días pasados | Calificado | `MLMConquerorGlobalEdition.Repository/Services/Commissions/DailyPointsHistoryService.cs:83,133` |
| Boost Bonus | De por vida | `MLMConquerorGlobalEdition.CommissionEngine/Features/CalculateBoostBonus/CalculateBoostBonusHandler.cs:113` |
| Presidential Bonus | De por vida | `MLMConquerorGlobalEdition.CommissionEngine/Features/CalculatePresidentialBonus/CalculatePresidentialBonusHandler.cs:87` |
| Sponsor / Builder Bonus | Historial de rangos | `MLMConquerorGlobalEdition.SignupAPI/Services/SponsorBonusService.cs:265,292`, `MLMConquerorGlobalEdition.SignupAPI/Jobs/BuilderBonusSweepJob.cs:150` |
| Rank Achievement Bonus | Calificado (racha) | `EvaluateRankAchievementsHandler.cs` |
| Rank Dashboard (BizCenter y admin por miembro) | Calificado + siguiente + de por vida | `RankComputationService.cs:19-105` |

### 2.2. Notificaciones

`MLMConquerorGlobalEdition.RankEngine/Jobs/RankNotificationJobs.cs`: push al miembro (`:46`), push a cada upline (`:67`), correo (`:88`). Solo se disparan para el rango más alto de la evaluación.

### 2.3. Pantallas

| Pantalla | Ruta | Fuente de datos |
|---|---|---|
| BizCenter "Ranks" | `/ranks` (`MLMConquerorGlobalEdition.BizCenterWeb/Components/Pages/Ranks.razor:1`) | Componente `MLMConquerorGlobalEdition.SharedComponents/Components/Ranks/RankDashboard.razor` → `GET api/v1/bizcenter/ranks/dashboard` |
| Admin, vista de miembro | `/admin/members/{MemberId}/view` (`MLMConquerorGlobalEdition.AdminApp/Components/Pages/AdminMemberView.razor:71`) | El mismo componente con `ApiBaseUrl = api/v1/admin/members/{id}` → `AdminMemberRanksController` |
| Admin, perfil de miembro (pestaña Ranks) | `/admin/members/{MemberId}` | `PUT api/v1/admin/members/{id}/ranks/lifetime` y certificados |
| Admin, configuración de rangos | `/admin/config/ranks`, `/admin/config/ranks/{RankId}/requirements` | `api/v1/admin/rank-definitions[...]` |
| Admin, panel global | `/admin/config/ranks/dashboard` | `GET api/v1/admin/rank-definitions/dashboard` (una sola ruta; conteos en SQL) |
| Admin, reportes | `/admin/reports/lifetime-rank`, `/admin/reports/current-rank`, `/admin/ranks/first-achievements`, `/admin/ranks/seniority` | `MemberRankQueries`, `AdminRankReportsController` |

El Rank Dashboard del BizCenter se cachea 1 h en Redis (`member:{id}:rank`, `MLMConquerorGlobalEdition.SharedKernel/CacheKeys.cs:19,166`); se invalida cuando hay ascenso (`EvaluateRankHandler.cs:201`) y con el override del admin (`SetLifetimeRankHandler`). El rango **calificado** puede cambiar sin ascenso, así que la pantalla puede ir hasta 1 h atrasada.

### 2.4. Certificados

- Plantillas: `MLMConquerorGlobalEdition.RankEngine/CertificateTemplates/{SortOrder}.pdf` (1 a 19); el nombre y la fecha se dibujan encima con PDFsharp (`Services/CertificatePdfFillerService.cs:50-75`).
- Elegibles: `SortOrder ≥ 1` (`Services/CertificateRules.cs:10`).
- La fila que lleva la URL es la primera (`AchievedAt` más antiguo) de ese miembro y rango; su fecha va en el PDF (`Features/GenerateCertificate/GenerateCertificateHandler.cs`).
- Nombre del archivo: `{sha256(MemberProfile.Id)}_{MemberId}_{Rango}.pdf` (`Services/CertificateFileNaming.cs:14`).
- Almacenamiento (`CertificateStorageSelection.Choose`, `Services/S3CertificateStorage.cs:59`; se decide al arrancar en `Program.cs:124-130`, y una configuración inválida impide arrancar):
  - `CertificateStorage:Provider = S3` (por defecto fuera de desarrollo): bucket `AWS:S3:BucketName` (obligatorio), región `AWS:S3:Region` (defecto `us-east-1`), clave `certificates/{archivo}`; la URL guardada es `https://{bucket}.s3.{region}.amazonaws.com/certificates/{archivo}` (`S3CertificateStorage`, `:12-46`).
  - `Local` (por defecto en desarrollo): `CertificateStorage:LocalPath` (`wwwroot/certificates`). Fuera de desarrollo solo con `CertificateStorage:AllowLocalOutsideDevelopment = true` y un volumen persistente; así lo usan `deploy/docker/docker-compose.yml` y `docker-compose.servidor.yml` (un solo equipo). En EKS, S3.
  - Cualquier otro valor lanza `NotSupportedException`.
- Lectura: el BizCenter nunca expone la URL; `CertificatePdfReader` (`MLMConquerorGlobalEdition.BizCenter/Services/CertificatePdfReader.cs:17`) lee un objeto de S3 con las credenciales del servicio (el bucket no tiene que ser público) y cualquier otra URL con un GET; si falla devuelve 502 `CERTIFICATE_FETCH_FAILED`.

---

## 3. API

### 3.1. RankEngine (`api/v1/ranks`, `MLMConquerorGlobalEdition.RankEngine/Controllers/RanksController.cs`)

Clase con `[Authorize]` (JWT RSA; un token de reto 2FA se rechaza, `Program.cs:170-180`). Límite: 60 req/min por IP y 10/min para `POST evaluate` (`appsettings.json`, `IpRateLimiting`).

| Método | Ruta | Autorización | Qué hace | Línea |
|---|---|---|---|---|
| GET | `/api/v1/ranks/definitions` | Autenticado | Rangos activos con requisitos (caché `rank:definitions`, 24 h) | `:40` |
| GET | `/api/v1/ranks/progress/{memberId}` | Su propia cuenta o personal (`CanActOnMember`); 403 si no | Barra de progreso con la regla única (`GetRankProgressHandler`): `CurrentRank` = calificado hoy (`RangoActual.Evaluar`), `NextRank` = el que persigue (`RangoActual.Persigue`; null en el tope), `LifetimeRank`; métricas de la misma foto que la evaluación (DT y ET elegibles con sus topes, `MeetsGate`, PCP) y por eje `GatePercent`, `Qualifies` y `OverallPercent` (100 solo si califica, la misma `RankQualificationService.Evaluate` del motor; `ComputeProgress`, `:125`) | `:65` |
| POST | `/api/v1/ranks/evaluate/{memberId}` | `Admin,SuperAdmin` | Evalúa y asciende | `:85` |
| POST | `/api/v1/ranks/certificate/generate/{memberRankHistoryId}` | `Admin,SuperAdmin` | Genera certificado (devuelve el existente si ya hay) | `:104` |
| POST | `/api/v1/ranks/certificate/member-generate/{memberRankHistoryId}` | Autenticado; la fila debe ser del `MemberId` del token (404 si no) | Autoservicio del miembro | `:126` |
| POST | `/api/v1/ranks/certificate/{memberRankHistoryId}/regenerate` | `Admin,SuperAdmin` | Regenera forzado | `:167` |
| DELETE | `/api/v1/ranks/certificate/{memberRankHistoryId}` | `Admin,SuperAdmin` | Borra archivo y URL | `:183` |
| GET | `/api/v1/ranks/certificates/{memberId}` | `Admin,SuperAdmin` | Lista logros con estado de certificado | `:198` |
| GET | `/health` | Anónimo | Conexión a la base | `Program.cs:275` |
| — | `/hangfire` | Panel de Hangfire | `Program.cs:251` |

### 3.2. BizCenter (`api/v1/bizcenter/ranks`, `MLMConquerorGlobalEdition.BizCenter/Controllers/RanksController.cs`, `[Authorize]`)

| Método | Ruta | Qué hace | Línea |
|---|---|---|---|
| GET | `/dashboard` | Resumen del miembro del token (`RankComputationService`), caché 1 h | `:29` |
| GET | `/history?page&pageSize` | Historial de rangos | `:42` |
| GET | `/{rankHistoryId}/certificate` | Descarga; si no existe, lo pide a RankEngine reenviando el JWT; lee el PDF con `CertificatePdfReader` (S3 con credenciales del servicio); 502 `CERTIFICATE_FETCH_FAILED` si no puede | `:63` |
| POST | `/{rankHistoryId}/certificate` | Genera bajo demanda vía RankEngine | `:102` |

### 3.3. AdminAPI (todos `[Authorize(Roles = "SuperAdmin,Admin")]`)

| Método | Ruta | Controlador | Qué hace |
|---|---|---|---|
| GET / GET {id} / POST / PUT {id} | `/api/v1/admin/rank-definitions` | `RankDefinitionsController.cs:33-63` | CRUD de rangos; invalida `rank:definitions` |
| DELETE | `/api/v1/admin/rank-definitions/{id}` | `RankDefinitionsController.cs:77` | Pone `Status = Inactive` (no borra) |
| GET | `/api/v1/admin/rank-definitions/dashboard` | `RankDefinitionsController.cs:95` (única acción con esa ruta) → `Features/RankRequirements/GetRankDashboard/GetRankDashboardHandler.cs:16` | Panel global: `Stats` (`TotalMembers` con historial, `TotalRanks`, `HighestRankName`, `UnrankedCount`) y `Rows` por rango activo (`MemberCount`, `Percentage`); los conteos por rango vigente van en SQL (`CurrentRankRows` agrupado) |
| GET / POST / PUT / DELETE | `/api/v1/admin/rank-definitions/{rankId}/requirements[/{id}]` | `RankRequirementsController.cs:25-65` | CRUD de requisitos; el DELETE es físico; al guardar invalida `rank:definitions`; no re-evalúa |
| GET | `/api/v1/admin/members/{memberId}/ranks/dashboard` | `AdminMemberRanksController.cs:38` | Mismo resumen que el BizCenter, sin caché |
| PUT | `/api/v1/admin/members/{memberId}/ranks/lifetime` | `AdminMemberRanksController.cs:63` → `Features/Ranks/SetLifetimeRank/SetLifetimeRankHandler.cs:50` | Override coherente: si el rango indicado es menor, borra lógicamente (`IsDeleted`) las filas de encima; inserta una fila con el rango indicado (queda como vigente y de por vida); `HighestAwardedSortOrder` = max(rango indicado, el más alto ya pagado) con `IsBaseline` si queda por encima de lo pagado y borra las rachas de rangos ya cerrados (lo fijado a mano no se paga y bajar no reabre un bono pagado); invalida `member:{id}:rank`; audita en `AuditTracking` (`MemberLifetimeRank` / `LifetimeRankOverride`, antes y después). Errores: `RANK_NOT_FOUND` (400), `MEMBER_NOT_FOUND` (404). Si ya está en ese rango no cambia nada |
| GET | `/api/v1/admin/ranks/reports/first-achievements` | `AdminRankReportsController.cs:21` | Primeros logros por mes |
| GET / POST | `/api/v1/admin/ranks/reports/seniority[/grant]` | `AdminRankReportsController.cs:36,52` | Rank Seniority Bonus (categoría 9, manual; distinto del Rank Achievement) |
| GET | `/api/v1/admin/system/health` | `SystemHealthController.cs:33` | Incluye `dualLegDeadLetters` |

---

## 4. Tablas

| Tabla | Lee / escribe | Columnas clave | Índices relevantes |
|---|---|---|---|
| `RankDefinitions` | Lee todos; escribe AdminAPI | `Id`, `Name`, `SortOrder`, `Status` (1 Active, 2 Inactive), `CertificateTemplateUrl` | PK; seed en `MLMConquerorGlobalEdition.Repository/Configurations/RankDefinitionConfiguration.cs:28` |
| `RankRequirements` | Lee todos; escribe AdminAPI y migraciones | `RankDefinitionId`, `LevelNo`, `PersonalPoints`, `TeamPoints`, `MaxTeamPointsPerBranch`, `EnrollmentTeam`, `MaxEnrollmentTeamPointsPerBranch`, `ExternalMembers`, `SalesVolume`, `RankBonus`, `LifetimeHoldingDuration` (+ columnas no evaluadas) | Seed en `RankRequirementConfiguration.cs:45` |
| `MemberRankHistories` | Escribe `EvaluateRankHandler` y el override del admin (que también borra lógicamente); lee todos, siempre con `IsDeleted = 0` | `MemberId`, `RankDefinitionId`, `PreviousRankId`, `AchievedAt`, `GeneratedCertificateUrl`, `IsDeleted` | `IX_MemberRankHistories_MemberId_AchievedAt` (`MemberId`, `AchievedAt DESC`) incluye `RankDefinitionId` (`MemberRankHistoryConfiguration.cs:19`); no incluye `IsDeleted` (recomendado, §10) |
| `RankEvaluationQueue` | Escriben SignupAPI, Billing, ApplyMemberStatisticDeltasJob y el vaciado de piernas; consume RankEngine | `TriggerMemberId`, `EvaluateMemberId`, `TriggerEvent` (1 Enrollment, 2 Placement, 3 MembershipChange, 4 LegPoints), `TriggerDate`, `IsProcessed`, `ProcessedAt`, `ProcessedBy` (`ProcessRankQueueJob`, `RankEvaluationSweepJob` o `Expirada (RankEvaluationSweepJob)`), `ErrorMessage` (prefijo `EXPIRADA: ` en las expiradas), `RetryCount` | `(IsProcessed, TriggerDate)`, `EvaluateMemberId`, `TriggerMemberId` (`RankEvaluationQueueConfiguration.cs:19-25`). Sin restricción única. |
| `MemberRankStreaks` | Rank Achievement | `MemberId`, `RankDefinitionId`, `StreakStart`, `LastQualifiedDate` | Único `(MemberId, RankDefinitionId)` (`RankAchievementConfigurations.cs:14`) |
| `MemberRankAchievementStates` | Rank Achievement y override del admin | `MemberId`, `HighestAwardedSortOrder`, `IsBaseline` | Único `MemberId` (`RankAchievementConfigurations.cs:25`) |
| `CommissionPeriodRuns` | Rank Achievement (marca de cada día evaluado o recuperado) | `Bonus = 'RankAchievement'`, `PeriodStart` (el día), `RecordsCreated`, `TotalAmount` | Único `(Bonus, PeriodStart)` (`Configurations/Commission/CommissionPeriodRunConfiguration.cs:17`) |
| `DailyPointsSnapshots` | Rank Achievement lee la foto de un día sin evaluar | `SnapshotDate`, `MeetsGate`, `PersonalCustomerPoints`, `PersonalPoints`, piernas, `EnrollmentPoints`, `EnrollmentSponsorId` | Ver [daily-residual.md](daily-residual.md) |
| `AuditTracking` | Override del rango de por vida | `EntityName = MemberLifetimeRank`, `Action = LifetimeRankOverride`, `OldValues`, `NewValues` | — |
| `MemberStatistics` | Lee la calificación; escriben `ApplyMemberStatisticDeltasJob` (MERGE), `MembershipPointsDeltas` (PersonalPoints) y el vaciado de piernas (`DualTeamPoints`, `DualTeamSize`) | `PersonalPoints`, `EnrollmentPoints`, `DualTeamPoints`, `EnrollmentTeamSize`, `QualifiedSponsoredMembers`, `EnrollmentQualifiedTeamMembers` | `MemberId` no único (`MemberStatisticConfiguration.cs:19`) |
| `MemberStatisticDeltas` | Cola de estadísticas | `MemberId`, `Scope` (0 Member, 1 SponsorLine, 2 AncestorsOf), deltas, `IsApplied` | — |
| `DualTeamTree` | Lee piernas; escribe el vaciado | `LeftLegPoints`, `RightLegPoints`, `LeftLegCount`, `RightLegCount`, `LeftLegQualified`, `RightLegQualified`, `BinaryPath` | Único `MemberId` filtrado `IsDeleted = 0` (`DualTeamConfiguration.cs:24`) |
| `DualLegDeltas` / `DualLegDeltaDeadLetters` | Cola de piernas / deltas apartados | `StartMemberId`, `Side`, `Points`, `NodeCount`, `OwnChange`, `Attempts` | — |
| `GenealogyTree` | Ramas ET, línea de upline | `MemberId`, `ParentMemberId`, `Node` (hierarchyid), `HierarchyPath`, `IsDeleted` | `ParentMemberId` incluye `Node` (`GenealogyConfiguration.cs:37`) |
| `MembershipSubscriptions`, `Orders`, `OrderDetails`, `Products` | PCP, ventas | `SubscriptionStatus`, `LastOrderId`, `QualificationPoins`, `TotalAmount` | — |
| `GlobalParameters` | Puerta universal | `Key` `RankGate.*`, `Value` | — |
| `CommissionTypes` / `CommissionEarnings` | Rank Achievement | Categoría 10, Ids 105-123, `LifeTimeRank = SortOrder` | Ver [comisiones-general.md](comisiones-general.md) |
| `HangFire.*` | Jobs | `Hash` con `recurring-job:process-rank-queue`, `recurring-job:rank-evaluation-sweep` y `recurring-job:daily-residual`; `Set` `recurring-jobs` | Limpieza tras desplegar: §5.1 |

---

## 5. Procesos recurrentes

| Job | Servicio / cola | Horario (America/New_York) | Dónde se registra | Qué hace | Idempotencia |
|---|---|---|---|---|---|
| `ProcessRankQueueJob` (clase en `MLMConquerorGlobalEdition.Repository/Jobs/ProcessRankQueueJob.cs`) | RankEngine / `rank` | `*/5 * * * *` | `MLMConquerorGlobalEdition.RankEngine/Program.cs:259` | Toma 200 entradas pendientes con `RetryCount < 3` por `TriggerDate`; si hay, vacía hasta 5 tandas de piernas (árbol ocupado o tiempo agotado: evalúa con lo aplicado); evalúa cada `EvaluateMemberId` una vez por `IEvaluadorDeRango`; marca procesadas; en error suma `RetryCount` y guarda el mensaje (900 car.) (`:44-123`) | Evaluar dos veces no duplica: solo inserta rangos por encima del actual |
| `RankEvaluationSweepJob` (clase en `MLMConquerorGlobalEdition.Repository/Jobs/RankEvaluationSweepJob.cs`) | RankEngine / `rank` | `30 3 * * *` (03:30) | `Program.cs:268` | Vacía TODAS las piernas (espera de candado 120 s; si no puede, falla y Hangfire reintenta); fase 1: miembros con entradas sin procesar de las últimas 48 h (incluidas las agotadas), y cierra sus entradas; **expiradas**: las agotadas (`RetryCount ≥ 3`) de más de 48 h se marcan procesadas con `ProcessedBy = Expirada (RankEvaluationSweepJob)` y `EXPIRADA: ` + último error, por tandas de 2.000, con un aviso en el log (`MarcarAgotadasVencidasAsync`, `:157`); fase 2: todos los ambassadors `Active` (`:49-149`) | Ídem |
| `RankNotificationJobs.*` | RankEngine / `rank` | Encolados por ascenso | `EvaluateRankHandler.cs:207-218` | Push y correo | Reintentos estándar de Hangfire (puede duplicar un aviso) |
| `ApplyMemberStatisticDeltasJob` | SignupAPI / `signups` | `* * * * *` | `MLMConquerorGlobalEdition.SignupAPI/Program.cs:493` | MERGE de deltas en `MemberStatistics` y encolado de rango, por tandas de 5.000 | Tanda en una transacción; `DisableConcurrentExecution(7200)` |
| `ApplyDualLegDeltasJob` | BizCenter / `bizcenter` | `* * * * *` | `MLMConquerorGlobalEdition.BizCenter/Program.cs:526` | Vacía `DualLegDeltas` a las piernas; aparta deltas con error de datos tras 3 intentos; encola rango (`LegPoints`) de quien cruza un umbral DT (§1.5) | Candado de sesión `apply-dual-leg-deltas-run` (se salta si otra corre); sin reintentos |
| `daily-residual` (`IDailyResidualJob` → `DailyResidualJob`) → `EvaluateRankAchievementsCommand` | CommissionEngine / `commissions` (explícita en el registro) | `30 0 * * *` (00:30) | `MLMConquerorGlobalEdition.CommissionEngine/Program.cs:221` (registrado con la interfaz `MLMConquerorGlobalEdition.Repository/Jobs/IDailyResidualJob.cs`) | Rank Achievement del día que cerró (ayer NY), después del residual y el Matching del mismo día; recupera antes los días sin evaluar | Mismo día dos veces: la racha no avanza, lo logrado no se repaga y la marca del día no se duplica; un día anterior a uno marcado se rechaza |

Todos los crons van con `TimeZone = HoraNuevaYork.Zona` (antes `TimeZoneInfo.Utc`), y las fechas que escriben la cola y el barrido (`ProcessedAt`, ventana de 48 h) salen de `HoraNuevaYork.Ahora` (antes `DateTime.UtcNow`). Orden nocturno resultante (NY): 00:30 residual + Matching + Rank Achievement del día anterior → 03:30 barrido de rangos. El Rank Achievement usa la calificación del momento, no el historial: no depende del barrido.

**Por qué las clases de los jobs viven en Repository** (desde `34d64ee`): el planificador de recurrentes de Hangfire corre en el servidor de CADA servicio que comparte el almacenamiento y necesita cargar el tipo del job para programarlo. Con `ProcessRankQueueJob` y `RankEvaluationSweepJob` en el ensamblado de RankEngine (y `DailyResidualJob` en el de CommissionEngine), los demás servicios fallaban con `JobLoadException`, y a los 5 intentos el recurrente quedaba envenenado (`NextExecution` vacío, `Queue = default`). Ahora los tipos están en Repository (o se registran por una interfaz de Repository), la cola va explícita en `AddOrUpdate` (el atributo `[Queue]` no se lee a través de una interfaz) y la ejecución solo ocurre en el servicio que escucha esa cola. Patrón: interfaz o clase en Repository + implementación inyectada en el servicio dueño (`IEvaluadorDeRango` → `EvaluadorDeRango` en RankEngine; `IDailyResidualJob` → `DailyResidualJob` en CommissionEngine).

### 5.1. Limpieza de los recurrentes envenenados tras desplegar

Los registros ya envenenados en `HangFire.Hash` guardan el tipo viejo y el error; conviene borrarlos una vez, en cada entorno, después de desplegar `34d64ee` y antes de arrancar los servicios (o reiniciándolos después): RankEngine y CommissionEngine los recrean con `AddOrUpdate` al arrancar, ya con el tipo de Repository y la cola correcta. Es un pendiente operativo (riesgo 15 de §10).

```sql
-- 1. Ver el estado (Error, RetryAttempt, NextExecution vacío o Queue = default indican envenenado)
SELECT [Key], Field, Value
FROM HangFire.Hash
WHERE [Key] IN (N'recurring-job:process-rank-queue', N'recurring-job:rank-evaluation-sweep', N'recurring-job:daily-residual')
ORDER BY [Key], Field;

-- 2. Borrar los registros para que el arranque los recree
BEGIN TRAN;
DELETE FROM HangFire.Hash
WHERE [Key] IN (N'recurring-job:process-rank-queue', N'recurring-job:rank-evaluation-sweep', N'recurring-job:daily-residual');
DELETE FROM HangFire.[Set]
WHERE [Key] = N'recurring-jobs' AND Value IN (N'process-rank-queue', N'rank-evaluation-sweep', N'daily-residual');
COMMIT;

-- 3. Reiniciar RankEngine y CommissionEngine y comprobar: Queue = rank / commissions, NextExecution con fecha, sin Error
SELECT [Key], Field, Value FROM HangFire.Hash
WHERE [Key] LIKE N'recurring-job:%' AND Field IN (N'Queue', N'NextExecution', N'Error', N'Job');
```

Los trabajos fallidos sueltos del tipo viejo que queden en el panel (`/hangfire`, Failed) se pueden borrar desde ahí. Tras la limpieza, la cola de rango atrasada se procesa sola: las entradas con `RetryCount < 3` las toma `process-rank-queue` (200 cada 5 minutos, de la más vieja a la más nueva) y las agotadas de más de 48 h las expira el barrido de las 03:30. El mismo procedimiento sirve para los demás jobs que siguen con `JobLoadException` (riesgo 13 de §10), una vez corregidos.

---

## 6. Reglas de negocio y parámetros

### 6.1. Escalera de rangos (base LOCAL, 29-nov-2026)

Todos los rangos tienen un solo requisito (`LevelNo = SortOrder`), `PersonalPoints = 1`, `ExternalMembers = 0`, `SalesVolume = 0`, `PlacementQualifiedTeamMembers = 0`, `EnrollmentQualifiedTeamMembers = 0`. Topes calculados con `RankCaps`.

| Id | Rango | SortOrder | DT (TeamPoints) | Tope DT/pierna | ET | Tope ET/rama | SponsoredMembers* | RankBonus | Días seguidos (LHD) | Cuotas | DailyBonus* | MonthlyBonus* |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| 20 | Lifestyle Consultant | 0 | — | — | — | — | — | — | — | — | — | — |
| 1 | Silver | 1 | 0 | — | 18 | 12 (0,66) | 1 | 100 | 0 (1 día) | 1 | 4 | 0 |
| 2 | Gold | 2 | 0 | — | 72 | 36 | 1 | 300 | 0 (1 día) | 1 | 10 | 0 |
| 3 | Platinum | 3 | 0 | — | 175 | 88 | 2 | 500 | 0 (1 día) | 1 | 15 | 0 |
| 4 | Titanium | 4 | 350 | 175 | 175 | 88 | 2 | 1.000 | 0 (1 día) | 1 | 25 | 0 |
| 5 | Jade | 5 | 700 | 350 | 350 | 175 | 3 | 2.500 | 7 | 1 | 40 | 0 |
| 6 | Pearl | 6 | 1.500 | 750 | 750 | 375 | 3 | 5.000 | 14 | 1 | 80 | 0 |
| 7 | Emerald | 7 | 3.000 | 1.500 | 1.500 | 750 | 4 | 10.000 | 14 | 1 | 150 | 0 |
| 8 | Ruby | 8 | 6.000 | 3.000 | 3.000 | 1.500 | 5 | 25.000 | 14 | 1 | 300 | 0 |
| 9 | Sapphire | 9 | 10.000 | 5.000 | 5.000 | 2.500 | 5 | 50.000 | 14 | 1 | 500 | 0 |
| 10 | Diamond | 10 | 15.000 | 7.500 | 7.500 | 3.750 | 6 | 100.000 | 21 | 2 | 750 | 500 |
| 11 | Double Diamond | 11 | 20.000 | 10.000 | 10.000 | 5.000 | 6 | 150.000 | 28 | 2 | 1.000 | 750 |
| 12 | Triple Diamond | 12 | 30.000 | 15.000 | 15.000 | 7.500 | 7 | 200.000 | 35 | 2 | 1.500 | 1.000 |
| 13 | Blue Diamond | 13 | 60.000 | 30.000 | 30.000 | 15.000 | 8 | 300.000 | 42 | 2 | 2.000 | 1.500 |
| 14 | Black Diamond | 14 | 120.000 | 60.000 | 60.000 | 30.000 | 10 | 500.000 | 42 | 2 | 3.000 | 2.500 |
| 15 | Royal | 15 | 200.000 | 100.000 | 100.000 | 50.000 | 12 | 750.000 | 56 | 4 | 4.000 | 4.000 |
| 16 | Double Royal | 16 | 300.000 | 150.000 | 150.000 | 75.000 | 15 | 1.000.000 | 63 | 4 | 5.000 | 5.000 |
| 17 | Triple Royal | 17 | 400.000 | 200.000 | 200.000 | 100.000 | 20 | 1.500.000 | 70 | 4 | 7.500 | 7.500 |
| 18 | Blue Royal | 18 | 500.000 | 250.000 | 250.000 | 125.000 | 25 | 2.000.000 | 84 | 4 | 10.000 | 10.000 |
| 19 | Black Royal | 19 | 700.000 | 350.000 | 350.000 | 175.000 | 30 | 3.000.000 | 84 | 4 | 15.000 | 15.000 |

\* Columnas guardadas pero **no evaluadas ni pagadas por el motor de rangos**. El monto diario del residual sale de los tipos de comisión (ver [daily-residual.md](daily-residual.md)).

Fuentes: seeds en `RankDefinitionConfiguration.cs:28` y `RankRequirementConfiguration.cs:45`; `LifetimeHoldingDuration` y los tipos 105-123 en `Migrations/20261128140448_RecompraYLogroDeRango.cs`. Para volver a leerlo:

```sql
SELECT d.Id, d.Name, d.SortOrder, d.Status, r.LevelNo, r.PersonalPoints, r.TeamPoints, r.MaxTeamPointsPerBranch,
       r.EnrollmentTeam, r.MaxEnrollmentTeamPointsPerBranch, r.ExternalMembers, r.SalesVolume,
       r.RankBonus, r.LifetimeHoldingDuration
FROM RankDefinitions d LEFT JOIN RankRequirements r ON r.RankDefinitionId = d.Id
ORDER BY d.SortOrder, r.LevelNo;
```

### 6.2. Puerta universal (`GlobalParameters`)

| Clave | Valor local | Valor por defecto en código |
|---|---|---|
| `RankGate.MinSponsoredMembers` | 3 | 3 (`RankGateParameters.cs:14`) |
| `RankGate.MinPersonalPointsWithSponsors` | 9 | 9 |
| `RankGate.MinPersonalPointsWithoutSponsors` | 12 | 12 |

Las siembra `RankGateSeeder` al arrancar AdminAPI, BizCenter y RankEngine si faltan (`MLMConquerorGlobalEdition.Repository/Seeders/RankGateSeeder.cs`); un valor no numérico cae al defecto. No hay pantalla para editarlas: `AdminGlobalParametersController` solo gestiona `Crypto.*`.

### 6.3. Constantes en código

| Constante | Valor | Archivo |
|---|---|---|
| Niveles de upline encolados / notificados | 10 | `MLMConquerorGlobalEdition.Domain/Services/GenealogyUpline.cs:9` |
| Reintentos por entrada de cola | 3 | `MLMConquerorGlobalEdition.Repository/Jobs/ProcessRankQueueJob.cs:29` (`MaxRetries`) |
| Entradas por pasada | 200 | `ProcessRankQueueJob.cs:30` (`BatchSize`) |
| Ventana de recuperación del barrido (y edad para expirar agotadas) | 48 h | `MLMConquerorGlobalEdition.Repository/Jobs/RankEvaluationSweepJob.cs:33` (`VentanaDeRecuperacionHoras`) |
| Espera de candado de piernas en el barrido | 120 s | `RankEvaluationSweepJob.cs:57` |
| Tandas de piernas antes de la cola | 5 | `ProcessRankQueueJob.cs:61` |
| Trozo al encolar cruces de umbral DT | 2.000 | `LegPointMaintenance.cs:226` (`EncolarCrucesAsync`) |
| Carga en bloque: lectura completa desde | 20.000 miembros | `RankQualificationService.cs:174` |
| Tamaño de trozo en bloque | 2.000 | `RankQualificationService.cs:63` |
| Caché del Rank Dashboard | 1 h | `MLMConquerorGlobalEdition.SharedKernel/CacheKeys.cs:166` |
| Caché de definiciones | 24 h | `CacheKeys.cs:182` |
| Rank Achievement: categoría / primer tipo / Diamond / Royal | 10 / 105 / 10 / 15 | `RankAchievementBonus.cs:12-21` |
| Certificado desde SortOrder | 1 | `CertificateRules.cs:10` |
| Hangfire workers RankEngine | 5 (`Hangfire:WorkerCount`) | `MLMConquerorGlobalEdition.RankEngine/Program.cs:93` |

---

## 7. Dónde revisar si hay un error

| Síntoma | Dónde mirar | Consulta / acción |
|---|---|---|
| **Un miembro no sube de rango** | 1) ¿Califica? `GET /api/v1/admin/members/{id}/ranks/dashboard` muestra el rango calificado y lo elegible. 2) ¿Pasa la puerta? (PCP y patrocinados). 3) ¿Hay entrada en la cola procesada? 4) ¿Corrió el barrido? 5) Forzar `POST /api/v1/ranks/evaluate/{id}`. | `SELECT * FROM RankEvaluationQueue WHERE EvaluateMemberId=@m ORDER BY TriggerDate DESC;` |
| Califica en pantalla pero no se registra el ascenso | El ascenso solo ocurre por cola, barrido o POST manual. Si sus piernas crecieron lejos (binario profundo), el vaciado encola `LegPoints` solo si cruza un umbral DT; si lo que cambió es ET o la puerta, lo ve el disparador correspondiente o el barrido de 03:30. Revisar que los jobs no estén envenenados (fila siguiente). | `SELECT [Key],Field,Value FROM HangFire.Hash WHERE [Key] LIKE 'recurring-job:%rank%';` (mirar `Error`, `NextExecution` vacío, `Queue` debe ser `rank`) |
| **La cola no avanza** | Registro viejo del job `process-rank-queue` envenenado de antes de `34d64ee` (`JobLoadException`, tipo de RankEngine): limpiarlo (§5.1); cola distinta de `rank`; RankEngine caído; o entradas agotadas (`RetryCount ≥ 3`). | `SELECT IsProcessed, RetryCount, COUNT(*), MIN(TriggerDate) FROM RankEvaluationQueue GROUP BY IsProcessed, RetryCount;` y `ErrorMessage` de las agotadas |
| Entradas expiradas | El barrido de 03:30 marca las agotadas de más de 48 h con `ProcessedBy = 'Expirada (RankEvaluationSweepJob)'` y deja un aviso en el log con cuántas y de cuántos miembros; la fase 2 vuelve a evaluar a los ambassadors activos. | `SELECT EvaluateMemberId, ErrorMessage, TriggerDate FROM RankEvaluationQueue WHERE ProcessedBy LIKE 'Expirada%' ORDER BY TriggerDate DESC;` |
| **Piernas desfasadas** | `DualLegDeltas` sin vaciar (job `apply-dual-leg-deltas` en BizCenter), deltas apartados en `DualLegDeltaDeadLetters` (`/api/v1/admin/system/health` → `dualLegDeadLetters`), árbol ocupado (`DualTeamBusyException` en logs de la cola). | `SELECT COUNT(*) FROM DualLegDeltas; SELECT * FROM DualLegDeltaDeadLetters;` Reconstrucción completa: `Scripts/sql/plan-p/02-recalcular-piernas.sql` (después de `Scripts/sql/plan-q/05-realinear-puntos-por-membresia.sql` si los PersonalPoints están mal) |
| ET o EnrollmentPoints desfasados | `MemberStatisticDeltas` pendientes (job en SignupAPI); filas "sin nodo" avisadas en el log de `ApplyMemberStatisticDeltasJob`. Comprobar un miembro con `EnrollmentTeamPointsService.RecomputeEnrollmentPointsAsync`. | `SELECT COUNT(*) FROM MemberStatisticDeltas WHERE IsApplied=0;` |
| PCP raro / no pasa la puerta | Suscripciones `Active` sin `LastOrderId`, productos sin `QualificationPoins`. | `SELECT * FROM MembershipSubscriptions WHERE MemberId=@m;` |
| Pantalla del BizCenter atrasada | Caché Redis de 1 h. | Borrar `member:{id}:rank` o esperar |
| Barra de progreso (`/ranks/progress`) no cuadra con la evaluación | Desde `34d64ee` usa la misma foto y la misma `Evaluate` que el motor y mide contra el rango que persigue (no contra el siguiente del de por vida). Si difiere, comparar con `GET /api/v1/admin/members/{id}/ranks/dashboard` y revisar cachés. | — |
| Rank Achievement no paga | ¿Ambassador activo con DT o ET > 0? ¿`HighestAwardedSortOrder` ya ≥ ese rango (baseline, o fijado por un override del admin: ver `AuditTracking`)? ¿Racha cortada? ¿Rango anterior no logrado? ¿`RankBonus = 0` o tipo de comisión 105-123 inactivo (aparece en `SkippedReasons`)? ¿Falló con `DAY_ALREADY_SUPERSEDED` (se pidió un día anterior a uno ya marcado)? | `SELECT * FROM MemberRankStreaks WHERE MemberId=@m; SELECT * FROM MemberRankAchievementStates WHERE MemberId=@m;` |
| Rachas cortadas o sin avanzar tras días sin job | Un día sin correr ya no corta las rachas: la siguiente corrida lo recupera con la foto diaria de ese día (si no calificaba, sí corta, con datos reales) o lo deja neutro si no hay foto (la racha no avanza ese día). El resumen de la corrida dice cuántos días recuperó y cuántos fueron neutros. | `SELECT PeriodStart, RecordsCreated, TotalAmount FROM CommissionPeriodRuns WHERE Bonus='RankAchievement' ORDER BY PeriodStart DESC;` y `SELECT DISTINCT SnapshotDate FROM DailyPointsSnapshots ORDER BY SnapshotDate DESC;` |
| Certificado no se genera | Falta plantilla `{SortOrder}.pdf`, rango 0, la fila no es del miembro (404), error de S3 (credenciales o bucket). Si RankEngine no arranca: `Provider = S3` sin `AWS:S3:BucketName`, o `Local` fuera de desarrollo sin `AllowLocalOutsideDevelopment`. | Logs de RankEngine |
| BizCenter devuelve 502 `CERTIFICATE_FETCH_FAILED` | `CertificatePdfReader` no pudo leer el objeto de S3 (credenciales del BizCenter, bucket o clave) o la URL local. | Log "No se pudo leer el certificado" del BizCenter |

---

## 8. Dónde modificar

| Quiero cambiar… | Dónde | Pruebas a correr |
|---|---|---|
| Umbral DT / ET / tope de un rango | Admin `/admin/config/ranks/{id}/requirements` (o `UPDATE RankRequirements`); para que las bases nuevas lo traigan, también el seed `RankRequirementConfiguration.cs:45` + migración | RankEngine.Tests (`RankQualificationServiceTests`, `RankReachabilityTests`, `RankValidationSuiteTests`), CommissionEngine.Tests (`CalculateDailyResidualHandlerTests`) |
| Puerta universal | `UPDATE GlobalParameters SET Value=… WHERE [Key]='RankGate.…'` (sin pantalla); defectos en `RankGateParameters.cs` | `RankQualificationServiceTests`, `RankGateSeederTests` |
| Monto del Rank Achievement | `RankRequirements.RankBonus` | `EvaluateRankAchievementsHandlerTests` |
| Días seguidos exigidos | `RankRequirements.LifetimeHoldingDuration` (0 = un día) | `EvaluateRankAchievementsHandlerTests` |
| Número de cuotas / día de pago | `RankAchievementBonus.cs` y `Installments` en `EvaluateRankAchievementsHandler.cs:179` | `EvaluateRankAchievementsHandlerTests` |
| Encender / apagar el Rank Achievement de un rango | `CommissionTypes.IsActive` de los Ids 105-123 (base o admin) | — |
| Fórmula de los topes | Solo `RankCaps.cs` (la usan evaluación, foto diaria y explicaciones) | `RankQualificationServiceTests`, `CargaDeCalificacionEnBloqueTests`, residual |
| Agregar un eje de calificación | `RankQualificationInputs`, `LoadMemberSnapshotAsync` **y** las dos cargas en bloque (`GetQualificationInputsForManyAsync`, `LoadAllAsync`) y `Evaluate` en `RankQualificationService.cs`; las tres cargas deben dar lo mismo | `CargaDeCalificacionEnBloqueTests` (compara caminos), `PropiedadDelProgresoDeRangoTests` |
| Qué rango cuenta como "actual" / "persigue" | `RangoActual.cs` | `CalculateDailyResidualHandlerTests`, BizCenter.Tests `FotoDiariaDePuntosTests` |
| Niveles de upline encolados | `GenealogyUpline.EnrollmentLevels` (afecta también notificaciones y Builder) | Domain.Tests `GenealogyUplineTests`, Signups.Tests `ApplyMemberStatisticDeltasJobTests` |
| Horario de la cola o el barrido | `MLMConquerorGlobalEdition.RankEngine/Program.cs:259-273` (mantener la cola `"rank"` explícita y la zona `HoraNuevaYork.Zona`) | — |
| Lógica de la cola o el barrido | `MLMConquerorGlobalEdition.Repository/Jobs/ProcessRankQueueJob.cs` y `RankEvaluationSweepJob.cs` (no devolverlos al ensamblado de RankEngine: envenena el recurrente) | RankEngine.Tests `Jobs/ColaDeRangoTests`, `SqlServerColaDeRangoVaciaPiernasTests` |
| A quién encola el vaciado de piernas | `RankCaps.CrossesDualTeamThreshold` **y** el paso 7 del SQL de `LegPointMaintenance.cs` (deben dar lo mismo) | `Services/VaciadoDePiernasEncolaRangoTests` |
| Recuperación de días sin evaluar del Rank Achievement | `FotosDelDiaAsync` y `DiaNeutro` en `EvaluateRankAchievementsHandler.cs` | CommissionEngine.Tests `RankAchievementDiasSinEvaluarTests` |
| Override del rango de por vida | `MLMConquerorGlobalEdition.AdminAPI/Features/Ranks/SetLifetimeRank/SetLifetimeRankHandler.cs` | AdminAPI.Tests `Features/Ranks/AdminMemberRanksControllerTests` |
| Dónde se guardan los certificados | `CertificateStorage:Provider` / `AWS:S3:*` en la configuración; código en `RankEngine/Services/S3CertificateStorage.cs` y lectura en `BizCenter/Services/CertificatePdfReader.cs` | `AlmacenDeCertificadosTests`, BizCenter.Tests `Rangos/LectorDeCertificadosTests` |
| Agregar un rango | Fila en `RankDefinitions` + requisito con `LevelNo` menor que cualquier otro de ese rango + plantilla `CertificateTemplates/{SortOrder}.pdf` + tipo de comisión 10 con `LifeTimeRank = SortOrder` si paga Rank Achievement. Revisar constantes Diamond/Royal. | Toda la batería |
| Desactivar un rango | `DELETE /api/v1/admin/rank-definitions/{id}` (lo pone Inactive). El historial se conserva. | — |

Cuidados:
- Cambiar requisitos **no re-evalúa**: el efecto llega en la siguiente evaluación (cola o barrido) y en el residual de las 00:30 NY. Bajar un umbral asciende de por vida a muchos en el barrido; subirlo **no** quita rangos de por vida.
- Agregar un segundo requisito a un rango con `LevelNo` menor reemplaza al que se evalúa.
- Crear, editar o borrar un requisito invalida la caché `rank:definitions` (24 h) de `GET /api/v1/ranks/definitions` (desde `34d64ee`).
- Las columnas marcadas **(info)** en el admin no tienen efecto aunque se editen (§1.2).

---

## 9. Pruebas existentes

| Proyecto | Archivos relevantes | Qué cubren |
|---|---|---|
| `MLMConquerorGlobalEdition.RankEngine.Tests` | `Services/RankQualificationServiceTests.cs`, `RankComputationServiceTests.cs`, `CargaDeCalificacionEnBloqueTests.cs`, `EnrollmentTeamPointsServiceTests.cs`, `PersonalCustomerPointsServiceTests.cs`, `RankGateSeederTests.cs` | Puerta, ejes, topes, carga en bloque igual a la individual |
| | `Features/EvaluateRankHandlerTests.cs`, `RankReachabilityTests.cs`, `GetRankProgressHandlerTests.cs`, `ComputeProgressTests.cs`, `GetRankDefinitionsHandlerTests.cs`, certificados (`GenerateCertificateHandlerTests.cs`, `DeleteCertificateHandlerTests.cs`, `GetMemberCertificatesHandlerTests.cs`) | Ascenso, salto de rangos, alcanzabilidad de cada rango, certificados |
| | `Services/Certificate*Tests.cs`, `LocalCertificateStorageTests.cs` | PDF, nombres, almacenamiento |
| | `Validation/RankValidationSuiteTests.cs`, `PropiedadDelProgresoDeRangoTests.cs`, `Helpers/RankScenarioBuilderTests.cs` | Escenarios por rango y propiedades |
| | `Jobs/SqlServerColaDeRangoVaciaPiernasTests.cs`, `Features/SqlServerProgresoDeRangoTests.cs` (`[SqlServerFact]`) | La cola vacía piernas antes de evaluar; contra SQL Server |
| | `Jobs/ColaDeRangoTests.cs`, `Services/VaciadoDePiernasEncolaRangoTests.cs`, `Services/HistorialBorradoTests.cs`, `Services/AlmacenDeCertificadosTests.cs` | Cola y barrido en Repository (expiradas), cruces de umbral DT encolados, filtros `IsDeleted`, selección S3/Local |
| | `Escala/*` (`[EscalaFact]`, `Trait Categoria=Medicion`) | Mediciones contra la base de escala |
| `MLMConquerorGlobalEdition.CommissionEngine.Tests` | `Features/EvaluateRankAchievementsHandlerTests.cs`, `Features/RankAchievementDiasSinEvaluarTests.cs`, `Jobs/RegistroDelResidualTests.cs`, `CalculateDailyResidualHandlerTests.cs`, `SqlServerVaciarAntesDeLeerTests.cs` | Rachas, orden, idempotencia, baseline, cuotas Diamond, días sin evaluar (foto / neutro / `DAY_ALREADY_SUPERSEDED`), registro de `daily-residual` por interfaz y cola; residual |
| `MLMConquerorGlobalEdition.Domain.Tests` | `GenealogyUplineTests.cs` | Cota de 10 niveles |
| Otros | Signups.Tests `Jobs/ApplyMemberStatisticDeltasJobTests.cs`, `Features/Signups/Signup*HandlerTests.cs`; BizCenter.Tests `GetRankDashboardHandlerTests.cs`, `Reportes/FotoDiariaDePuntosTests.cs`, `Rangos/LectorDeCertificadosTests.cs`; AdminAPI.Tests `GetMemberHandlerTests.cs`, `Features/Ranks/AdminMemberRanksControllerTests.cs`, `Features/Ranks/RankDashboardRutaUnicaTests.cs` | Encolado de rango, dashboard, foto diaria, lectura de certificados de S3, override coherente, ruta única del panel |

Cómo correrlas (desde la raíz):

```powershell
dotnet test MLMConquerorGlobalEdition.RankEngine.Tests --filter "Categoria!=Medicion"
dotnet test MLMConquerorGlobalEdition.CommissionEngine.Tests --filter "FullyQualifiedName~EvaluateRankAchievements|FullyQualifiedName~RankAchievementDiasSinEvaluar|FullyQualifiedName~CalculateDailyResidual|FullyQualifiedName~RegistroDelResidual"
dotnet test MLMConquerorGlobalEdition.AdminAPI.Tests --filter "FullyQualifiedName~Features.Ranks"
dotnet test MLMConquerorGlobalEdition.Domain.Tests --filter "FullyQualifiedName~GenealogyUpline"
```

- Las `[SqlServerFact]` usan `MLM_TEST_SQLSERVER` o, si no existe, la base local `MLMConquerorGlobalEditionDb`; se saltan si no hay conexión (trabajan dentro de una transacción que se deshace).
- Las `[EscalaFact]` solo corren si `MLM_ESCALA_SQLSERVER` apunta a `MLMConquerorGlobalEditionDb_Escala`; si no, se saltan.

---

## 10. Riesgos y puntos abiertos encontrados

1. **Jobs de RankEngine envenenados.** **CORREGIDO (29-nov-2026, commit 34d64ee):** `ProcessRankQueueJob` y `RankEvaluationSweepJob` viven en `MLMConquerorGlobalEdition.Repository/Jobs` y evalúan por `IEvaluadorDeRango`; `daily-residual` se registra con `IDailyResidualJob` (Repository) y cola `commissions` explícita; cualquier planificador carga sus tipos (§5). Quedan dos pendientes aparte: la limpieza de los registros ya envenenados en cada entorno (riesgo 15) y los demás jobs con el mismo fallo (riesgo 13).
2. **Ruta duplicada** `GET /api/v1/admin/rank-definitions/dashboard`. **CORREGIDO (29-nov-2026, commit 34d64ee):** una sola acción en `RankDefinitionsController.cs:95`, que llama a `GetRankDashboardHandler` (conteos en SQL); prueba `RankDashboardRutaUnicaTests`.
3. **La barra de progreso no usaba la regla única.** **CORREGIDO (29-nov-2026, commit 34d64ee):** `GetRankProgressHandler` usa la foto de `RankQualificationService` (DT y ET con sus topes, PersonalPoints de `MemberStatistics`, puerta), `RangoActual` para el calificado y mide contra el que persigue; 100 % solo si califica.
4. **Un día sin correr el residual cortaba todas las rachas.** **CORREGIDO (29-nov-2026, commit 34d64ee):** cada día evaluado deja su marca en `CommissionPeriodRuns`; un día que falta se recupera con la foto diaria de ese día o queda neutro (ni corta ni cuenta); evaluar un día anterior a uno marcado se rechaza (`DAY_ALREADY_SUPERSEDED`) (§1.6).
5. **El ascenso de por vida no exige días seguidos**, el bono sí. **DECIDIDO (Nick, 29-nov-2026): correcto así.** El ascenso de por vida es solo lograr el rango; el bono de ese rango exige los días seguidos.
6. **Ascenso tardío por piernas profundas.** **CORREGIDO (29-nov-2026, commit 34d64ee):** el vaciado de piernas encola (`LegPoints`) a quien cruza un umbral de Dual Team, después de confirmar la tanda y sin duplicar pendientes (§1.5).
7. **Filtros de borrado inconsistentes.** **CORREGIDO (29-nov-2026, commit 34d64ee):** `IsDeleted` explícito en `MemberRankQueries` (`LiveRankHistories`), `RankComputationService`, `GetRankProgressHandler`, ramas ET (`EnrollmentTeamPointsService` y cargas en bloque) y piernas (`DualTeamTree` en `RankQualificationService`); prueba `HistorialBorradoTests`. Ver el riesgo 14 para los índices.
8. **Puerta: patrocinados de cualquier tipo y estado** cuentan para `MinSponsoredMembers` (`RankQualificationService.cs:369-370`). **DECIDIDO (Nick, 29-nov-2026): correcto así.** La puerta cuenta los puntos sin importar de dónde vengan, incluso de un cliente externo debajo de un ambassador cancelado; no se filtra por tipo ni estado.
9. **Entradas de cola agotadas con más de 48 h** quedaban pendientes para siempre. **CORREGIDO (29-nov-2026, commit 34d64ee):** el barrido las marca como expiradas (`ProcessedBy = Expirada (RankEvaluationSweepJob)`, `EXPIRADA: ` + último error) y lo registra en el log (§5).
10. **Override de rango de por vida** incoherente. **CORREGIDO (29-nov-2026, commit 34d64ee):** `SetLifetimeRankHandler` borra lógicamente las filas por encima, deja de por vida y vigente en el rango indicado, ajusta `MemberRankAchievementStates` y las rachas (lo fijado a mano no se paga, bajar no reabre lo pagado), invalida la caché y audita (§3.3).
11. **Columnas engañosas** en el admin. **CORREGIDO (29-nov-2026, commit 34d64ee):** la pantalla de requisitos las marca **(info)** con una nota de que no tienen efecto, y `MonthlyBonus` se conserva al editar (antes se guardaba 0). Las columnas siguen en la tabla.
12. **Certificados solo en disco local.** **CORREGIDO (29-nov-2026, commit 34d64ee):** S3 por defecto fuera de desarrollo; disco solo en desarrollo o con `AllowLocalOutsideDevelopment` y volumen persistente; el BizCenter los lee con sus credenciales (§2.4).
13. **Otros jobs con `JobLoadException` en Hangfire local.** **ABIERTO:** no son de rangos, pero tienen el mismo fallo del riesgo 1 y se arreglan con el mismo patrón (tipo o interfaz en Repository + implementación en el servicio dueño + cola explícita): Billing `annual-fee-stale-pending`, `deferred-payout-accounts`, `exchange-rate-refresh`, `payout-reconciliation`; SignupAPI `builder-bonus-sweep`, `contest-points-sweep`, `entrax-signup-sweep`, `fsb-sweep`; Tickets `auto-close`, `metrics-aggregator`; CommissionEngine `boost-bonus-sweep`. Después de corregirlos, limpiar sus registros como en §5.1.
14. **Índices recomendados.** **ABIERTO:** las consultas filtran ahora `IsDeleted = 0`, pero `IX_MemberRankHistories_MemberId_AchievedAt` no incluye `IsDeleted` (`MemberRankHistoryConfiguration.cs:19`); se recomienda incluirlo (o filtrarlo) y un índice `Orders(MemberId, OrderDate)`. Requiere migración; no se ha hecho.
15. **Limpieza de registros envenenados de Hangfire tras desplegar.** **ABIERTO (operativo):** el código ya no envenena, pero los registros viejos de `process-rank-queue`, `rank-evaluation-sweep` y `daily-residual` siguen en `HangFire.Hash` de cada entorno donde fallaron. SQL y pasos en §5.1.
