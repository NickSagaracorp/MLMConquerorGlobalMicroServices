# Matching Bonus

Alcance: cálculo diario del Matching Bonus en el CommissionEngine (comando, quién lo dispara, cómo se enciende) y su estado actual. Lo común a todas las comisiones (CommissionTypes, ciclo de vida de `CommissionEarnings`, `CommissionPeriodRuns`, pagos y payout) está en [comisiones-general.md](comisiones-general.md).

Última revisión: 29-nov-2026 (código en `master`, HEAD 65d9ae4: horarios en hora de Nueva York de 2f367af; reglas de periodo, candado, marca del día, base por rango del DTR y pantalla de tipos de 063555f; registro del job nocturno con `IDailyResidualJob` de 34d64ee)

---

## 0. Estado actual en una línea

**Está conectado pero apagado.** El job nocturno del residual lo llama todas las noches y existe un endpoint manual, pero en la base LOCAL no hay ningún `CommissionType` que lo active (`SELECT COUNT(*) FROM CommissionTypes WHERE ResidualOverCommissionType > 0` devuelve 0), así que termina con éxito sin pagar nada. El commit 65b50bc lo dejó así a propósito: se enciende y se apaga como las demás comisiones, solo con un tipo activo en `CommissionTypes`; no hay llave en appsettings. Según el registro de decisiones del 28-nov, el Matching no forma parte del plan de compensación vigente.

No hay pantalla propia del Matching en el BizCenter ni en el admin; el tipo sí se puede crear y editar completo desde la pantalla de tipos de comisión del admin (§6.3).

## 1. Qué es y cómo funciona

Cuando está encendido, el Matching paga al **patrocinador directo** (`MemberProfiles.SponsorMemberId`, un solo nivel) un porcentaje de lo que ganaron sus inscritos en un día en una comisión base.

Un tipo de comisión es "de Matching" si cumple `IsActive = 1`, `ResidualBased = 1` y `ResidualOverCommissionType > 0` (`MLMConquerorGlobalEdition.CommissionEngine/Features/CalculateMatchingBonus/CalculateMatchingBonusHandler.cs:52-56`). En ese tipo:

- `ResidualOverCommissionType` = Id del tipo base sobre el que se calcula.
- `ResidualPercentage` = porcentaje que se paga.
- `PaymentDelayDays` = días desde la corrida hasta la fecha de pago.

Por esa misma columna, un tipo de Matching **nunca** cuenta como tipo del Daily Residual: los DTR son los `ResidualBased` con `ResidualOverCommissionType = 0` (`MLMConquerorGlobalEdition.Repository/Services/Commissions/TiposDelResidual.cs:21-22`). Ver [daily-residual.md](daily-residual.md).

Fórmula por patrocinador: `monto = round(suma de lo ganado por sus inscritos directos ese día en la base × ResidualPercentage / 100, 2)`.

### 1.1 Flujo paso a paso

```mermaid
flowchart TD
    A[DailyResidualJob 00:30 NY<br/>después del residual, día = ayer] --> C
    B[POST calculate/matching-bonus] --> C
    C[CalculateMatchingBonusCommand día<br/>sin día: ayer NY] --> V{¿Día cerrado?<br/>antes de hoy}
    V -- no --> X0[FUTURE_PERIOD / PERIOD_NOT_CLOSED]
    V -- sí --> D{¿Tipos de Matching activos?}
    D -- no --> X1[Éxito, 0 registros<br/>'Matching Bonus apagado', sin marca]
    D -- sí --> K{¿Candado libre?}
    K -- no --> X3[CALCULATION_IN_PROGRESS]
    K -- sí --> E{¿Marca Matching del día<br/>o pagos de Matching con PeriodDate ese día?}
    E -- sí --> X2[ALREADY_CALCULATED]
    E -- no --> R{¿Alguna base es DTR y el residual<br/>de ese día no está calculado?}
    R -- sí --> X4[RESIDUAL_NOT_CALCULATED]
    R -- no --> F{¿La base es un DTR?}
    F -- sí --> G[Suma DailyResidualEarnings del día<br/>pagados por el rango del DTR<br/>agrupada por SponsorMemberId]
    F -- no --> H[Suma CommissionEarnings del tipo base<br/>con PeriodDate ese día, por SponsorMemberId]
    G --> I[CommissionEarning Pending por patrocinador]
    H --> I
    I --> J[Un SaveChanges: pagos + marca Matching<br/>en CommissionPeriodRuns, aunque no haya pagos]
```

| Paso | Qué hace | Dónde |
|---|---|---|
| 1 | Día = fecha de `PeriodDate` (el job nocturno manda el día que cerró, ayer en Nueva York); sin él, también el día que acaba de cerrar (`ReglasDePeriodo.DiaCerrado`) | `.../CalculateMatchingBonusHandler.cs:42-45` |
| 2 | Solo días cerrados: futuro `FUTURE_PERIOD`, hoy `PERIOD_NOT_CLOSED`. Cualquier día anterior a hoy vale, porque el Matching lee pagos ya guardados | `.../CalculateMatchingBonusHandler.cs:47-49`, `MLMConquerorGlobalEdition.CommissionEngine/Features/Comun/ReglasDePeriodo.cs:54-63` |
| 3 | Lee los tipos de Matching activos, ordenados por Id | `.../CalculateMatchingBonusHandler.cs:51-56` |
| 4 | Sin tipos activos: éxito con `SkippedReasons = ["Matching Bonus apagado: …"]`, no es error y no deja marca | `.../CalculateMatchingBonusHandler.cs:58-65` |
| 5 | Candado de sesión `sp_getapplock` `comisiones:Matching` sin espera; si otra corrida lo tiene, `CALCULATION_IN_PROGRESS` | `.../CalculateMatchingBonusHandler.cs:67-71`, `MLMConquerorGlobalEdition.Repository/Services/Commissions/CandadoDeCalculo.cs:32-53` |
| 6 | Idempotencia: marca `Matching` en `CommissionPeriodRuns` con `PeriodStart` = día, o algún `CommissionEarning` de esos tipos con `PeriodDate` en el día: `ALREADY_CALCULATED` | `.../CalculateMatchingBonusHandler.cs:73-84` |
| 7 | Decide qué bases son DTR (`TiposDelResidual.Dtr`) y guarda el `CurrentRank` de cada una | `.../CalculateMatchingBonusHandler.cs:86-92` |
| 8 | Si alguna base es un DTR y el residual de ese día no está calculado (ni marca `DailyResidual` ni pagos con `EarnedDate` ese día): `RESIDUAL_NOT_CALCULATED`, sin marca | `.../CalculateMatchingBonusHandler.cs:94-99`, `:195-199` |
| 9a | Base DTR: suma `DailyResidualEarnings` con `EarnedDate` en el día, `Status != Cancelled` y, si el DTR tiene rango (`CurrentRank > 0`), solo las filas cuyo `CurrentRankId` es un rango con ese `SortOrder`; unida a `MemberProfiles` y agrupada por `SponsorMemberId` en una consulta | `.../CalculateMatchingBonusHandler.cs:108-127` |
| 9b | Otra base: igual sobre `CommissionEarnings` del tipo base con `PeriodDate` en el día | `.../CalculateMatchingBonusHandler.cs:128-139` |
| 10 | Por patrocinador con monto > 0, crea `CommissionEarning` `Pending`, `PeriodDate` = día, `EarnedDate = now`, `PaymentDate = now + PaymentDelayDays`, `Notes = "Matching X% on $Y downline earnings"` | `.../CalculateMatchingBonusHandler.cs:148-167` |
| 11 | Pagos y marca `Matching` en un solo `SaveChanges`; la marca se escribe aunque nadie cobre | `.../CalculateMatchingBonusHandler.cs:170-183` |

## 2. Partes que lo componen

| Parte | Proyecto | Archivo |
|---|---|---|
| Comando | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Features/CalculateMatchingBonus/CalculateMatchingBonusCommand.cs:12` |
| Manejador | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Features/CalculateMatchingBonus/CalculateMatchingBonusHandler.cs` |
| Reglas de periodo (día cerrado, códigos) | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Features/Comun/ReglasDePeriodo.cs` |
| Disparador nocturno | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Jobs/DailyResidualJob.cs:54-65` |
| Qué resultado hace fallar el job | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Jobs/ResultadoDelJob.cs` |
| Registro del job | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Program.cs:66-68`, `:221-226` (recurrente con `IDailyResidualJob` de `MLMConquerorGlobalEdition.Repository/Jobs/IDailyResidualJob.cs`) |
| Endpoint manual | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Controllers/CommissionsController.cs:150-160` |
| Candado | Repository | `MLMConquerorGlobalEdition.Repository/Services/Commissions/CandadoDeCalculo.cs` |
| Qué tipos son DTR | Repository | `MLMConquerorGlobalEdition.Repository/Services/Commissions/TiposDelResidual.cs` |
| Marca de periodo (`CommissionPeriodRun.Matching`) | Domain | `MLMConquerorGlobalEdition.Domain/Entities/Commission/CommissionPeriodRun.cs:18` |
| Residual que alimenta la base | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Features/CalculateDailyResidual/CalculateDailyResidualHandler.cs` |
| Alta y edición del tipo | AdminAPI / AdminWeb | `MLMConquerorGlobalEdition.AdminAPI/Controllers/CommissionTypesController.cs:59-89`, `MLMConquerorGlobalEdition.AdminWeb/Components/Pages/AdminCommissionTypes.razor:160-167` |

No hay código del Matching en BizCenter ni en SharedComponents. Si se encendiera, sus pagos solo aparecerían en las vistas genéricas de comisiones (por ejemplo `GET api/v1/bizcenter/commissions` y los totales por tipo), no en una pantalla dedicada.

## 3. API

| Método y ruta | Controlador (línea) | Autorización | Qué hace |
|---|---|---|---|
| `POST api/v1/commissions/calculate/matching-bonus?periodDate=yyyy-MM-dd` | CommissionEngine `CommissionsController.cs:150-160` | `[Authorize(Roles = "SuperAdmin,Admin")]` (`CalculoRoles`, `:48`, `:151`) | Calcula el Matching de ese día (sin `periodDate`, el día que acaba de cerrar). 400 con el código si falla: `FUTURE_PERIOD`, `PERIOD_NOT_CLOSED`, `CALCULATION_IN_PROGRESS`, `ALREADY_CALCULATED`, `RESIDUAL_NOT_CALCULATED`. Con el Matching apagado responde 200 con 0 registros |

## 4. Tablas

| Tabla | Lee / escribe | Columnas clave |
|---|---|---|
| `CommissionTypes` | Lee | `IsActive`, `ResidualBased`, `ResidualOverCommissionType`, `ResidualPercentage`, `PaymentDelayDays`, `Name`; del tipo base, `IsPaidOnSignup` y `CurrentRank` |
| `DailyResidualEarnings` | Lee | `BeneficiaryMemberId`, `Amount`, `EarnedDate`, `Status`, `CurrentRankId` (rango por el que se pagó; con él la base suma solo lo del DTR elegido) |
| `RankDefinitions` | Lee | `Id`, `SortOrder` (para traducir el `CurrentRank` del DTR a los `CurrentRankId` del residual) |
| `CommissionEarnings` | Lee (base no diaria e idempotencia) y escribe | `CommissionTypeId`, `BeneficiaryMemberId`, `Amount`, `Status`, `PeriodDate` (el día), `EarnedDate`, `PaymentDate`, `Notes` |
| `MemberProfiles` | Lee | `MemberId`, `SponsorMemberId` |
| `CommissionPeriodRuns` | Lee y escribe | Marca `Bonus = 'Matching'`, `PeriodStart` = día, `RecordsCreated`, `TotalAmount` (también sin pagos). Lee la marca `DailyResidual` para saber si el residual del día está calculado. Índice único `(Bonus, PeriodStart)` |

## 5. Procesos recurrentes

| Job | Id Hangfire | Cron (zona America/New_York) | Relación con el Matching |
|---|---|---|---|
| `DailyResidualJob` (registrado como `IDailyResidualJob`, cola `commissions`) | `daily-residual` | `30 0 * * *` (00:30 NY diario) | Corre el residual del día que cerró (ayer NY), luego el Matching **de ese mismo día**, que recibe la fecha explícita (`CalculateMatchingBonusCommand(dia)`, con `dia = ReglasDePeriodo.DiaCerrado(now) = now.Date − 1`), y después el Rank Achievement del mismo día (`DailyResidualJob.cs:32`, `:36-68`) |

- El Matching **solo** se llama si el residual salió bien o con `ALREADY_CALCULATED`. Si el residual termina con un error real, el job lanza `CalculoFallidoException` sin correr el Matching ni el Rank Achievement, y Hangfire lo reintenta entero (`DailyResidualJob.cs:40-52`).
- Un error real del Matching (por ejemplo `CALCULATION_IN_PROGRESS`, `RESIDUAL_NOT_CALCULATED` o `INTERNAL_ERROR`) hace fallar el job después de correr el Rank Achievement (`DailyResidualJob.cs:61-65`, `:80-81`); `ALREADY_CALCULATED` y "apagado" no (`ResultadoDelJob.cs:29-41`).
- **Hora** — CORREGIDO (2f367af): el cron va en `HoraNuevaYork.Zona`, `Now` es hora de Nueva York sin depender del servidor y el job pasa el mismo día explícito (ayer NY) al residual y al Matching. El residual fecha sus pagos en el último segundo de ese día (`ReglasDePeriodo.FinDelDia`) y el Matching los busca con `EarnedDate` dentro del día. Los pagos de Matching llevan `EarnedDate = now` (hora de la corrida) y `PeriodDate` = el día.
- **Idempotencia**: marca `Matching` en `CommissionPeriodRuns` (también para un día sin pagos) más la comprobación de pagos con `PeriodDate` en el día, todo bajo el candado, con el índice único como segunda barrera.
- No hay barrido: un día que no corrió se recupera con el endpoint manual, que acepta cualquier día cerrado.

## 6. Reglas de negocio y parámetros

### 6.1 Dónde vive cada parámetro

| Parámetro | Dónde vive | Valor actual (base LOCAL, 29-nov-2026) | Cómo cambiarlo |
|---|---|---|---|
| Encendido | Existencia de un `CommissionType` con `IsActive=1`, `ResidualBased=1`, `ResidualOverCommissionType>0` | No existe ninguno: apagado | Ver 6.3 |
| Tipo base | `CommissionTypes.ResidualOverCommissionType` del tipo de Matching | — | Pantalla de tipos de comisión del admin, `POST/PUT api/v1/admin/commission-types` o SQL |
| Porcentaje | `CommissionTypes.ResidualPercentage` | — | Igual |
| Días hasta el pago | `CommissionTypes.PaymentDelayDays` | — | Admin |
| Qué días se pueden calcular | `ReglasDePeriodo.ValidarDiaCerrado` (`ReglasDePeriodo.cs:54-63`) | Cualquier día antes de hoy | Código |
| Profundidad | Fija en código: solo patrocinador directo | 1 nivel | `CalculateMatchingBonusHandler.cs:121-126`, `:130-138` |

La categoría (`CommissionCategoryId`) no interviene en la selección.

### 6.2 Reglas que están en el código

- Solo el patrocinador directo cobra; no hay generaciones ni compresión.
- No se exige nada al patrocinador: ni rango, ni membresía activa, ni que gane él mismo residual.
- **Base sobre un DTR = solo lo pagado por su rango** — CORREGIDO (063555f). `DailyResidualEarnings` no tiene columna de tipo, pero guarda el rango por el que se pagó (`CurrentRankId`); la base suma solo las filas cuyo rango tiene el `SortOrder` igual al `CurrentRank` del DTR elegido (`CalculateMatchingBonusHandler.cs:113-120`), sin migración. Un tipo residual sin rango (`CurrentRank = 0`) suma todo el residual del día. Las filas antiguas sin `CurrentRankId` no cuentan para un DTR con rango.
- Sobre un DTR, el Matching espera al residual del día: si ese día no está calculado responde `RESIDUAL_NOT_CALCULATED` y no deja marca, para no pagar sobre cero y bloquear el día.
- Lo cancelado no cuenta (`Status != Cancelled`); lo consolidado o pagado sí.
- CORREGIDO (2f367af): antes, si el residual de un día pasado se corría a mano otro día, sus filas llevaban `EarnedDate` = día de la corrida y el Matching de ese día pasado no las encontraba. Ahora el residual fecha cada pago dentro del día del periodo; además, desde 063555f el residual solo calcula el día que acaba de cerrar.

### 6.3 Cómo se enciende y se apaga

Encender y apagar es solo con `CommissionTypes` (`IsActive` del tipo de Matching), nunca con appsettings:

- **Encender**: crear un tipo con `ResidualBased = 1`, `ResidualOverCommissionType = <Id del tipo base>` (por ejemplo un DTR, Ids 7 a 25), `ResidualPercentage = <porcentaje>`, `PaymentDelayDays` e `IsActive = 1`. Desde 063555f la pantalla `/admin/config/commission-types` tiene los campos `ResidualOverCommissionType` y `ResidualPercentage` (`MLMConquerorGlobalEdition.AdminWeb/Components/Pages/AdminCommissionTypes.razor:160-167`) y manda todos los campos al guardar; también sirve el API `POST api/v1/admin/commission-types` (`MLMConquerorGlobalEdition.AdminAPI/DTOs/Commissions/CreateCommissionTypeDto.cs`; un tipo nuevo nace activo, `MLMConquerorGlobalEdition.Domain/Entities/Commission/CommissionType.cs:39`), una migración o SQL.
- **Apagar**: `IsActive = 0` en ese tipo (el botón de borrar de la pantalla lo hace). Para volver a encenderlo, `PUT` con `{ "isActive": true }` o la pantalla.
- **Editar sin apagarlo** — CORREGIDO (063555f): antes la pantalla mandaba solo algunos campos y el API copiaba todos, así que guardar un Matching le ponía `ResidualOverCommissionType = 0` y lo apagaba sin aviso. Ahora el `PUT` cambia solo lo que llega (`MLMConquerorGlobalEdition.AdminAPI/DTOs/Commissions/UpdateCommissionTypeDto.cs`, `MLMConquerorGlobalEdition.AdminAPI/Mappings/AdminMappingExtensions.cs:340`) y la pantalla manda todos los campos (`AdminCommissionTypes.razor:340-350`).

## 7. Dónde revisar si hay un error

| Síntoma | Dónde mirar |
|---|---|
| No paga nada | Es lo esperado hoy. `SELECT Id,Name,IsActive,ResidualBased,ResidualOverCommissionType,ResidualPercentage FROM CommissionTypes WHERE ResidualOverCommissionType > 0`. El log del residual dirá `MatchingBonus: 0 records` |
| Encendido pero 0 pagos | `SkippedReasons`: `no base commissions found for type N on yyyy-MM-dd`. Revisar `DailyResidualEarnings` del día (`EarnedDate`, y que `CurrentRankId` sea del rango del DTR base) o `CommissionEarnings` del tipo base con `PeriodDate` ese día. La marca: `SELECT * FROM CommissionPeriodRuns WHERE Bonus = 'Matching' ORDER BY PeriodStart DESC` |
| `RESIDUAL_NOT_CALCULATED` | El residual de ese día no corrió: `SELECT * FROM CommissionPeriodRuns WHERE Bonus = 'DailyResidual' AND PeriodStart = '...'`. Ver [daily-residual.md](daily-residual.md) |
| `CALCULATION_IN_PROGRESS` | Hay otra corrida del Matching con el candado; Hangfire reintenta el job solo |
| `FUTURE_PERIOD` / `PERIOD_NOT_CLOSED` | Se pidió hoy o un día futuro; solo se calculan días cerrados |
| `ALREADY_CALCULATED` | Ya hay marca `Matching` del día o pagos de algún tipo de Matching con `PeriodDate` ese día |
| El job `daily-residual` quedó fallido | Ver el código en el log (`MatchingBonus failed: [código] ...`) y el panel de Hangfire |
| Error genérico | `ErrorLogs` con `CodeSection='CalculateMatchingBonusCommand'` (las excepciones se convierten en `INTERNAL_ERROR`) |

## 8. Dónde modificar

| Quiero cambiar | Archivo / tabla | Pruebas a correr |
|---|---|---|
| Encender / apagar | `CommissionTypes` (6.3) | — |
| Porcentaje o tipo base | `CommissionTypes.ResidualPercentage` / `ResidualOverCommissionType` | `CommissionTypesControllerTests` (AdminAPI) |
| Varias generaciones o requisitos al patrocinador | `CalculateMatchingBonusHandler.cs:104-168` | `CalculateMatchingBonusHandlerTests` |
| Cómo se filtra la base sobre un DTR | `CalculateMatchingBonusHandler.cs:86-92`, `:108-127` | `CalculateMatchingBonusHandlerTests.Sobre_un_DTR_de_un_rango_suma_solo_lo_pagado_por_ese_rango`, `Sobre_el_residual_diario_lee_la_tabla_nueva_del_residual` |
| Qué días se pueden calcular | `ReglasDePeriodo.ValidarDiaCerrado` | `CalculateMatchingBonusHandlerTests.Solo_se_calculan_dias_cerrados`, `Sin_fecha_calcula_el_dia_que_acaba_de_cerrar` |
| Esperar o no al residual del día | `CalculateMatchingBonusHandler.cs:94-99`, `:195-199` | `CalculateMatchingBonusHandlerTests.Sobre_el_residual_diario_espera_a_que_el_residual_del_dia_este_calculado` |
| Marca de día calculado o candado | `CalculateMatchingBonusHandler.cs:67-84`, `:170-183`; `CandadoDeCalculo.cs` | `CalculateMatchingBonusHandlerTests.Un_dia_sin_pagos_queda_marcado_y_no_se_vuelve_a_calcular`, `Handle_WhenCalledTwice_IsIdempotent`, `SqlServerCandadoDeCalculoTests` |
| Dejar de llamarlo desde el residual nocturno | `DailyResidualJob.cs:54-65` | `DailyResidualJobTests.Pasa_el_dia_cerrado_a_los_tres_calculos`, `JobsQueFallanTests` |

## 9. Pruebas y verificación

`MLMConquerorGlobalEdition.CommissionEngine.Tests/Features/CalculateMatchingBonusHandlerTests.cs` (base en memoria):

| Prueba | Línea | Qué cubre |
|---|---|---|
| `Sin_tipos_de_Matching_activos_esta_apagado_y_no_es_error` | `:91` | Apagado = éxito sin pagos |
| `Handle_WhenAlreadyRanForPeriod_ReturnsFailure` | `:105` | Idempotencia |
| `Handle_WhenNoBaseEarningsForPeriod_SkipsWithSuccess` | `:136` | Sin base, éxito con omisión |
| `Handle_WhenDownlineHasBaseEarnings_CreatesSponsorMatchingBonus` | `:153` | Paga al patrocinador |
| `Handle_AggregatesTotalEarningsPerDownlineMember` | `:182` | Suma por patrocinador |
| `Handle_WhenCalledTwice_IsIdempotent` | `:207` | Segunda corrida no duplica |
| `Con_el_tipo_inactivo_no_paga_aunque_haya_residual_de_la_linea` | `:231` | `IsActive` lo apaga |
| `Sobre_el_residual_diario_lee_la_tabla_nueva_del_residual` | `:250` | Base diaria desde `DailyResidualEarnings` |
| `Sobre_un_DTR_de_un_rango_suma_solo_lo_pagado_por_ese_rango` | `:288` | Filtro por `CurrentRankId` |
| `Un_dia_sin_pagos_queda_marcado_y_no_se_vuelve_a_calcular` | `:317` | Marca sin pagos |
| `Sobre_el_residual_diario_espera_a_que_el_residual_del_dia_este_calculado` | `:335` | `RESIDUAL_NOT_CALCULATED` |
| `Solo_se_calculan_dias_cerrados` | `:361` | Futuro y hoy se rechazan |
| `Sin_fecha_calcula_el_dia_que_acaba_de_cerrar` | `:375` | Sin fecha = ayer NY |

Además `RolesDeCalculoTests` comprueba que el endpoint admite SuperAdmin y Admin; `MLMConquerorGlobalEdition.CommissionEngine.Tests/Jobs/DailyResidualJobTests.cs` comprueba que el job nocturno calcula el día anterior a la corrida y pasa ese mismo día al residual, al Matching y al Rank Achievement; `Jobs/JobsQueFallanTests.cs` comprueba que un error real del residual no corre el Matching y que un error del Matching hace fallar el job después del Rank Achievement; `Features/SqlServerCandadoDeCalculoTests.cs` (SQL Server) comprueba el candado.

```
dotnet test MLMConquerorGlobalEdition.CommissionEngine.Tests --filter "FullyQualifiedName~CalculateMatchingBonusHandlerTests|FullyQualifiedName~RolesDeCalculoTests|FullyQualifiedName~DailyResidualJobTests|FullyQualifiedName~JobsQueFallanTests|FullyQualifiedName~SqlServerCandadoDeCalculoTests"
```

El emulador `MLMConquerorGlobalEdition.EmulacionRecompra` no tiene ninguna opción para el Matching (no lo referencia en `MLMConquerorGlobalEdition.EmulacionRecompra/Program.cs`). Para probarlo encendido en local sin dejar rastro, lo más directo es una prueba nueva en `CalculateMatchingBonusHandlerTests` con el tipo deseado.

## 10. Riesgos

1. **Pagos duplicados por dos corridas simultáneas** (job y endpoint), sin índice único — **CORREGIDO (29-nov-2026, commit 063555f).** Candado `CandadoDeCalculo` por bono y marca `Matching` en `CommissionPeriodRuns` con índice único `(Bonus, PeriodStart)`, en el mismo guardado que los pagos.
2. **Un día sin pagos no dejaba rastro** y se recalculaba — **CORREGIDO (29-nov-2026, commit 063555f).** La marca se escribe aunque nadie cobre.
3. **La base diaria sumaba todo el residual del día**, sin importar a qué DTR apuntaba `ResidualOverCommissionType` — **CORREGIDO (29-nov-2026, commit 063555f).** Filtra por `CurrentRankId` según el `CurrentRank` del DTR base.
4. **Se llamaba aunque el residual hubiera fallado**, y podía pagar sobre cero y bloquear el día — **CORREGIDO (29-nov-2026, commit 063555f).** El job no lo corre si el residual falla y el manejador exige el residual del día calculado (`RESIDUAL_NOT_CALCULATED`).
5. **Se podía calcular hoy o un día futuro** — **CORREGIDO (29-nov-2026, commit 063555f).** Solo días cerrados; sin fecha, ayer NY.
6. **Editar el tipo desde la pantalla del admin lo apagaba** (`ResidualOverCommissionType = 0`) — **CORREGIDO (29-nov-2026, commit 063555f).** `PUT` parcial y pantalla con todos los campos.
7. **Día dependiente de la zona del servidor** — **CORREGIDO (29-nov-2026, commit 2f367af).** Todo en hora de Nueva York.
8. **Recurrente `daily-residual` envenenado por `JobLoadException`** (sin él no corre el Matching) — **CORREGIDO en el código (29-nov-2026, commit 34d64ee).** Se registra con `IDailyResidualJob` y cola `commissions`. **Abierto:** limpiar los registros envenenados de Hangfire en cada base tras desplegar (SQL en el commit 34d64ee y en [rank-engine.md](rank-engine.md)).
9. **Filas antiguas del residual sin `CurrentRankId`** no cuentan para un Matching sobre un DTR con rango — **ABIERTO, sin impacto hoy**: el Matching está apagado y no hay días anteriores que recalcular con él; si se enciende, solo afectaría a días pagados antes de que el residual guardara el rango.
