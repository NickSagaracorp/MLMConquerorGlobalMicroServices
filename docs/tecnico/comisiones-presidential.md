# Presidential Bonus

Alcance: cálculo mensual del Presidential Bonus en el CommissionEngine (comando, job mensual y endpoint manual), sus parámetros en `CommissionTypes` y las pantallas de consulta del BizCenter y del admin. Lo común a todas las comisiones (CommissionTypes, ciclo de vida de `CommissionEarnings`, pagos y payout) está en [comisiones-general.md](comisiones-general.md).

Última revisión: 29-nov-2026 (horarios en hora de Nueva York; refleja el commit 063555f)

---

## 1. Qué es y cómo funciona

El Presidential Bonus es el bono de liderazgo por porcentaje: cada **mes cerrado** paga a quien tenía, **al cierre del mes**, **rango de por vida Jade o superior** el **20 % de los puntos de su pierna débil** del Dual Team (la menor entre izquierda y derecha) **al cierre del mes**. La descripción sembrada lo resume como "20 % of your Dual Team second-leg volume monthly. Unlocked at Jade rank (Lifetime Rank)" (`MLMConquerorGlobalEdition.Repository/Configurations/CommissionTypeSeedConfiguration.cs:309`).

Fórmula por miembro: `monto = round(min(LeftLegPoints, RightLegPoints) × Percentage / 100, 2)`.

- **Piernas al cierre**: las de la foto diaria (`DailyPointsSnapshots`) del **último día del mes**, que el job del residual escribe a las 00:30 NY del día 1, antes de este cálculo (01:00 NY). **Respaldo**: si ese día no tiene foto (el residual falló, o el mes ya pasó de los 45 días que se guardan), se vacía la cola de piernas y se leen las de `DualTeamTree` en el momento de correr, y se avisa en `SkippedReasons` y en `Notes` (`origen = live`).
- **Rango de por vida al cierre**: el mayor `RankDefinitions.SortOrder` de `MemberRankHistories` no borrado con `AchievedAt` **antes del día 1 del mes siguiente**. Un rango logrado después no cuenta para ese mes.
- **Solo meses cerrados**: el mes en curso o uno futuro se rechazan (`PERIOD_NOT_CLOSED`, `FUTURE_PERIOD`). Sin fecha se calcula el mes que acaba de cerrar, igual que el job.
- **Fecha de pago**: `PaymentDelayDays` días después del último día del mes (con 15, el día 15 del mes siguiente en cualquier mes, como dice la descripción "Paid on the 15th").

### 1.1 Flujo paso a paso

```mermaid
flowchart TD
    A[PresidentialBonusJob día 1, 01:00 NY<br/>o POST calculate/presidential-bonus] --> B{¿Mes cerrado?<br/>ReglasDePeriodo.ValidarMesCerrado}
    B -- no --> X0[Failure PERIOD_NOT_CLOSED / FUTURE_PERIOD]
    B -- sí --> C{Tipos Presidential activos?<br/>cat 4, Percentage>0, LifeTimeRank>0, no alta}
    C -- no --> X1[Failure NO_PRESIDENTIAL_TYPES]
    C -- sí --> L{Candado sp_getapplock<br/>comisiones:Presidential}
    L -- ocupado --> X3[Failure CALCULATION_IN_PROGRESS]
    L -- tomado --> D{¿Ya calculado el mes?<br/>CommissionEarnings de esos tipos<br/>o CommissionPeriodRuns Presidential}
    D -- sí --> X2[Failure ALREADY_CALCULATED]
    D -- no --> E[Rango de por vida al cierre<br/>agrupado en SQL, solo los que llegan al mínimo]
    E --> F{¿Foto del último día del mes?}
    F -- sí --> G1[Piernas de DailyPointsSnapshots<br/>solo de los calificados]
    F -- no --> G2[Vacía la cola de piernas y lee DualTeamTree<br/>solo de los calificados; aviso en SkippedReasons]
    G1 --> H[CommissionEarning Pending<br/>PaymentDate = último día del mes + PaymentDelayDays]
    G2 --> H
    H --> I[Un solo SaveChanges:<br/>pagos + marca CommissionPeriodRuns]
```

| Paso | Qué hace | Dónde |
|---|---|---|
| 1 | Periodo = día 1 del mes de `PeriodDate`; sin él, el mes que acaba de cerrar (`ReglasDePeriodo.MesCerrado`) | `MLMConquerorGlobalEdition.CommissionEngine/Features/CalculatePresidentialBonus/CalculatePresidentialBonusHandler.cs:55-59` |
| 2 | Solo meses cerrados: mes en curso → `PERIOD_NOT_CLOSED`, futuro → `FUTURE_PERIOD` | `.../CalculatePresidentialBonusHandler.cs:61-63`; regla en `MLMConquerorGlobalEdition.CommissionEngine/Features/Comun/ReglasDePeriodo.cs:66-76` |
| 3 | Selección de tipos: `IsActive`, categoría 4, `Percentage > 0`, `LifeTimeRank > 0`, `!IsPaidOnSignup` (así quedan fuera Boost, Car y antigüedad) | `.../CalculatePresidentialBonusHandler.cs:69-79` |
| 4 | Candado de sesión `sp_getapplock` por bono (`CandadoDeCalculo`): una sola corrida a la vez entre job y endpoint; la segunda sale con `CALCULATION_IN_PROGRESS` sin esperar | `.../CalculatePresidentialBonusHandler.cs:81-85`; `MLMConquerorGlobalEdition.Repository/Services/Commissions/CandadoDeCalculo.cs:32` |
| 5 | Idempotencia: pagos de esos tipos con `PeriodDate` en el mes, o fila `CommissionPeriodRuns` (`Bonus='Presidential'`, `PeriodStart`) | `.../CalculatePresidentialBonusHandler.cs:87-99` |
| 6 | Rango de por vida al cierre (`AchievedAt < día 1 siguiente`, `IsDeleted = 0`), agrupado en la base y solo los que llegan al rango mínimo de algún tipo | `.../CalculatePresidentialBonusHandler.cs:101-111` |
| 7 | Piernas de la foto del último día del mes, solo de los calificados (subconsulta `CalificadosAlCierre`) | `.../CalculatePresidentialBonusHandler.cs:116-132`, `:229-236` |
| 8 | Respaldo sin foto: `LegPointMaintenance.DrainAsync` (espera hasta 120 s el candado de piernas) y piernas de `DualTeamTree` de los calificados; añade el aviso `No daily points snapshot for …` | `.../CalculatePresidentialBonusHandler.cs:133-144` |
| 9 | Por cada tipo, miembros con rango >= `LifeTimeRank`; omite a quien no tiene piernas al cierre o tiene pierna débil 0 | `.../CalculatePresidentialBonusHandler.cs:147-177` |
| 10 | Monto = pierna débil × `Percentage` / 100, redondeado a 2; omite si da 0 | `.../CalculatePresidentialBonusHandler.cs:179-186` |
| 11 | Crea `CommissionEarning` `Pending`, `PeriodDate` = día 1, `PaymentDate = ReglasDePeriodo.FechaDePagoMensual(mes, PaymentDelayDays)`, `Notes` con piernas, origen (`snapshot` o `live`), día y tasa | `.../CalculatePresidentialBonusHandler.cs:161`, `:188-201`; regla `ReglasDePeriodo.cs:83-84` |
| 12 | Marca `CommissionPeriodRuns` siempre (el mes ya cerró), en el mismo guardado que los pagos | `.../CalculatePresidentialBonusHandler.cs:205-217` |

`SkippedReasons` explica cada omisión: `no members meet LifeTimeRank N`, `not placed in binary tree at the close of yyyy-MM`, `weak leg = 0 (L=…, R=…)`, `calculated amount is zero`, y el aviso del respaldo en vivo.

## 2. Partes que lo componen

| Parte | Proyecto | Archivo |
|---|---|---|
| Comando | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Features/CalculatePresidentialBonus/CalculatePresidentialBonusCommand.cs:12` |
| Manejador | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Features/CalculatePresidentialBonus/CalculatePresidentialBonusHandler.cs` |
| Reglas de periodo (mes cerrado, fecha de pago, códigos) | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Features/Comun/ReglasDePeriodo.cs` |
| Candado de cálculo | Repository | `MLMConquerorGlobalEdition.Repository/Services/Commissions/CandadoDeCalculo.cs` |
| Job mensual | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Jobs/PresidentialBonusJob.cs` |
| Resultado del job (qué es error real) | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Jobs/ResultadoDelJob.cs` |
| Registro del job | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Program.cs:72`, `:240-244` |
| Endpoint manual | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Controllers/CommissionsController.cs:134-144` |
| Foto diaria de puntos (fuente de las piernas) | Repository / CommissionEngine | `DailyPointsSnapshots`, escrita por el Daily Residual (ver [daily-residual.md](daily-residual.md)) |
| Vaciado de piernas (solo en el respaldo) | Repository | `MLMConquerorGlobalEdition.Repository/Services/Teams/LegPointMaintenance.cs:136` |
| Marca de periodo | Domain / Repository | `MLMConquerorGlobalEdition.Domain/Entities/Commission/CommissionPeriodRun.cs:14`, `MLMConquerorGlobalEdition.Repository/Configurations/Commission/CommissionPeriodRunConfiguration.cs:17` |
| Servicio de consulta | Repository | `MLMConquerorGlobalEdition.Repository/Services/Commissions/CommissionsService.cs:493-522` |
| Endpoints miembro | BizCenter | `MLMConquerorGlobalEdition.BizCenter/Controllers/CommissionsController.cs:247-266`, `Features/Commissions/GetPresidentialBonus*` |
| Endpoints admin | AdminAPI | `MLMConquerorGlobalEdition.AdminAPI/Controllers/AdminMemberCommissionsController.cs:143-158` |
| Componente de UI | SharedComponents | `MLMConquerorGlobalEdition.SharedComponents/Components/Commissions/PresidentialBonusReport.razor` |
| Páginas | BizCenterWeb / BizCenterApp / AdminWeb | `MLMConquerorGlobalEdition.BizCenterWeb/Components/Pages/PresidentialBonus.razor` (`/commissions/presidential`, rol Ambassador), `MLMConquerorGlobalEdition.BizCenterApp/Components/Pages/PresidentialBonus.razor`, `MLMConquerorGlobalEdition.AdminWeb/Components/Pages/AdminMemberProfile.razor:345-350` |
| Semilla del tipo 28 | Repository | `MLMConquerorGlobalEdition.Repository/Configurations/CommissionTypeSeedConfiguration.cs:305-316`; corrección del rango: `MLMConquerorGlobalEdition.Repository/Migrations/20261128000755_CorregirRangoDelBoostYDelPresidential.cs:27-32` (6 → 5) |

El CommissionEngine escribe; BizCenter y AdminAPI solo leen por `CommissionsService`. La pantalla del Presidential es un resumen (cantidad y total) más el historial paginado; no tiene navegación por mes ni muestra el progreso del mes en curso.

## 3. API

| Método y ruta | Controlador (línea) | Autorización | Qué hace |
|---|---|---|---|
| `POST api/v1/commissions/calculate/presidential-bonus?periodDate=yyyy-MM-dd` | CommissionEngine `CommissionsController.cs:134-144` | `[Authorize(Roles = CalculoRoles)]` = `SuperAdmin,Admin` (`:48`, `:135`) | Lanza el cálculo del mes de `periodDate` (sin él, el mes que acaba de cerrar). Solo meses cerrados. 400 con el código de error si falla |
| `GET api/v1/commissions/collection/{yyyy-MM}` | CommissionEngine `CommissionsController.cs:69-78` | `[Authorize]` | Pagos de cualquier tipo del periodo (útil para revisar lo generado) |
| `GET api/v1/bizcenter/commissions/presidential-bonus?page&pageSize` | BizCenter `CommissionsController.cs:247-256` | `[Authorize]`, miembro del token | Historial paginado |
| `GET api/v1/bizcenter/commissions/presidential-bonus/summary` | BizCenter `CommissionsController.cs:258-266` | `[Authorize]`, miembro del token | Cantidad y total cobrado |
| `GET api/v1/admin/members/{memberId}/commissions/presidential-bonus/summary` | AdminAPI `AdminMemberCommissionsController.cs:145-148` | `SuperAdmin,Admin` (`:24`) | Igual, para cualquier miembro |
| `GET api/v1/admin/members/{memberId}/commissions/presidential-bonus?page&pageSize` | AdminAPI `AdminMemberCommissionsController.cs:150-157` | `SuperAdmin,Admin` | Igual, para cualquier miembro |

Códigos de error del cálculo: `PERIOD_NOT_CLOSED`, `FUTURE_PERIOD`, `NO_PRESIDENTIAL_TYPES`, `CALCULATION_IN_PROGRESS`, `ALREADY_CALCULATED` (constantes en `ReglasDePeriodo.cs:21-25`).

Las consultas filtran por tipo con `CommissionCategoryId = 4` y `Name` que contenga "Presidential" (`CommissionsService.cs:494-498`, `:508-509`). Si se renombra el tipo y pierde esa palabra, sus pagos desaparecen de la pantalla (prueba `CommissionHandlersTests.PresidentialBonus_WhenTypeNameDoesNotContainPresidential_IsExcluded`).

## 4. Tablas

| Tabla | Lee / escribe | Columnas clave |
|---|---|---|
| `CommissionTypes` | Lee | `Id=28`, `CommissionCategoryId=4`, `IsActive`, `Percentage`, `LifeTimeRank`, `IsPaidOnSignup`, `PaymentDelayDays`, `Name` |
| `DailyPointsSnapshots` | Lee | `SnapshotDate` (último día del mes), `MemberId`, `LeftLegPoints`, `RightLegPoints` |
| `DualLegDeltas` | Lee y aplica (vaciado, solo en el respaldo) | Cola de deltas de pierna |
| `DualTeamTree` | Lee (solo en el respaldo) | `MemberId`, `LeftLegPoints`, `RightLegPoints`, `IsDeleted` |
| `MemberRankHistories` | Lee | `MemberId`, `RankDefinitionId`, `AchievedAt` (corte al cierre), `IsDeleted` |
| `RankDefinitions` | Lee | `SortOrder` (Jade = 5) |
| `CommissionEarnings` | Lee y escribe | `CommissionTypeId=28`, `BeneficiaryMemberId`, `Amount`, `Status`, `PeriodDate` (día 1), `EarnedDate`, `PaymentDate`, `Notes` |
| `CommissionPeriodRuns` | Lee y escribe | `Bonus='Presidential'`, `PeriodStart`, `RecordsCreated`, `TotalAmount`; único (`Bonus`,`PeriodStart`) |
| `ErrorLogs` | Escribe (indirecto) | `CodeSection='CalculatePresidentialBonusCommand'` si hay excepción |

## 5. Procesos recurrentes

| Job | Id Hangfire | Cron (zona America/New_York) | Qué calcula | Registro |
|---|---|---|---|---|
| `PresidentialBonusJob` | `presidential-bonus` | `0 1 1 * *` (día 1, 01:00 NY), cola `commissions` explícita | El mes que cerró: `Now.AddMonths(-1)` con `Now` en hora de Nueva York | `MLMConquerorGlobalEdition.CommissionEngine/Program.cs:240-244`; lógica `Jobs/PresidentialBonusJob.cs:26-45` |

- **Orden con el residual**: el `daily-residual` de las 00:30 NY del día 1 escribe la foto del último día del mes; el Presidential de las 01:00 la lee. Si el residual falla o tarda más de 30 min, el Presidential usa el respaldo en vivo y lo avisa.
- **No hay barrido** para el Presidential. Si el job del día 1 falla, Hangfire lo reintenta (ver abajo); si aun así no se calcula, el mes se recupera con el endpoint manual pasando ese mes (ya cerrado).
- **Idempotencia**: pagos del mes o marca en `CommissionPeriodRuns` (`CalculatePresidentialBonusHandler.cs:87-99`); la marca se escribe siempre, en el mismo guardado que los pagos. El candado impide que job y endpoint corran a la vez.
- **Errores del job**: un error real lanza `CalculoFallidoException` y Hangfire marca el job fallido y lo reintenta (`PresidentialBonusJob.cs:35-40`). No son error `ALREADY_CALCULATED`, `NO_PRESIDENTIAL_TYPES` (bono apagado con `IsActive`, `ResultadoDelJob.cs:29-36`) ni `CALCULATION_IN_PROGRESS` (otra corrida ya lo está calculando).
- **Cola**: el registro lleva `QueueName = "commissions"` además del atributo `[Queue("commissions")]`; el servidor Hangfire del CommissionEngine solo atiende esa cola (`Program.cs:92-96`). El panel de Hangfire usa el filtro de autorización del BizCenter (Admin o SuperAdmin; libre solo en Development) (`Program.cs:205-213`).
- **Transición (commit 65dfd05)**: antes el job del día 1 calculaba el mes que empezaba. El primer día 1 con el código actual etiqueta el mes anterior; si ese mes ya lo había etiquetado la corrida vieja, sale `ALREADY_CALCULATED` ese mes.

### 5.1 Riesgo de huso horario — **CORREGIDO (29-nov-2026, commit 2f367af)**

**Cómo queda ahora:** todo va en hora de Nueva York. El cron se registra con `TimeZone = HoraNuevaYork.Zona` (`Program.cs:244`) a las 01:00 NY del día 1, y el mes se decide con `IDateTimeProvider.Now`, que es `HoraNuevaYork.Ahora` sin depender de la zona del servidor ni del contenedor (`MLMConquerorGlobalEdition.SharedKernel/HoraNuevaYork.cs`). A las 01:00 del día 1 en Nueva York ya es el mes nuevo todo el año (con o sin horario de verano), así que `Now.AddMonths(-1)` es siempre el mes que cerró. Lo que sigue es la historia de lo que pasaba antes y ya no pasa.

Antes, el cron corría en UTC (`TimeZone = TimeZoneInfo.Utc`) a las 04:00 y el mes se decidía con `DateTime.Now`. Los contenedores declaran `TZ: America/New_York` (`deploy/docker/docker-compose.yml:30`). En horario de invierno (UTC−5), las 04:00 UTC del día 1 son las **23:00 del último día del mes anterior** en Nueva York. Entonces `Now.AddMonths(-1)` caía dos meses atrás:

| Corrida (UTC, antes) | Hora local NY | Mes que calculaba | Mes que debía calcular |
|---|---|---|---|
| 1-dic 04:00 | 30-nov 23:00 EST | octubre (ya calculado → `ALREADY_CALCULATED`) | noviembre |
| 1-ene 04:00 | 31-dic 23:00 EST | noviembre | diciembre |
| 1-feb 04:00 | 31-ene 23:00 EST | diciembre | enero |
| 1-mar 04:00 | 28-feb 23:00 EST | enero | febrero |
| 1-abr 04:00 | 1-abr 00:00 EDT | marzo | marzo |

Con eso, noviembre a enero se habrían pagado un mes tarde (con las piernas de un mes después) y febrero no se habría calculado nunca solo. En horario de verano (UTC−4) caía a las 00:00 del día 1 y funcionaba, pero justo en el límite. Era una deducción del código y de la configuración de despliegue; no se vio ocurrir. Lo mismo aplicaba, sin efecto práctico, al Car (05:00 UTC = 00:00 EST, y su barrido lo recupera). Se corrigió registrando los crons en hora de Nueva York y con una hora de margen (01:00 NY).

## 6. Reglas de negocio y parámetros

### 6.1 Dónde vive cada parámetro

| Parámetro | Dónde vive | Valor actual (base LOCAL, SELECT del 29-nov-2026) | Cómo cambiarlo |
|---|---|---|---|
| Encendido | `CommissionTypes.IsActive` (Id 28) | 1 | Admin, `/admin/config/commission-types` (desactivar y reactivar) |
| Porcentaje sobre la pierna débil | `CommissionTypes.Percentage` | 20.00 | Admin (Percentage) |
| Rango de por vida mínimo | `CommissionTypes.LifeTimeRank`, comparado con `RankDefinitions.SortOrder` | 5 (Jade) | Admin (Lifetime Rank, `AdminCommissionTypes.razor:154`) |
| Días hasta el pago | `CommissionTypes.PaymentDelayDays`, contados desde el último día del mes calculado | 15 → el día 15 del mes siguiente | Admin (Payment Delay). Regla: `ReglasDePeriodo.FechaDePagoMensual` (`ReglasDePeriodo.cs:83-84`; 0 = último día del mes; negativo cuenta como 0) |
| Categoría | Constante `LeadershipCategoryId = 4` | 4 | `CalculatePresidentialBonusHandler.cs:36`; consultas: `CommissionsService.cs:20` |
| Monto fijo | `CommissionTypes.Amount` | NULL (no se usa) | — |
| Horario | Cron | día 1 01:00 NY (`HoraNuevaYork.Zona`) | `Program.cs:240-244` |

Escala de rangos (`RankDefinitions.SortOrder`, base local): Lifestyle Consultant 0, Silver 1, Gold 2, Platinum 3, Titanium 4, **Jade 5**, Pearl 6, Emerald 7, Ruby 8, Sapphire 9, Diamond 10, Double Diamond 11, Triple Diamond 12, Blue Diamond 13, Black Diamond 14, Royal 15, Double Royal 16, Triple Royal 17, Blue Royal 18, Black Royal 19.

Columnas que no afectan al Presidential: `PersonalPoints`, `TeamPoints`, `MaxTeamPointsPerBranch` (no hay tope de pierna), `CurrentRank`, `AmountPromo`.

Encender o apagar es solo con `CommissionTypes.IsActive`. Con el tipo inactivo el manejador devuelve `NO_PRESIDENTIAL_TYPES`, que el job trata como resultado esperado (no falla ni reintenta).

### 6.2 Editar el tipo desde el admin — **CORREGIDO (29-nov-2026, commit 063555f)**

Cómo quedó: la pantalla `/admin/config/commission-types` manda en el PUT la fila completa tal como se cargó con lo editado encima (`MLMConquerorGlobalEdition.AdminWeb/Components/Pages/AdminCommissionTypes.razor:224-226`, `:332-352`), permite editar `LifeTimeRank` (`:154`) y reactivar un tipo (`:306-312`), y el API aplica solo los campos que llegan (`MLMConquerorGlobalEdition.AdminAPI/Mappings/AdminMappingExtensions.cs:340-374`). Guardar el tipo 28 ya no le pone `LifeTimeRank = 0` ni borra otros campos.

Antes la pantalla enviaba solo algunos campos y el API copiaba todos los del DTO: guardar el tipo 28 dejaba `LifeTimeRank = 0` y el bono dejaba de pagarse con `NO_PRESIDENTIAL_TYPES`.

### 6.3 Reglas que están en el código

- Rango de por vida = el mayor `SortOrder` del historial no borrado con `AchievedAt` antes del día 1 del mes siguiente (`CalculatePresidentialBonusHandler.cs:101-111`). Una corrida manual de un mes pasado ya no incluye rangos alcanzados después.
- No revisa membresía activa ni estado de la cuenta del beneficiario: basta el rango de por vida al cierre y tener piernas al cierre con pierna débil > 0. (Regla vigente del plan; no es un defecto conocido.)
- Si hubiera más de un tipo que cumpla la selección, cada miembro calificado cobraría por cada tipo (bucle `:147-203`). Hoy solo el 28 cumple.
- Las piernas son las de la foto del último día del mes; solo sin foto se usan las de la hora de la corrida, con aviso.
- Consultas acotadas a los que califican (Jade o más): ni `DualTeamTree` ni `MemberRankHistories` completos en memoria.

## 7. Dónde revisar si hay un error

| Síntoma | Dónde mirar |
|---|---|
| Nadie cobró el mes | Panel de Hangfire (job `presidential-bonus` fallido con `PresidentialBonus failed: [CODE]`). `SELECT Id,IsActive,CommissionCategoryId,Percentage,LifeTimeRank,IsPaidOnSignup FROM CommissionTypes WHERE Id=28` |
| `PERIOD_NOT_CLOSED` o `FUTURE_PERIOD` | Se pidió el mes en curso o uno futuro; solo se calculan meses cerrados en hora de Nueva York |
| `CALCULATION_IN_PROGRESS` | Otra corrida (job o endpoint) tiene el candado `comisiones:Presidential`; reintentar cuando termine |
| `ALREADY_CALCULATED` inesperado | Pagos del tipo 28 con `PeriodDate` de ese mes (aunque estén cancelados) o la marca en `CommissionPeriodRuns`. `SELECT PeriodDate,COUNT(*),SUM(Amount),MIN(CreationDate) FROM CommissionEarnings WHERE CommissionTypeId=28 GROUP BY PeriodDate` y `SELECT * FROM CommissionPeriodRuns WHERE Bonus='Presidential'` |
| Un Jade no cobró | `SkippedReasons` del endpoint manual; `SELECT MemberId,LeftLegPoints,RightLegPoints FROM DailyPointsSnapshots WHERE SnapshotDate='<último día>' AND MemberId=…`; su historial en `MemberRankHistories` (`IsDeleted=0`, `AchievedAt` antes del día 1 siguiente) |
| Montos raros o piernas "de hoy" | `CommissionEarnings.Notes` dice el origen: `snapshot yyyy-MM-dd` o `live yyyy-MM-dd`. `live` significa que no había foto del último día (revisar el `daily-residual` de esa noche, [daily-residual.md](daily-residual.md)) |
| Tarda o se queda esperando | Solo en el respaldo: `LegPointMaintenance.DrainAsync` espera hasta 2 min el candado de piernas |
| Excepción sin detalle | `ErrorLogs` con `CodeSection='CalculatePresidentialBonusCommand'` (`INTERNAL_ERROR`; el job ahora falla y Hangfire lo reintenta) |
| La pantalla no muestra pagos que sí existen | El nombre del tipo ya no contiene "Presidential" o cambió de categoría (`CommissionsService.cs:497`, `:508-509`) |

### 7.1 Riesgos conocidos

- **Endpoint manual con el mes en curso** — **CORREGIDO (29-nov-2026, commit 063555f)**: el mes en curso o futuro se rechaza (`PERIOD_NOT_CLOSED` / `FUTURE_PERIOD`) y sin fecha se calcula el mes que acaba de cerrar.
- **Piernas de la hora de la corrida, no del cierre** — **CORREGIDO (29-nov-2026, commit 063555f)**: se usan las de la foto del último día del mes; respaldo en vivo solo sin foto y avisado.
- **Rango de por vida sin acotar al mes** — **CORREGIDO (29-nov-2026, commit 063555f)**: solo cuenta lo logrado antes del día 1 siguiente.
- **Carga completa en memoria (24 s con el millón)** — **CORREGIDO (29-nov-2026, commit 063555f)**: consultas acotadas a los calificados.
- **Fecha de pago "now + PaymentDelayDays" (día 16 aprox.)** — **CORREGIDO (29-nov-2026, commit 063555f)**: `PaymentDelayDays` después del último día del mes (día 15 del siguiente).
- **El job no fallaba en Hangfire ante un error real** — **CORREGIDO (29-nov-2026, commit 063555f)**: lanza `CalculoFallidoException` y Hangfire reintenta; cola `commissions` explícita.
- **Guardar desde el admin apagaba el bono (`LifeTimeRank = 0`)** — **CORREGIDO (29-nov-2026, commit 063555f)**: ver 6.2.
- **Huso horario del cron** — **CORREGIDO (29-nov-2026, commit 2f367af)**: ver 5.1.
- **Sin barrido** — abierto por diseño: si el job del día 1 se agota en reintentos, el mes se recupera solo con el endpoint manual. Pasado el plazo de 45 días de la foto, ese recálculo usaría las piernas en vivo (avisado).
- **Filtro de pantalla por nombre** — abierto: renombrar el tipo sin la palabra "Presidential" lo esconde de las pantallas (`CommissionsService.cs:497`, `:508-509`); no se cambió.

## 8. Dónde modificar

| Quiero cambiar | Archivo / tabla | Pruebas a correr |
|---|---|---|
| Porcentaje | `CommissionTypes.Percentage` (Id 28), desde el admin | — (verificar con el endpoint manual en local) |
| Rango mínimo | `CommissionTypes.LifeTimeRank` desde el admin; semilla en `CommissionTypeSeedConfiguration.cs:313` | `CalculatePresidentialBonusHandlerTests` |
| Días hasta el pago o la regla de la fecha | `CommissionTypes.PaymentDelayDays`; regla en `ReglasDePeriodo.cs:83-84` (compartida con el Car) | `CalculatePresidentialBonusHandlerTests.La_fecha_de_pago_*`, `CalculateCarBonusHandlerTests.La_fecha_de_pago_*` |
| Fuente de las piernas (foto, respaldo, tope) | `CalculatePresidentialBonusHandler.cs:116-144` | `CalculatePresidentialBonusHandlerTests` (`Usa_las_piernas_de_la_foto…`, `Sin_foto_del_ultimo_dia…`), `PeriodoCalculadoTests` |
| Corte del rango de por vida o exigir membresía activa | `CalculatePresidentialBonusHandler.cs:101-111`, `:229-236` | `CalculatePresidentialBonusHandlerTests.El_rango_de_por_vida_cuenta_solo_lo_logrado_antes_del_cierre_del_mes` |
| Qué meses se pueden calcular | `ReglasDePeriodo.ValidarMesCerrado` (`ReglasDePeriodo.cs:66-76`, compartida con el Car) | `CalculatePresidentialBonusHandlerTests.Solo_se_calculan_meses_cerrados` |
| Qué tipos son Presidential | Selección en `CalculatePresidentialBonusHandler.cs:69-74` y filtros de pantalla `CommissionsService.cs:494-509` | `CalculatePresidentialBonusHandlerTests`, `CommissionHandlersTests` (BizCenter) |
| Mes que calcula el job u horario | `Jobs/PresidentialBonusJob.cs:31`, `Program.cs:240-244` | `PeriodoCalculadoTests.El_job_del_Presidential_del_dia_1_calcula_el_mes_que_termino`, `RegistroDeLosJobsTests` |
| Qué resultados hacen fallar el job | `Jobs/ResultadoDelJob.cs:29-36`, `Jobs/PresidentialBonusJob.cs:35-40` | `JobsQueFallanTests.Presidential_lanza_solo_con_un_error_real` |
| Quién puede lanzar el cálculo | `CommissionsController.cs:48` | `RolesDeCalculoTests` |

## 9. Pruebas y verificación

| Proyecto | Clase | Qué cubre |
|---|---|---|
| `MLMConquerorGlobalEdition.CommissionEngine.Tests` | `Features/CalculatePresidentialBonusHandlerTests.cs` | Sin tipos → falla; mes ya calculado → falla; nadie califica; paga pierna débil × porcentaje; piernas de la foto del último día y no las de hoy (`:183`); sin foto usa las de ahora y lo avisa (`:207`); rango solo antes del cierre (`:225`); fecha de pago (`:253`, `:271`); solo meses cerrados (`:281`); sin fecha calcula el mes que cerró (`:295`) |
| idem | `Features/PeriodoCalculadoTests.cs:163`, `:188` | Mes pasado sin pagos queda marcado; el job del día 1 calcula el mes que terminó |
| idem | `Jobs/JobsQueFallanTests.cs:96` | El job lanza solo con un error real (no con `ALREADY_CALCULATED`, `NO_PRESIDENTIAL_TYPES` ni `CALCULATION_IN_PROGRESS`) |
| idem | `Jobs/RegistroDeLosJobsTests.cs` | Cola `commissions` explícita en cada recurrente; filtro de autorización del panel |
| idem | `Features/SqlServerCandadoDeCalculoTests.cs` | `[SqlServerFact]`: una segunda corrida del mismo bono no entra hasta que termina la primera |
| idem | `RolesDeCalculoTests.cs` | El endpoint de cálculo incluye SuperAdmin y Admin |
| `MLMConquerorGlobalEdition.BizCenter.Tests` | `CommissionHandlersTests.cs:217-247` | Historial del miembro, exclusión por nombre, página vacía |

```
dotnet test MLMConquerorGlobalEdition.CommissionEngine.Tests --filter "FullyQualifiedName~CalculatePresidentialBonusHandlerTests|FullyQualifiedName~PeriodoCalculadoTests|FullyQualifiedName~JobsQueFallanTests|FullyQualifiedName~RegistroDeLosJobsTests|FullyQualifiedName~RolesDeCalculoTests"
dotnet test MLMConquerorGlobalEdition.BizCenter.Tests --filter "FullyQualifiedName~CommissionHandlersTests"
```

Salvo la de SQL Server, usan base en memoria (sin candado real). El caso de huso horario de la sección 5.1 lo cubre `MLMConquerorGlobalEdition.Domain.Tests/HoraNuevaYorkTests.cs` (`El_cambio_de_mes_en_UTC_no_es_el_de_Nueva_York`), junto con las pruebas de entrada y salida del horario de verano:

```
dotnet test MLMConquerorGlobalEdition.Domain.Tests --filter "FullyQualifiedName~HoraNuevaYorkTests"
```

### 9.1 Emulador

`MLMConquerorGlobalEdition.EmulacionRecompra` (herramienta interna) corre el manejador real dentro de una transacción que se deshace; `--guardar` confirma y solo se permite en la base local (`MLMConquerorGlobalEdition.EmulacionRecompra/Program.cs:43`, `:54-58`). Desde el commit 063555f mide con relojes de cierre de periodo (la regla de mes cerrado rechazaría el mes en curso).

| Opción | Qué hace con el Presidential | Línea |
|---|---|---|
| `--medir` | Corre el Presidential del mes actual con un reloj puesto a la 01:00 del día 1 siguiente (`relojCierreMes`) y mide tiempo y viajes | `Program.cs:272`, `:299-300` |
| `--medir-barridos` | Corre el mes anterior dos veces; la segunda debe salir por la marca | `Program.cs:398-399` |
| `--escala` | Lee la base de escala (solo con la transacción que se deshace) | `Program.cs:42` |

Mediciones registradas con el millón antes de acotar las consultas: 24 s el cálculo (`--medir`); 28 s la primera corrida del barrido y 0 s la segunda (commit 059c732). No hay medición registrada con las consultas acotadas del commit 063555f.
