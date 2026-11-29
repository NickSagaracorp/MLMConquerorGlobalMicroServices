# Car Bonus

Alcance: cálculo mensual del Car Bonus en el CommissionEngine (comando, job mensual y barrido diario), su regla de calificación con los datos al cierre del mes y las pantallas del Car por mes en el BizCenter y en el admin. Lo común a todas las comisiones (CommissionTypes, ciclo de vida de `CommissionEarnings`, pagos y payout) está en [comisiones-general.md](comisiones-general.md).

Última revisión: 29-nov-2026 (horarios en hora de Nueva York)

---

## 1. Qué es y cómo funciona

El Car Bonus paga un monto fijo al mes (hoy 500 USD) a cada embajador que, **al cierre del mes**, cumple dos condiciones:

1. **Puntos personales**: su suscripción activa más reciente vale al menos `CommissionTypes.PersonalPoints` (hoy 6). Elite y Turbo valen 6, VIP vale 1, Lifestyle Ambassador 2 vale 0.
2. **Puntos de equipo**: la suma de los puntos de **todo su equipo de inscripción** (todos los descendientes en el Enrollment Tree, sin límite de profundidad y sin él mismo) con suscripción activa al cierre llega a `CommissionTypes.TeamPoints` (hoy 1000).

"Embajador" aquí significa: tiene una suscripción Elite (nivel 3) o Turbo (nivel 4) activa al cierre (`MLMConquerorGlobalEdition.CommissionEngine/Features/CalculateCarBonus/CalculateCarBonusHandler.cs:88-93`).

"Al cierre del mes" significa: el estado que tenía cada suscripción el día 1 del mes siguiente a las 00:00 en hora de Nueva York (corte exclusivo), reconstruido con `MembershipStatusHistories` (ver sección 6.3). Así, un mes pasado se califica con los datos de entonces aunque hoy alguien esté cancelado o se haya activado después.

### 1.1 Flujo paso a paso

```mermaid
flowchart TD
    A[CarBonusJob día 1, 01:30 NY<br/>o CarBonusSweepJob diario 02:30 NY] -->|CalculateCarBonusCommand mes| B{Tipo 85 activo<br/>y categoría 4?}
    B -- no --> X1[Failure NO_CAR_BONUS_TYPE]
    B -- sí --> C{¿Ya calculado?<br/>CommissionEarnings tipo 85 del mes<br/>o CommissionPeriodRuns Car}
    C -- sí --> X2[Failure ALREADY_CALCULATED]
    C -- no --> D[Suscripciones activas al cierre<br/>SuscripcionesAlCorte.ActivasAl]
    D --> E{¿Hay Elite/Turbo?}
    E -- no --> F[Marca CommissionPeriodRuns<br/>si el mes ya terminó; 0 pagos]
    E -- sí --> G[Une GenealogyTree vigente con las activas<br/>ordena por Node y arma suma acumulada]
    G --> H[Por embajador: puntos personales >= PersonalPoints?<br/>tiene Node?<br/>puntos del tramo de su Node >= TeamPoints?]
    H --> I[CommissionEarning Pending<br/>Amount = CommissionTypes.Amount o 500<br/>PaymentDate = día 15 del mes siguiente]
    I --> J[Un solo SaveChanges:<br/>pagos + marca CommissionPeriodRuns]
```

Detalle con referencias:

| Paso | Qué hace | Dónde |
|---|---|---|
| 1 | Normaliza el periodo al día 1 del mes; sin `PeriodDate`, usa el mes en curso | `MLMConquerorGlobalEdition.CommissionEngine/Features/CalculateCarBonus/CalculateCarBonusHandler.cs:39-42` |
| 2 | Lee el tipo 85, exige `IsActive` y `CommissionCategoryId = 4` | `.../CalculateCarBonusHandler.cs:45-52` |
| 3 | Idempotencia: sale con `ALREADY_CALCULATED` si hay pagos del tipo 85 con `PeriodDate` en el mes o una fila `CommissionPeriodRuns` (`Bonus='Car'`, `PeriodStart`=día 1) | `.../CalculateCarBonusHandler.cs:55-69` |
| 4 | Suscripciones activas al cierre (día 1 del mes siguiente) con su estado de entonces | `.../CalculateCarBonusHandler.cs:74-81` |
| 5 | Nivel vigente por miembro = su suscripción activa con `CreationDate` más reciente | `.../CalculateCarBonusHandler.cs:83-86` |
| 6 | Embajadores = miembros con suscripción activa nivel 3 o 4 | `.../CalculateCarBonusHandler.cs:89-93` |
| 7 | Sin embajadores: marca el periodo (si terminó) y devuelve éxito con 0 registros | `.../CalculateCarBonusHandler.cs:95-106` |
| 8 | Une el árbol de inscripción vigente (`GenealogyTree.CurrentUnder(raíz)`) con las activas en una consulta | `.../CalculateCarBonusHandler.cs:112-116` |
| 9 | Un registro por miembro ordenado por `Node` y suma acumulada de puntos; el equipo de un nodo es el tramo contiguo `[nodo, hermano siguiente)` | `.../CalculateCarBonusHandler.cs:120-139` |
| 10 | Por embajador: puntos personales, `Node` presente (si falta, se omite: "falla cerrado") y puntos del equipo sin los propios | `.../CalculateCarBonusHandler.cs:151-182` |
| 11 | Monto: `ActiveAmount` (= `Amount`) o 500 si es null; si es <= 0 se omite | `.../CalculateCarBonusHandler.cs:184-189` |
| 12 | Crea `CommissionEarning` en `Pending`, `PeriodDate` = día 1, `PaymentDate` = día 15 del mes siguiente, `Notes = car-bonus-yyyy-MM` | `.../CalculateCarBonusHandler.cs:149`, `:191-204` |
| 13 | Guarda pagos y marca en el mismo `SaveChanges` (todo o nada) | `.../CalculateCarBonusHandler.cs:208-211` |
| 14 | La marca solo se escribe si el mes ya terminó (`fin <= now`) | `.../CalculateCarBonusHandler.cs:227-241` |

El resultado (`CalculationResultResponse`) trae `RecordsCreated`, `TotalAmountCalculated` y `SkippedReasons` con un motivo por embajador omitido (`personal points X < required Y`, `no enrollment Node`, `team points X < required Y`).

## 2. Partes que lo componen

| Parte | Proyecto | Archivo |
|---|---|---|
| Comando | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Features/CalculateCarBonus/CalculateCarBonusCommand.cs:12` |
| Manejador (cálculo) | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Features/CalculateCarBonus/CalculateCarBonusHandler.cs` |
| Job mensual | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Jobs/CarBonusJob.cs` |
| Barrido diario | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Jobs/CarBonusSweepJob.cs` |
| Registro de jobs (Hangfire) | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Program.cs:71-72`, `:233-243` |
| Activas al corte | Repository | `MLMConquerorGlobalEdition.Repository/Queries/SuscripcionesAlCorte.cs:24-35` |
| Subárbol de inscripción | Repository | `MLMConquerorGlobalEdition.Repository/Queries/GenealogySubtree.cs:36` (`NodeOfAsync`), `:215` (`CurrentUnder`) |
| Historial de estados | Repository | `MLMConquerorGlobalEdition.Repository/Interceptors/StatusHistoryInterceptor.cs` |
| Marca de periodo | Domain / Repository | `MLMConquerorGlobalEdition.Domain/Entities/Commission/CommissionPeriodRun.cs`, `MLMConquerorGlobalEdition.Repository/Configurations/Commission/CommissionPeriodRunConfiguration.cs:17` |
| Servicio de pantallas (compartido BizCenter/admin) | Repository | `MLMConquerorGlobalEdition.Repository/Services/Commissions/CommissionsService.cs:818-1044` |
| Endpoints miembro | BizCenter (API) | `MLMConquerorGlobalEdition.BizCenter/Controllers/CommissionsController.cs:268-317` y `Features/Commissions/GetCarBonus*` |
| Endpoints admin | AdminAPI | `MLMConquerorGlobalEdition.AdminAPI/Controllers/AdminMemberCommissionsController.cs:188-220` |
| Componente de UI (único, sirve a los dos portales) | SharedComponents | `MLMConquerorGlobalEdition.SharedComponents/Components/Commissions/CarBonusReport.razor` |
| Navegador de periodos | SharedComponents | `MLMConquerorGlobalEdition.SharedComponents/Components/Common/PeriodNavigator.razor` |
| Página BizCenter web | BizCenterWeb | `MLMConquerorGlobalEdition.BizCenterWeb/Components/Pages/CarBonus.razor` (`/commissions/car-bonus`, rol Ambassador) |
| Página BizCenter app | BizCenterApp (MAUI) | `MLMConquerorGlobalEdition.BizCenterApp/Components/Pages/CarBonus.razor` |
| Pestaña en el admin | AdminWeb | `MLMConquerorGlobalEdition.AdminWeb/Components/Pages/AdminMemberProfile.razor:357-363` |
| Textos (9 idiomas, claves `Car.*`) | SharedComponents | `MLMConquerorGlobalEdition.SharedComponents/Resources/SharedResources*.resx` |
| Semilla del tipo 85 | Repository | `MLMConquerorGlobalEdition.Repository/Configurations/CommissionTypeSeedConfiguration.cs:638-650`; migración `MLMConquerorGlobalEdition.Repository/Migrations/20260421205728_AddCarBonusCommissionType.cs:14-17` |

Relación: el CommissionEngine escribe `CommissionEarnings` y `CommissionPeriodRuns`. BizCenter y AdminAPI solo leen, a través de `CommissionsService` (Repository). Las pantallas web y MAUI usan el mismo componente `CarBonusReport`; el admin le cambia `ApiBaseUrl` a `api/v1/admin/members/{MemberId}/commissions`.

## 3. API

No hay endpoint para lanzar el cálculo del Car a mano: `MLMConquerorGlobalEdition.CommissionEngine/Controllers/CommissionsController.cs` expone Presidential, Boost, Matching y otros, pero no Car. El cálculo solo corre por los dos jobs de Hangfire (sección 5).

### 3.1 BizCenter (miembro que llama)

Controlador `MLMConquerorGlobalEdition.BizCenter/Controllers/CommissionsController.cs`, ruta base `api/v1/bizcenter/commissions`, `[Authorize]` (`:46-47`). El miembro sale del token, salvo en la rama.

| Método y ruta | Línea | Qué devuelve | Autorización extra |
|---|---|---|---|
| `GET car-bonus/stats?month=yyyy-MM-01` | `:269-276` | Progreso del mes: puntos de equipo, personales, si califica, si ya se calculó y lo pagado. Sin `month`, el mes en curso | — |
| `GET car-bonus/ambassadors?month=` | `:279-288` | Todo el equipo de inscripción con suscripción activa al cierre, con sus puntos | — |
| `GET car-bonus/ambassadors/{memberId}/branch?month=` | `:291-303` | Detalle de la rama de un miembro (él y su equipo activo): orden, nivel, vencimiento, puntos | `IDownlineGuard.PuedeVerRamaDePatrocinioAsync` contra el árbol de patrocinio; si no es de su red, 403 `FORBIDDEN` |
| `GET car-bonus?page&pageSize&from&to` | `:306-317` | Historial paginado de pagos del Car (filtra por `EarnedDate`) | — |

### 3.2 Admin (un miembro cualquiera)

Controlador `MLMConquerorGlobalEdition.AdminAPI/Controllers/AdminMemberCommissionsController.cs`, ruta `api/v1/admin/members/{memberId}/commissions`, `[Authorize(Roles = "SuperAdmin,Admin")]` (`:23-24`).

| Método y ruta | Línea |
|---|---|
| `GET car-bonus?page&pageSize&fromDate&toDate` | `:190-204` |
| `GET car-bonus/stats?month=` | `:206-209` |
| `GET car-bonus/ambassadors?month=` | `:211-215` |
| `GET car-bonus/ambassadors/{branchMemberId}/branch?month=` | `:217-220` (no valida que la rama sea del `memberId`; el rol admin ya lo permite) |

### 3.3 Pantalla y navegación por mes

`CarBonusReport.razor` pide `stats`, `ambassadors` y la primera página del historial en paralelo (`MLMConquerorGlobalEdition.SharedComponents/Components/Commissions/CarBonusReport.razor:433-437`). El `PeriodNavigator` (`:21-49`) permite ir hacia atrás hasta el mes del alta (`FirstMonth`, sale de `MemberProfiles.EnrollDate`; `CommissionsService.cs:578-582`, `CarBonusReport.razor:393`) y hacia adelante hasta el mes en curso. Al cambiar de mes se envía `?month=yyyy-MM-01` (`:395`). Las insignias muestran: Calificado / No calificado, puntos personales, y según el estado del mes "En curso", "Aún sin calcular" o "Pagado $X" (`:25-46`).

El parámetro `TeamApiBaseUrl` del componente (`:365`) se declara pero no se usa en el archivo.

## 4. Tablas

| Tabla | Lee / escribe | Columnas clave | Uso |
|---|---|---|---|
| `CommissionTypes` | Lee | `Id=85`, `CommissionCategoryId=4`, `IsActive`, `PersonalPoints`, `TeamPoints`, `Amount` | Encendido y umbrales |
| `MembershipSubscriptions` | Lee | `MemberId`, `MembershipLevelId`, `SubscriptionStatus`, `StartDate`, `CreationDate`, `IsDeleted`, `EndDate`, `LastOrderId` | Quién estaba activo y con qué nivel |
| `MembershipStatusHistories` | Lee | `SubscriptionId`, `MemberId`, `OldStatus`, `NewStatus`, `ChangedAt` | Reconstruir el estado al corte |
| `GenealogyTree` | Lee | `MemberId`, `Node` (hierarchyid), `IsDeleted` | Equipo de inscripción por rango de `Node` |
| `CommissionEarnings` | Lee y escribe | `CommissionTypeId=85`, `BeneficiaryMemberId`, `Amount`, `Status`, `PeriodDate` (día 1), `EarnedDate`, `PaymentDate` (día 15 siguiente), `Notes` | Pagos e idempotencia |
| `CommissionPeriodRuns` | Lee y escribe | `Bonus='Car'`, `PeriodStart`, `RecordsCreated`, `TotalAmount`; índice único (`Bonus`,`PeriodStart`) | Marca de mes calculado aunque no pague a nadie |
| `MemberProfiles`, `MembershipLevels`, `Orders` | Lee (solo pantallas) | `EnrollDate`, nombres, `OrderNo` | Navegación y desglose |
| `ErrorLogs` | Escribe (indirecto) | `CodeSection = CalculateCarBonusCommand` | Si el manejador lanza una excepción (sección 7) |

## 5. Procesos recurrentes

Ambos jobs están en la cola `commissions` del servidor Hangfire del CommissionEngine (`Program.cs:90-94`).

| Job | Id Hangfire | Cron (zona America/New_York) | Qué calcula | Registro |
|---|---|---|---|---|
| `CarBonusJob` | `car-bonus` | `30 1 1 * *` (día 1, 01:30 NY) | El mes que cerró: el anterior a `Now` (hora de Nueva York) | `MLMConquerorGlobalEdition.CommissionEngine/Program.cs:233-237`; lógica `Jobs/CarBonusJob.cs:26-48` |
| `CarBonusSweepJob` | `car-bonus-sweep` | `30 2 * * *` (diario, 02:30 NY) | Solo el mes anterior (`LookbackMonths = 1`), meses cerrados en Nueva York | `Program.cs:239-243`; lógica `Jobs/CarBonusSweepJob.cs:21`, `:37-65` |

- **Hora** (CORREGIDO): antes el cron se evaluaba en UTC (05:00 UTC, que era 00:00 en invierno o 01:00 en verano del día 1 en Nueva York, justo en el límite) y el mes se decidía con `DateTime.Now`, la hora del servidor. Ahora los dos crons van con `TimeZone = HoraNuevaYork.Zona` y el mes sale de `IDateTimeProvider.Now`, que es hora de Nueva York sin depender de la zona del servidor ni del contenedor (`MLMConquerorGlobalEdition.SharedKernel/HoraNuevaYork.cs`). A las 01:30 NY del día 1 ya es el mes nuevo todo el año, con una hora y media de margen.
- **Idempotencia**: el manejador sale con `ALREADY_CALCULATED` si el mes tiene pagos del tipo 85 o una marca `CommissionPeriodRuns` (`CalculateCarBonusHandler.cs:55-69`). La marca va en el mismo guardado que los pagos y el índice único impide dos marcas del mismo mes (`CommissionPeriodRunConfiguration.cs:16-17`).
- **Barrido**: recupera el mes anterior si el job del día 1 no corrió o falló. No toca meses más viejos (decisión vigente; prueba `DatosDelPeriodoTests.El_barrido_del_Car_solo_recupera_el_mes_anterior`). Lleva `[DisableConcurrentExecution(3600)]` (`CarBonusSweepJob.cs:18`) y no registra en el log `ALREADY_CALCULATED` ni `NO_CAR_BONUS_TYPE` (`:56`).
- **Mes en curso**: el job y el barrido nunca piden el mes en curso. Si alguien lo pidiera (por ejemplo con el comando sin `PeriodDate`), se usaría el estado de hoy, no se escribiría la marca y los pagos creados bloquearían ese mes para siempre por la regla de idempotencia (ver riesgos, sección 7.1).

## 6. Reglas de negocio y parámetros

### 6.1 Dónde vive cada parámetro

| Parámetro | Dónde vive | Valor actual (base LOCAL, SELECT del 29-nov-2026) | Cómo cambiarlo |
|---|---|---|---|
| Encendido | `CommissionTypes.IsActive` (Id 85) | 1 | Admin, pantalla `/admin/config/commission-types` (botón borrar = desactivar). Para reactivar no encontré control en esa pantalla: `UPDATE CommissionTypes SET IsActive=1 WHERE Id=85` |
| Monto mensual | `CommissionTypes.Amount` (Id 85); si es null, 500 fijo en código | 500.00 | Admin (campo Amount) |
| Puntos personales mínimos | `CommissionTypes.PersonalPoints` | 6 | Admin (Personal Points) |
| Puntos de equipo mínimos | `CommissionTypes.TeamPoints` | 1000 | Admin (Team Points) |
| Id del tipo | Constante `CarBonusTypeId = 85` | 85 | Código: `CalculateCarBonusHandler.cs:19` y `CommissionsService.cs:22` |
| Categoría exigida | Constante `CarBonusCategoryId = 4` | 4 (Leadership Bonuses) | Código: `CalculateCarBonusHandler.cs:20`. Si se cambia la categoría del tipo en el admin, el cálculo sale con `NO_CAR_BONUS_TYPE` |
| Puntos por nivel | Constante `LevelPoints = {2:1, 3:6, 4:6}` (VIP 1, Elite 6, Turbo 6; nivel 1 = 0) | — | Código, en DOS sitios que deben coincidir: `CalculateCarBonusHandler.cs:17` y `CommissionsService.cs:25` |
| Niveles que son "embajador" | Literal `MembershipLevelId == 3 \|\| == 4` | Elite, Turbo | `CalculateCarBonusHandler.cs:90` y `CommissionsService.cs:905` |
| Fecha de pago | Día 15 del mes siguiente, fijo | — | Código: `CalculateCarBonusHandler.cs:149`. `CommissionTypes.PaymentDelayDays` (15) **no se usa** en el Car |
| Meses que recupera el barrido | `LookbackMonths = 1` | 1 | Código: `CarBonusSweepJob.cs:21` |
| Horarios | Cron en `Program.cs`, zona `HoraNuevaYork.Zona` | día 1 01:30 NY y diario 02:30 NY | `Program.cs:233-243` (Hangfire actualiza el recurrente al arrancar) |

Columnas de `CommissionTypes` que **no** afectan al Car aunque existan: `AmountPromo`, `PaymentDelayDays`, `MaxEnrollmentTeamPointsPerBranch` / `MaxTeamPointsPerBranch` (no hay tope por rama), `LifeTimeRank`, `CurrentRank`, `IsEnrollmentBased`.

Encender o apagar el Car es solo con `CommissionTypes.IsActive`. Con el tipo inactivo, el manejador devuelve `NO_CAR_BONUS_TYPE` (`CalculateCarBonusHandler.cs:50-52`), el barrido lo calla y el job del día 1 lo registra como error en el log. La pantalla sigue mostrando progreso con los umbrales por defecto 1000/6 (`CommissionsService.cs:868-874`) pero "Calificado" sale falso porque exige el tipo activo (`:936-937`).

### 6.2 Reglas que están en el código

- Puntos personales y nivel: los de la suscripción activa al cierre con `CreationDate` más reciente (`CalculateCarBonusHandler.cs:83-86`, `:154-155`). Un embajador que bajó a VIP (1 punto) queda omitido aunque conserve otra suscripción Elite activa más vieja.
- El equipo cuenta a todos los descendientes del nodo vigente en el Enrollment Tree, a cualquier profundidad, sin el propio embajador (`:171-176`). Cada miembro cuenta una vez, por su suscripción activa más reciente (`:120-129`).
- Sin `GenealogyTree.Node` el embajador se omite con motivo "no enrollment Node" (`:163-168`).
- No se revisa el estado de la cuenta del miembro (`MemberProfiles.Status`): cuenta solo la suscripción.

### 6.3 Cómo se sabe el estado "al cierre" (SuscripcionesAlCorte)

`MLMConquerorGlobalEdition.Repository/Queries/SuscripcionesAlCorte.cs:24-35`. Una suscripción estaba activa al corte si:

1. `IsDeleted = 0` y `StartDate < corte`, y
2. su estado de entonces es `Active` (1). El estado de entonces es el `OldStatus` del **primer** cambio en `MembershipStatusHistories` con `ChangedAt >= corte` y `OldStatus` no nulo; si no hubo cambios después del corte, es el `SubscriptionStatus` de hoy.

La fila del alta (`OldStatus` nulo) se ignora a propósito para no esconder suscripciones importadas cuya alta se registró después (prueba `DatosDelPeriodoTests.La_fila_del_alta_en_el_historial_no_esconde_una_suscripcion_importada`).

`MembershipStatusHistories` la escribe `StatusHistoryInterceptor` en cada `SaveChanges` de EF. **No ve `ExecuteUpdate` ni SQL crudo** (`StatusHistoryInterceptor.cs:30`): un cambio de estado hecho así deja el historial incompleto y el cálculo de meses pasados lo tomará como si siempre hubiera tenido el estado de hoy.

## 7. Dónde revisar si hay un error

| Síntoma | Dónde mirar |
|---|---|
| Nadie cobró el Car de un mes | Log del CommissionEngine: `CarBonus yyyy-MM failed: [CODE]`. Con `NO_CAR_BONUS_TYPE`: `SELECT Id,IsActive,CommissionCategoryId FROM CommissionTypes WHERE Id=85`. Con `ALREADY_CALCULATED`: `SELECT * FROM CommissionPeriodRuns WHERE Bonus='Car'` y `SELECT PeriodDate,COUNT(*) FROM CommissionEarnings WHERE CommissionTypeId=85 GROUP BY PeriodDate` |
| El job dice "completed" pero no hay pagos ni marca | El job no relanza excepciones: `ErrorHandlingBehavior` las convierte en `INTERNAL_ERROR` y Hangfire lo marca como exitoso (`MLMConquerorGlobalEdition.SharedKernel.Server/Behaviors/ErrorHandlingBehavior.cs:50-90`). Revisar `ErrorLogs` con `CodeSection='CalculateCarBonusCommand'` |
| Un mes salió con 0 pagos y no se recalcula | Hay marca en `CommissionPeriodRuns` con `RecordsCreated=0`. Es lo esperado: el mes ya se calculó |
| Un embajador dice que calificaba y no cobró | Recalcular mentalmente con la pantalla del admin (`car-bonus/stats?month=`), que usa la misma regla. Si la pantalla dice Calificado y no hay pago: comparar `LevelPoints` y la regla de embajador entre `CalculateCarBonusHandler.cs` y `CommissionsService.cs`; revisar si le falta `GenealogyTree.Node` |
| Un cancelado cobró, o un activo no contó, en un mes pasado | `MembershipStatusHistories` de esa suscripción (`ChangedAt` alrededor del corte). Si falta el cambio, alguien cambió el estado sin EF |
| Error de clave única en `CommissionPeriodRuns` | Dos corridas del mismo mes a la vez (por ejemplo `car-bonus` y `car-bonus-sweep` el día 1, o un disparo manual en Hangfire). Una de las dos gana; la otra devuelve `INTERNAL_ERROR` |
| La pantalla muestra "Aún sin calcular" en un mes pasado | No hay marca ni pagos para ese mes: el job y el barrido no lo cubrieron (meses anteriores al anterior no se recuperan solos) |
| La pantalla tarda en la raíz | Medido con el millón de escala: 3 a 9 s para la raíz, 0,1 s para un miembro mediano (commit f524ce5). `CurrentUnder` sobre un equipo de cientos de miles |
| Fecha de pago distinta a la esperada | Es el día 15 del mes siguiente, fijo en código; `PaymentDelayDays` no aplica |

### 7.1 Riesgos conocidos

- **Mes en curso**: `CalculateCarBonusCommand(null)` calcula el mes en curso con el estado de hoy, no marca, y los pagos creados hacen que el mes ya no se recalcule al cerrarse. Hoy nadie lo llama así en producción (no hay endpoint), pero un disparo manual futuro debe pasar siempre un mes terminado.
- **`LevelPoints` duplicado** en motor y servicio de pantallas: si se cambia uno solo, la pantalla y el pago dejan de coincidir.
- **Cambio de categoría o de Id** del tipo desde el admin apaga el Car sin aviso (`NO_CAR_BONUS_TYPE`, silenciado en el barrido).
- **Recalcular un mes** no tiene camino oficial: hay que borrar los pagos del tipo 85 del mes (solo si siguen `Pending`) y la fila de `CommissionPeriodRuns`, y esperar al barrido (solo si es el mes anterior) o correr el manejador por otro medio. Se recomienda no hacerlo sin decisión explícita.

## 8. Dónde modificar

| Quiero cambiar | Archivo / tabla | Pruebas a correr |
|---|---|---|
| Monto, puntos personales o de equipo | `CommissionTypes` Id 85 desde el admin (`Amount`, `PersonalPoints`, `TeamPoints`). Si además debe quedar en semilla para bases nuevas: `CommissionTypeSeedConfiguration.cs:638-650` + migración | Ninguna de código; verificar en la pantalla `car-bonus/stats` |
| Encender / apagar | `CommissionTypes.IsActive` (Id 85) | — |
| Puntos por nivel o qué niveles son embajador | `CalculateCarBonusHandler.cs:17`, `:90` **y** `CommissionsService.cs:25`, `:905` | `CalculateCarBonusHandlerTests`, `DatosDelPeriodoTests`, `PeriodosDelCarYDelBoostTests` |
| Topar puntos por rama | `CalculateCarBonusHandler.cs:170-176` (hoy no hay tope) y `CommissionsService.cs:880-896` | Las mismas tres |
| Fecha de pago | `CalculateCarBonusHandler.cs:149` | `CalculateCarBonusHandlerTests` |
| Cuántos meses recupera el barrido | `CarBonusSweepJob.cs:21` | `DatosDelPeriodoTests.El_barrido_del_Car_solo_recupera_el_mes_anterior` (hay que ajustarla) |
| Horario | `Program.cs:233-243` (zona `HoraNuevaYork.Zona`) | `HoraNuevaYorkTests` (Domain.Tests) |
| Cómo se reconstruye el estado al corte | `SuscripcionesAlCorte.cs` (lo usan también el Boost y las pantallas) | `DatosDelPeriodoTests`, `PeriodosDelCarYDelBoostTests` (incluida la de SQL Server) |
| Textos de la pantalla | `SharedResources*.resx`, claves `Car.*`, en los 9 idiomas | — |

## 9. Pruebas y verificación

### 9.1 Pruebas existentes

| Proyecto | Clase | Qué cubre |
|---|---|---|
| `MLMConquerorGlobalEdition.CommissionEngine.Tests` | `Features/CalculateCarBonusHandlerTests.cs` | Equipo por `Node` (miembro con dos nodos cuenta por el vigente), embajador sin `Node` omitido con motivo, puntos personales de la suscripción más reciente |
| idem | `Features/DatosDelPeriodoTests.cs` | Mes pasado cuenta a quien estaba activo entonces aunque hoy esté cancelado; no cuenta a quien empezó después ni a quien estaba cancelado; fila del alta; barrido solo mes anterior |
| idem | `Features/PeriodoCalculadoTests.cs:96` | Un mes pasado sin ganadores queda marcado y no se recalcula |
| `MLMConquerorGlobalEdition.BizCenter.Tests` | `Reportes/PeriodosDelCarYDelBoostTests.cs` | Pantalla de un mes pasado con el equipo al cierre; "pagado" de un mes calculado; prueba `[SqlServerFact]` que comprueba que la consulta se traduce en SQL Server y da lo mismo |
| idem | `Reportes/CommissionsServiceRelojTests.cs:65` | El mes de la pantalla sale del reloj |
| idem | `PropiedadEnElCentroDeNegociosTests.cs` | La rama ajena devuelve 403 |

Comandos (desde la raíz):

```
dotnet test MLMConquerorGlobalEdition.CommissionEngine.Tests --filter "FullyQualifiedName~CalculateCarBonusHandlerTests|FullyQualifiedName~DatosDelPeriodoTests|FullyQualifiedName~PeriodoCalculadoTests"
dotnet test MLMConquerorGlobalEdition.BizCenter.Tests --filter "FullyQualifiedName~PeriodosDelCarYDelBoostTests|FullyQualifiedName~CommissionsServiceRelojTests"
```

Las del motor usan base en memoria. La `[SqlServerFact]` usa la base local (o la de la variable `MLM_TEST_SQLSERVER`), trabaja en una transacción, y se marca como saltada si no hay SQL Server o la base no tiene las migraciones (`MLMConquerorGlobalEdition.BizCenter.Tests/Reportes/SqlServerReportes.cs:11-20`).

### 9.2 Emulador

`MLMConquerorGlobalEdition.EmulacionRecompra` es una herramienta interna que corre el código real contra la base local (o la de escala con `--escala`) dentro de una transacción que se deshace al final. La única excepción es `--guardar`, que confirma los cambios y solo se permite en la base local (`MLMConquerorGlobalEdition.EmulacionRecompra/Program.cs:43`, `:54-58`).

| Opción | Qué hace con el Car | Línea |
|---|---|---|
| `--medir` | Corre el Car del mes siguiente (no marcado) y mide tiempo y viajes a la base | `Program.cs:297-298` |
| `--medir-barridos` | Corre el Car como barrido dos veces; la segunda debe salir por la marca. Ojo: recorre 3 meses, no 1 como el barrido actual | `Program.cs:385-392` |
| `--medir-pantallas` | Mide `GetCarBonusStatsAsync` y `GetCarBonusAmbassadorsAsync` del mes anterior para la raíz y un miembro mediano | `Program.cs:413-432` |
| `--sql-lentos` | Imprime las consultas de más de 200 ms | `Program.cs:39` |

Ejemplo: `dotnet run --project MLMConquerorGlobalEdition.EmulacionRecompra -- --medir-pantallas --sql-lentos`.

Mediciones registradas con el millón de escala: Car completo 28 s (commit 7b8c9f2), barrido 77 s la primera vez y 0,4 s la segunda (059c732).
