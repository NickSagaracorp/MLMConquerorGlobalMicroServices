# Presidential Bonus

Alcance: cálculo mensual del Presidential Bonus en el CommissionEngine (comando, job mensual y endpoint manual), sus parámetros en `CommissionTypes` y las pantallas de consulta del BizCenter y del admin. Lo común a todas las comisiones (CommissionTypes, ciclo de vida de `CommissionEarnings`, pagos y payout) está en [comisiones-general.md](comisiones-general.md).

Última revisión: 29-nov-2026 (horarios en hora de Nueva York)

---

## 1. Qué es y cómo funciona

El Presidential Bonus es el bono de liderazgo por porcentaje: cada mes paga a quien tiene **rango de por vida Jade o superior** el **20 % de los puntos de su pierna débil** del Dual Team (la menor entre izquierda y derecha). La descripción sembrada lo resume como "20 % of your Dual Team second-leg volume monthly. Unlocked at Jade rank (Lifetime Rank)" (`MLMConquerorGlobalEdition.Repository/Configurations/CommissionTypeSeedConfiguration.cs:309`).

Fórmula por miembro: `monto = round(min(LeftLegPoints, RightLegPoints) × Percentage / 100, 2)`.

Los puntos de pierna son los que tiene `DualTeamTree` **en el momento de correr** (no una foto al cierre del mes). Son los puntos de las membresías activas de cada pierna, que se suman y restan al entrar y salir de Active y se aplican de forma diferida desde la cola `DualLegDeltas` (`MLMConquerorGlobalEdition.Repository/Services/Teams/LegPointMaintenance.cs:26-34`).

### 1.1 Flujo paso a paso

```mermaid
flowchart TD
    A[PresidentialBonusJob día 1, 01:00 NY<br/>o POST calculate/presidential-bonus] --> B[Vacía la cola de piernas<br/>LegPointMaintenance.DrainAsync, espera hasta 2 min]
    B --> C{Tipos Presidential activos?<br/>cat 4, Percentage>0, LifeTimeRank>0, no alta}
    C -- no --> X1[Failure NO_PRESIDENTIAL_TYPES]
    C -- sí --> D{¿Ya calculado el mes?<br/>CommissionEarnings de esos tipos<br/>o CommissionPeriodRuns Presidential}
    D -- sí --> X2[Failure ALREADY_CALCULATED]
    D -- no --> E[Carga DualTeamTree completo<br/>y MemberRankHistories completo]
    E --> F[Rango de por vida = máx SortOrder del historial]
    F --> G[Por tipo y miembro con rango >= LifeTimeRank:<br/>¿está en el binario? ¿pierna débil > 0?]
    G --> H[CommissionEarning Pending<br/>PaymentDate = now + PaymentDelayDays]
    H --> I[Un solo SaveChanges:<br/>pagos + marca si el mes ya terminó]
```

| Paso | Qué hace | Dónde |
|---|---|---|
| 1 | Aplica los deltas pendientes de piernas antes de leer (espera el candado hasta 120 s) | `MLMConquerorGlobalEdition.CommissionEngine/Features/CalculatePresidentialBonus/CalculatePresidentialBonusHandler.cs:37` |
| 2 | Periodo = día 1 del mes de `PeriodDate`; sin él, el mes en curso | `.../CalculatePresidentialBonusHandler.cs:39-42` |
| 3 | Selección de tipos: `IsActive`, categoría 4, `Percentage > 0`, `LifeTimeRank > 0`, `!IsPaidOnSignup` (así quedan fuera Boost, Car y antigüedad) | `.../CalculatePresidentialBonusHandler.cs:48-57` |
| 4 | Idempotencia: pagos de esos tipos con `PeriodDate` en el mes, o fila `CommissionPeriodRuns` (`Bonus='Presidential'`, `PeriodStart`) | `.../CalculatePresidentialBonusHandler.cs:59-72` |
| 5 | Carga todo `DualTeamTree` (sin borrados por filtro global) y toma un nodo por miembro | `.../CalculatePresidentialBonusHandler.cs:75-84` |
| 6 | Carga todo `MemberRankHistories` no borrado y calcula el rango de por vida como el `RankDefinition.SortOrder` máximo | `.../CalculatePresidentialBonusHandler.cs:87-97` |
| 7 | Por cada tipo, miembros con rango >= `LifeTimeRank`; omite a quien no está en el binario o tiene pierna débil 0 | `.../CalculatePresidentialBonusHandler.cs:102-129` |
| 8 | Monto = pierna débil × `Percentage` / 100, redondeado a 2; omite si da 0 | `.../CalculatePresidentialBonusHandler.cs:132-138` |
| 9 | Crea `CommissionEarning` `Pending`, `PeriodDate` = día 1, `PaymentDate = now + PaymentDelayDays`, `Notes` con piernas y tasa | `.../CalculatePresidentialBonusHandler.cs:140-153` |
| 10 | Marca `CommissionPeriodRuns` solo si el mes ya terminó, en el mismo guardado que los pagos | `.../CalculatePresidentialBonusHandler.cs:158-170` |

`SkippedReasons` explica cada omisión: `no members meet LifeTimeRank N`, `not placed in binary tree`, `weak leg = 0 (L=…, R=…)`, `calculated amount is zero`.

## 2. Partes que lo componen

| Parte | Proyecto | Archivo |
|---|---|---|
| Comando | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Features/CalculatePresidentialBonus/CalculatePresidentialBonusCommand.cs:11` |
| Manejador | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Features/CalculatePresidentialBonus/CalculatePresidentialBonusHandler.cs` |
| Job mensual | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Jobs/PresidentialBonusJob.cs` |
| Registro del job | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Program.cs:70`, `:227-231` |
| Endpoint manual | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Controllers/CommissionsController.cs:133-143` |
| Vaciado de piernas | Repository | `MLMConquerorGlobalEdition.Repository/Services/Teams/LegPointMaintenance.cs:136` |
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
| `POST api/v1/commissions/calculate/presidential-bonus?periodDate=yyyy-MM-dd` | CommissionEngine `CommissionsController.cs:133-143` | `[Authorize(Roles = "SuperAdmin,Admin")]` (`:48`, `:134`) | Lanza el cálculo del mes de `periodDate` (sin él, el mes en curso; ver riesgos). 400 con el código de error si falla |
| `GET api/v1/commissions/collection/{yyyy-MM}` | CommissionEngine `CommissionsController.cs:69-78` | `[Authorize]` | Pagos de cualquier tipo del periodo (útil para revisar lo generado) |
| `GET api/v1/bizcenter/commissions/presidential-bonus?page&pageSize` | BizCenter `CommissionsController.cs:247-256` | `[Authorize]`, miembro del token | Historial paginado |
| `GET api/v1/bizcenter/commissions/presidential-bonus/summary` | BizCenter `CommissionsController.cs:258-266` | `[Authorize]`, miembro del token | Cantidad y total cobrado |
| `GET api/v1/admin/members/{memberId}/commissions/presidential-bonus/summary` | AdminAPI `AdminMemberCommissionsController.cs:145-148` | `SuperAdmin,Admin` (`:24`) | Igual, para cualquier miembro |
| `GET api/v1/admin/members/{memberId}/commissions/presidential-bonus?page&pageSize` | AdminAPI `AdminMemberCommissionsController.cs:150-157` | `SuperAdmin,Admin` | Igual, para cualquier miembro |

Las consultas filtran por tipo con `CommissionCategoryId = 4` y `Name` que contenga "Presidential" (`CommissionsService.cs:494-498`, `:508-509`). Si se renombra el tipo y pierde esa palabra, sus pagos desaparecen de la pantalla (prueba `CommissionHandlersTests.PresidentialBonus_WhenTypeNameDoesNotContainPresidential_IsExcluded`).

## 4. Tablas

| Tabla | Lee / escribe | Columnas clave |
|---|---|---|
| `CommissionTypes` | Lee | `Id=28`, `CommissionCategoryId=4`, `IsActive`, `Percentage`, `LifeTimeRank`, `IsPaidOnSignup`, `PaymentDelayDays`, `Name` |
| `DualLegDeltas` | Lee y aplica (vaciado) | Cola de deltas de pierna |
| `DualTeamTree` | Lee (y actualiza vía vaciado) | `MemberId`, `LeftLegPoints`, `RightLegPoints`, `IsDeleted` |
| `MemberRankHistories` | Lee | `MemberId`, `RankDefinitionId`, `IsDeleted` (`AchievedAt` existe pero no se usa) |
| `RankDefinitions` | Lee | `SortOrder` (Jade = 5) |
| `CommissionEarnings` | Lee y escribe | `CommissionTypeId=28`, `BeneficiaryMemberId`, `Amount`, `Status`, `PeriodDate` (día 1), `EarnedDate`, `PaymentDate`, `Notes` |
| `CommissionPeriodRuns` | Lee y escribe | `Bonus='Presidential'`, `PeriodStart`, `RecordsCreated`, `TotalAmount`; único (`Bonus`,`PeriodStart`) |
| `ErrorLogs` | Escribe (indirecto) | `CodeSection='CalculatePresidentialBonusCommand'` si hay excepción |

## 5. Procesos recurrentes

| Job | Id Hangfire | Cron (zona America/New_York) | Qué calcula | Registro |
|---|---|---|---|---|
| `PresidentialBonusJob` | `presidential-bonus` | `0 1 1 * *` (día 1, 01:00 NY) | El mes que cerró: `Now.AddMonths(-1)` con `Now` en hora de Nueva York | `MLMConquerorGlobalEdition.CommissionEngine/Program.cs:227-231`; lógica `Jobs/PresidentialBonusJob.cs:26-39` |

- **No hay barrido** para el Presidential. Si el job del día 1 falla o calcula otro mes, ese mes solo se recupera con el endpoint manual.
- **Idempotencia**: igual que el Car; pagos del mes o marca en `CommissionPeriodRuns` (`CalculatePresidentialBonusHandler.cs:59-72`). La marca solo se escribe con el mes terminado.
- **Transición (commit 65dfd05)**: antes el job del día 1 calculaba el mes que empezaba. El primer día 1 con el código actual etiqueta el mes anterior; si ese mes ya lo había etiquetado la corrida vieja, sale `ALREADY_CALCULATED` ese mes.
- El job no relanza excepciones: `ErrorHandlingBehavior` las convierte en `INTERNAL_ERROR`, el job escribe `PresidentialBonus failed` en el log y Hangfire lo da por exitoso, sin reintento.

### 5.1 Riesgo de huso horario (CORREGIDO)

**Cómo queda ahora:** todo va en hora de Nueva York. El cron se registra con `TimeZone = HoraNuevaYork.Zona` (`Program.cs:231`) a las 01:00 NY del día 1, y el mes se decide con `IDateTimeProvider.Now`, que es `HoraNuevaYork.Ahora` sin depender de la zona del servidor ni del contenedor (`MLMConquerorGlobalEdition.SharedKernel/HoraNuevaYork.cs`). A las 01:00 del día 1 en Nueva York ya es el mes nuevo todo el año (con o sin horario de verano), así que `Now.AddMonths(-1)` es siempre el mes que cerró. Lo que sigue es la historia de lo que pasaba antes y ya no pasa.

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
| Encendido | `CommissionTypes.IsActive` (Id 28) | 1 | Ver 6.2 (cuidado con la pantalla del admin) |
| Porcentaje sobre la pierna débil | `CommissionTypes.Percentage` | 20.00 | Admin (Percentage) |
| Rango de por vida mínimo | `CommissionTypes.LifeTimeRank`, comparado con `RankDefinitions.SortOrder` | 5 (Jade) | Solo SQL o migración; la pantalla del admin no lo edita (ver 6.2) |
| Días hasta el pago | `CommissionTypes.PaymentDelayDays` (se suma a la hora de la corrida) | 15 → con el job del día 1 queda el 16 aprox. La descripción dice "Paid on the 15th" | Admin (Payment Delay) |
| Categoría | Constante `LeadershipCategoryId = 4` | 4 | `CalculatePresidentialBonusHandler.cs:17`; consultas: `CommissionsService.cs:19` |
| Monto fijo | `CommissionTypes.Amount` | NULL (no se usa) | — |
| Horario | Cron | día 1 01:00 NY (`HoraNuevaYork.Zona`) | `Program.cs:227-231` |

Escala de rangos (`RankDefinitions.SortOrder`, base local): Lifestyle Consultant 0, Silver 1, Gold 2, Platinum 3, Titanium 4, **Jade 5**, Pearl 6, Emerald 7, Ruby 8, Sapphire 9, Diamond 10, Double Diamond 11, Triple Diamond 12, Blue Diamond 13, Black Diamond 14, Royal 15, Double Royal 16, Triple Royal 17, Blue Royal 18, Black Royal 19.

Columnas que no afectan al Presidential: `PersonalPoints`, `TeamPoints`, `MaxTeamPointsPerBranch` (no hay tope de pierna), `CurrentRank`, `AmountPromo`.

Encender o apagar es solo con `CommissionTypes.IsActive`. Con el tipo inactivo el manejador devuelve `NO_PRESIDENTIAL_TYPES` y el job lo registra como error.

### 6.2 Riesgo al editar el tipo desde el admin

La pantalla `/admin/config/commission-types` envía en el PUT solo algunos campos (`MLMConquerorGlobalEdition.AdminWeb/Components/Pages/AdminCommissionTypes.razor:266-274`) y el API copia **todos** los campos del DTO a la entidad (`MLMConquerorGlobalEdition.AdminAPI/Mappings/AdminMappingExtensions.cs:336-368`). Los que la pantalla no manda llegan con su valor por defecto. Para el Presidential eso significa:

- Guardar el tipo 28 desde esa pantalla deja `LifeTimeRank = 0`. Como la selección exige `LifeTimeRank > 0` (`CalculatePresidentialBonusHandler.cs:51`), el bono **deja de pagarse** y el cálculo sale con `NO_PRESIDENTIAL_TYPES`.
- También se ponen en 0 `CurrentRank`, `ResidualOverCommissionType`, `ResidualPercentage`, `MaxTeamPointsPerBranch`, etc.

Hasta que se corrija la pantalla, los cambios al tipo 28 conviene hacerlos con `UPDATE` en SQL (o migración) y revisar después con `SELECT Id,IsActive,Percentage,LifeTimeRank,PaymentDelayDays FROM CommissionTypes WHERE Id=28`.

### 6.3 Reglas que están en el código

- Rango de por vida = el mayor `SortOrder` en todo el historial no borrado, **sin acotar al mes calculado** (`CalculatePresidentialBonusHandler.cs:87-97`). Una corrida manual de un mes pasado incluye rangos alcanzados después (el Boost sí acota por fecha).
- No revisa membresía activa ni estado de la cuenta del beneficiario: basta el rango de por vida y estar en el binario con pierna débil > 0.
- Si hubiera más de un tipo que cumpla la selección, cada miembro calificado cobraría por cada tipo (bucle `:102-155`). Hoy solo el 28 cumple.
- Las piernas son las de la hora de la corrida, no las del último día del mes. Existe `DailyPointsSnapshots` (foto diaria con `LeftLegPoints`/`RightLegPoints`, 45 días) que podría dar las del cierre, pero el Presidential no la usa.
- Carga completa de `DualTeamTree` y `MemberRankHistories` en memoria: con el millón de escala tarda unos 24 s (registro del 28-nov).

## 7. Dónde revisar si hay un error

| Síntoma | Dónde mirar |
|---|---|
| Nadie cobró el mes | Log: `PresidentialBonus failed: …`. `SELECT Id,IsActive,CommissionCategoryId,Percentage,LifeTimeRank,IsPaidOnSignup FROM CommissionTypes WHERE Id=28`. `LifeTimeRank = 0` suele venir de una edición desde el admin (6.2) |
| Se pagó el mes equivocado, o falta un mes de invierno | Sección 5.1. `SELECT PeriodDate,COUNT(*),SUM(Amount),MIN(CreationDate) FROM CommissionEarnings WHERE CommissionTypeId=28 GROUP BY PeriodDate` y `SELECT * FROM CommissionPeriodRuns WHERE Bonus='Presidential'` |
| `ALREADY_CALCULATED` inesperado | Pagos del tipo 28 con `PeriodDate` de ese mes (aunque estén cancelados) o la marca en `CommissionPeriodRuns` |
| Un Jade no cobró | `SkippedReasons` del endpoint manual; `SELECT MemberId,LeftLegPoints,RightLegPoints FROM DualTeamTree WHERE MemberId=…`; su historial en `MemberRankHistories` (con `IsDeleted=0`) |
| Montos raros | El monto es 20 % de los puntos actuales de la pierna menor; el detalle queda en `CommissionEarnings.Notes` (`weak leg: N pts (L=…, R=…)`) |
| Tarda o se queda esperando | `LegPointMaintenance.DrainAsync` espera hasta 2 min el candado de piernas; con mucha cola pendiente aplica todo antes de calcular |
| El job "terminó" sin pagos ni error claro | `ErrorLogs` con `CodeSection='CalculatePresidentialBonusCommand'` |
| La pantalla no muestra pagos que sí existen | El nombre del tipo ya no contiene "Presidential" o cambió de categoría (`CommissionsService.cs:497`, `:508-509`) |

Riesgo adicional: el endpoint manual sin `periodDate` (o con el mes en curso) calcula el mes en curso con las piernas de hoy, no marca, y esos pagos hacen que el mes ya no se recalcule al terminar. Pasar siempre un mes cerrado.

## 8. Dónde modificar

| Quiero cambiar | Archivo / tabla | Pruebas a correr |
|---|---|---|
| Porcentaje | `CommissionTypes.Percentage` (Id 28) | — (verificar con el endpoint manual en local) |
| Rango mínimo | `CommissionTypes.LifeTimeRank` por SQL o migración; semilla en `CommissionTypeSeedConfiguration.cs:313` | `CalculatePresidentialBonusHandlerTests` |
| Días hasta el pago | `CommissionTypes.PaymentDelayDays` | — |
| Base del cálculo (pierna débil, foto al cierre, tope) | `CalculatePresidentialBonusHandler.cs:75-84`, `:123-132` | `CalculatePresidentialBonusHandlerTests`, `PeriodoCalculadoTests` |
| Acotar el rango al cierre del mes o exigir membresía activa | `CalculatePresidentialBonusHandler.cs:87-97` | Las mismas; añadir casos |
| Qué tipos son Presidential | Selección en `CalculatePresidentialBonusHandler.cs:48-52` y filtros de pantalla `CommissionsService.cs:494-509` | `CalculatePresidentialBonusHandlerTests`, `CommissionHandlersTests` (BizCenter) |
| Mes que calcula el job u horario | `Jobs/PresidentialBonusJob.cs:31`, `Program.cs:227-231` | `PeriodoCalculadoTests.El_job_del_Presidential_del_dia_1_calcula_el_mes_que_termino` |
| Quién puede lanzar el cálculo | `CommissionsController.cs:48` | `RolesDeCalculoTests` |

## 9. Pruebas y verificación

| Proyecto | Clase | Qué cubre |
|---|---|---|
| `MLMConquerorGlobalEdition.CommissionEngine.Tests` | `Features/CalculatePresidentialBonusHandlerTests.cs` | Sin tipos → falla; mes ya calculado → falla; nadie califica → éxito con omisiones; paga pierna débil × porcentaje |
| idem | `Features/PeriodoCalculadoTests.cs:143`, `:168` | Mes pasado sin pagos queda marcado y el en curso no; el job del día 1 calcula el mes que terminó |
| idem | `RolesDeCalculoTests.cs` | El endpoint de cálculo incluye SuperAdmin y Admin |
| `MLMConquerorGlobalEdition.BizCenter.Tests` | `CommissionHandlersTests.cs:217-247` | Historial del miembro, exclusión por nombre, página vacía |

```
dotnet test MLMConquerorGlobalEdition.CommissionEngine.Tests --filter "FullyQualifiedName~CalculatePresidentialBonusHandlerTests|FullyQualifiedName~PeriodoCalculadoTests|FullyQualifiedName~RolesDeCalculoTests"
dotnet test MLMConquerorGlobalEdition.BizCenter.Tests --filter "FullyQualifiedName~CommissionHandlersTests"
```

Todas usan base en memoria. Los relojes de prueba fijan `Now` directamente en el día 1. El caso de huso horario de la sección 5.1 lo cubre `MLMConquerorGlobalEdition.Domain.Tests/HoraNuevaYorkTests.cs` (`El_cambio_de_mes_en_UTC_no_es_el_de_Nueva_York`: el día 1 a las 04:00 UTC en invierno todavía es el último día del mes en Nueva York), junto con las pruebas de entrada y salida del horario de verano:

```
dotnet test MLMConquerorGlobalEdition.Domain.Tests --filter "FullyQualifiedName~HoraNuevaYorkTests"
```

### 9.1 Emulador

`MLMConquerorGlobalEdition.EmulacionRecompra` (herramienta interna) corre el manejador real dentro de una transacción que se deshace; `--guardar` confirma y solo se permite en la base local (`MLMConquerorGlobalEdition.EmulacionRecompra/Program.cs:43`, `:54-58`).

| Opción | Qué hace con el Presidential | Línea |
|---|---|---|
| `--medir` | Corre el Presidential del mes siguiente (no marcado) y mide tiempo y viajes | `Program.cs:295-296` |
| `--medir-barridos` | Corre el mes anterior dos veces; la segunda debe salir por la marca | `Program.cs:394-395` |
| `--escala` | Lee la base de escala (solo con la transacción que se deshace) | `Program.cs:42` |

Mediciones registradas con el millón: 24 s el cálculo (`--medir`); 28 s la primera corrida del barrido y 0 s la segunda (commit 059c732).
