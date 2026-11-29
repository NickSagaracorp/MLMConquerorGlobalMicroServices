# Matching Bonus

Alcance: cálculo diario del Matching Bonus en el CommissionEngine (comando, quién lo dispara, cómo se enciende) y su estado actual. Lo común a todas las comisiones (CommissionTypes, ciclo de vida de `CommissionEarnings`, pagos y payout) está en [comisiones-general.md](comisiones-general.md).

Última revisión: 29-nov-2026 (horarios en hora de Nueva York)

---

## 0. Estado actual en una línea

**Está conectado pero apagado.** El job nocturno del residual lo llama todas las noches y existe un endpoint manual, pero en la base LOCAL no hay ningún `CommissionType` que lo active (`SELECT COUNT(*) FROM CommissionTypes WHERE ResidualOverCommissionType > 0` devuelve 0), así que termina con éxito sin pagar nada. El commit 65b50bc lo dejó así a propósito: se enciende y se apaga como las demás comisiones, solo con un tipo activo en `CommissionTypes`; no hay llave en appsettings. Según el registro de decisiones del 28-nov, el Matching no forma parte del plan de compensación vigente.

No hay pantalla propia del Matching en el BizCenter ni en el admin.

## 1. Qué es y cómo funciona

Cuando está encendido, el Matching paga al **patrocinador directo** (`MemberProfiles.SponsorMemberId`, un solo nivel) un porcentaje de lo que ganaron sus inscritos en un día en una comisión base.

Un tipo de comisión es "de Matching" si cumple `IsActive = 1`, `ResidualBased = 1` y `ResidualOverCommissionType > 0` (`MLMConquerorGlobalEdition.CommissionEngine/Features/CalculateMatchingBonus/CalculateMatchingBonusHandler.cs:43-46`). En ese tipo:

- `ResidualOverCommissionType` = Id del tipo base sobre el que se calcula.
- `ResidualPercentage` = porcentaje que se paga.
- `PaymentDelayDays` = días desde la corrida hasta la fecha de pago.

Fórmula por patrocinador: `monto = round(suma de lo ganado por sus inscritos directos ese día × ResidualPercentage / 100, 2)`.

### 1.1 Flujo paso a paso

```mermaid
flowchart TD
    A[DailyResidualJob 00:30 NY<br/>después del residual, día = ayer] --> C
    B[POST calculate/matching-bonus] --> C
    C[CalculateMatchingBonusCommand día] --> D{¿Tipos de Matching activos?}
    D -- no --> X1[Éxito, 0 registros<br/>'Matching Bonus apagado']
    D -- sí --> E{¿Ya hay pagos de Matching<br/>con PeriodDate ese día?}
    E -- sí --> X2[Failure ALREADY_CALCULATED]
    E -- no --> F{¿La base es residual diario?<br/>ResidualBased y no se paga en el alta}
    F -- sí --> G[Suma DailyResidualEarnings del día<br/>agrupada por SponsorMemberId]
    F -- no --> H[Suma CommissionEarnings del tipo base<br/>con PeriodDate ese día, por SponsorMemberId]
    G --> I[CommissionEarning Pending por patrocinador]
    H --> I
    I --> J[SaveChanges si hay pagos]
```

| Paso | Qué hace | Dónde |
|---|---|---|
| 1 | Día = fecha de `PeriodDate` (el job nocturno lo manda: el día que cerró, ayer en Nueva York); sin él, el día de hoy en hora de Nueva York | `.../CalculateMatchingBonusHandler.cs:38-40` |
| 2 | Lee los tipos de Matching activos | `.../CalculateMatchingBonusHandler.cs:43-46` |
| 3 | Sin tipos activos: éxito con `SkippedReasons = ["Matching Bonus apagado: …"]`, no es error | `.../CalculateMatchingBonusHandler.cs:49-55` |
| 4 | Idempotencia: si ya hay `CommissionEarnings` de esos tipos con `PeriodDate` en el día, `ALREADY_CALCULATED` | `.../CalculateMatchingBonusHandler.cs:57-65` |
| 5 | Decide qué bases son residual diario (tipo base con `ResidualBased` y `!IsPaidOnSignup`) | `.../CalculateMatchingBonusHandler.cs:68-73` |
| 6a | Base residual diario: suma `DailyResidualEarnings` con `EarnedDate` en el día y `Status != Cancelled`, unida a `MemberProfiles` y agrupada por `SponsorMemberId` en una consulta | `.../CalculateMatchingBonusHandler.cs:81-88` |
| 6b | Otra base: igual sobre `CommissionEarnings` del tipo base con `PeriodDate` en el día | `.../CalculateMatchingBonusHandler.cs:89-96` |
| 7 | Por patrocinador con monto > 0, crea `CommissionEarning` `Pending`, `PeriodDate` = día, `PaymentDate = now + PaymentDelayDays`, `Notes = "Matching X% on $Y downline earnings"` | `.../CalculateMatchingBonusHandler.cs:105-124` |
| 8 | Guarda solo si hay pagos | `.../CalculateMatchingBonusHandler.cs:127-131` |

## 2. Partes que lo componen

| Parte | Proyecto | Archivo |
|---|---|---|
| Comando | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Features/CalculateMatchingBonus/CalculateMatchingBonusCommand.cs:12` |
| Manejador | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Features/CalculateMatchingBonus/CalculateMatchingBonusHandler.cs` |
| Disparador nocturno | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Jobs/DailyResidualJob.cs:46-52` |
| Registro del job | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Program.cs:66`, `:209-213` |
| Endpoint manual | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Controllers/CommissionsController.cs:149-159` |
| Residual que alimenta la base | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Features/CalculateDailyResidual/CalculateDailyResidualHandler.cs` |

No hay código del Matching en BizCenter, AdminAPI ni SharedComponents. Si se encendiera, sus pagos solo aparecerían en las vistas genéricas de comisiones (por ejemplo `GET api/v1/bizcenter/commissions` y los totales por tipo), no en una pantalla dedicada.

## 3. API

| Método y ruta | Controlador (línea) | Autorización | Qué hace |
|---|---|---|---|
| `POST api/v1/commissions/calculate/matching-bonus?periodDate=yyyy-MM-dd` | CommissionEngine `CommissionsController.cs:149-159` | `[Authorize(Roles = "SuperAdmin,Admin")]` (`:48`, `:150`) | Calcula el Matching de ese día (sin `periodDate`, hoy). 400 con el código si falla. Con el Matching apagado responde 200 con 0 registros |

## 4. Tablas

| Tabla | Lee / escribe | Columnas clave |
|---|---|---|
| `CommissionTypes` | Lee | `IsActive`, `ResidualBased`, `ResidualOverCommissionType`, `ResidualPercentage`, `PaymentDelayDays`, `IsPaidOnSignup` (del tipo base), `Name` |
| `DailyResidualEarnings` | Lee | `BeneficiaryMemberId`, `Amount`, `EarnedDate`, `Status`. **No tiene columna de tipo de comisión** |
| `CommissionEarnings` | Lee (base no diaria e idempotencia) y escribe | `CommissionTypeId`, `BeneficiaryMemberId`, `Amount`, `Status`, `PeriodDate` (el día), `EarnedDate`, `PaymentDate`, `Notes` |
| `MemberProfiles` | Lee | `MemberId`, `SponsorMemberId` |
| `CommissionPeriodRuns` | No se usa | El Matching no deja marca de periodo |

## 5. Procesos recurrentes

| Job | Id Hangfire | Cron (zona America/New_York) | Relación con el Matching |
|---|---|---|---|
| `DailyResidualJob` | `daily-residual` | `30 0 * * *` (00:30 NY diario) | Corre el residual del día que cerró (ayer NY), luego el Matching **de ese mismo día**, que recibe la fecha explícita (`CalculateMatchingBonusCommand(dia)`, con `dia = DailyResidualJob.DiaCerrado(now) = now.Date − 1`), y después el Rank Achievement del mismo día (`DailyResidualJob.cs:31`, `:35-61`) |

- El Matching se llama aunque el residual haya fallado o haya salido con `ALREADY_CALCULATED` (`DailyResidualJob.cs:47`).
- **Hora** (CORREGIDO): antes el cron iba en UTC (02:00 UTC, 21:00 o 22:00 del día anterior en Nueva York) y residual y Matching tomaban `Now.Date` con la hora del servidor, así que el día dependía de la zona del contenedor. Ahora el cron va en `HoraNuevaYork.Zona` (`MLMConquerorGlobalEdition.SharedKernel/HoraNuevaYork.cs`), `Now` es siempre hora de Nueva York sin depender del servidor, y el job pasa el mismo día explícito (ayer NY) al residual y al Matching. El residual fecha sus pagos dentro de ese día (`EarnedDate = min(now, día + 1 día − 1 s)`, `CalculateDailyResidualHandler.cs:52-53`, `:205`), y el Matching los busca con `EarnedDate` dentro del día (`CalculateMatchingBonusHandler.cs:81-88`): los dos hablan del día que cerró. Los pagos de Matching siguen con `EarnedDate = now` (hora de la corrida) y `PeriodDate` = el día (`:105-124`).
- **Idempotencia**: solo por existencia de pagos de Matching con `PeriodDate` en el día (`CalculateMatchingBonusHandler.cs:58-65`). Un día que corrió sin pagar a nadie no deja rastro y se recalcula si se vuelve a lanzar (inofensivo, no paga dos veces). No hay índice único: dos corridas simultáneas del mismo día (job y endpoint a la vez) podrían duplicar pagos.
- No hay barrido: un día que no corrió solo se recupera con el endpoint manual.

## 6. Reglas de negocio y parámetros

### 6.1 Dónde vive cada parámetro

| Parámetro | Dónde vive | Valor actual (base LOCAL, 29-nov-2026) | Cómo cambiarlo |
|---|---|---|---|
| Encendido | Existencia de un `CommissionType` con `IsActive=1`, `ResidualBased=1`, `ResidualOverCommissionType>0` | No existe ninguno: apagado | Ver 6.3 |
| Tipo base | `CommissionTypes.ResidualOverCommissionType` del tipo de Matching | — | SQL o `POST/PUT api/v1/admin/commission-types` con el DTO completo |
| Porcentaje | `CommissionTypes.ResidualPercentage` | — | Igual |
| Días hasta el pago | `CommissionTypes.PaymentDelayDays` | — | Admin |
| Profundidad | Fija en código: solo patrocinador directo | 1 nivel | `CalculateMatchingBonusHandler.cs:85-87`, `:93-95` |

La categoría (`CommissionCategoryId`) no interviene en la selección.

### 6.2 Reglas que están en el código

- Solo el patrocinador directo cobra; no hay generaciones ni compresión.
- No se exige nada al patrocinador: ni rango, ni membresía activa, ni que gane él mismo residual.
- **Base residual diario = todo el residual del día**: como `DailyResidualEarnings` no guarda el tipo de comisión, la consulta suma todo lo que ganó el inscrito ese día, sin importar a qué tipo DTR apunte `ResidualOverCommissionType` (`CalculateMatchingBonusHandler.cs:81-88`). Si hubiera dos tipos de Matching sobre bases diarias distintas, los dos pagarían sobre el mismo total.
- Lo cancelado no cuenta (`Status != Cancelled`); lo consolidado o pagado sí.
- CORREGIDO: antes, si el residual de un día pasado se corría a mano otro día, sus filas llevaban `EarnedDate` = día de la corrida y el Matching de ese día pasado no las encontraba. Ahora el residual fecha cada pago dentro del día del periodo (su último segundo si ya cerró), así que el Matching de ese día sí las encuentra.

### 6.3 Cómo se enciende y se apaga

Encender y apagar es solo con `CommissionTypes` (`IsActive` del tipo de Matching), nunca con appsettings:

- **Encender**: crear un tipo con `ResidualBased = 1`, `ResidualOverCommissionType = <Id del tipo base>` (por ejemplo un DTR, Ids 7 a 25), `ResidualPercentage = <porcentaje>`, `PaymentDelayDays` y `IsActive = 1`. La pantalla `/admin/config/commission-types` **no tiene** los campos `ResidualOverCommissionType` ni `ResidualPercentage` (`MLMConquerorGlobalEdition.AdminWeb/Components/Pages/AdminCommissionTypes.razor:296-313`), así que hay que hacerlo por SQL, por migración o llamando al API `POST api/v1/admin/commission-types` con el DTO completo (`MLMConquerorGlobalEdition.AdminAPI/DTOs/Commissions/CreateCommissionTypeDto.cs:24-25`; un tipo nuevo nace activo, `MLMConquerorGlobalEdition.Domain/Entities/Commission/CommissionType.cs:39`).
- **Apagar**: `IsActive = 0` en ese tipo (el botón de borrar de la pantalla lo hace).
- **Cuidado**: editar ese tipo con la pantalla del admin manda `ResidualOverCommissionType` y `ResidualPercentage` en 0 (el PUT solo envía algunos campos y el API copia todos; `AdminCommissionTypes.razor:266-274`, `MLMConquerorGlobalEdition.AdminAPI/Mappings/AdminMappingExtensions.cs:336-368`). El tipo deja de cumplir `ResidualOverCommissionType > 0` y el Matching se apaga sin aviso.

## 7. Dónde revisar si hay un error

| Síntoma | Dónde mirar |
|---|---|
| No paga nada | Es lo esperado hoy. `SELECT Id,Name,IsActive,ResidualBased,ResidualOverCommissionType,ResidualPercentage FROM CommissionTypes WHERE ResidualOverCommissionType > 0`. El log del residual dirá `MatchingBonus: 0 records` |
| Encendido pero 0 pagos | `SkippedReasons`: `no base commissions found for type N on yyyy-MM-dd`. Revisar `DailyResidualEarnings` del día (`EarnedDate`) o `CommissionEarnings` del tipo base con `PeriodDate` ese día |
| Pagó sobre más de lo esperado | Base diaria: suma todo el residual del inscrito, no solo el tipo base (6.2) |
| Se apagó solo | Alguien editó el tipo desde la pantalla del admin (6.3) |
| `ALREADY_CALCULATED` | Ya hay pagos de algún tipo de Matching con `PeriodDate` ese día |
| Pagos duplicados en un día | Dos corridas simultáneas (job y endpoint); no hay índice único |
| Error genérico | `ErrorLogs` con `CodeSection='CalculateMatchingBonusCommand'` (las excepciones se convierten en `INTERNAL_ERROR`) |

## 8. Dónde modificar

| Quiero cambiar | Archivo / tabla | Pruebas a correr |
|---|---|---|
| Encender / apagar | `CommissionTypes` (6.3) | — |
| Porcentaje o tipo base | `CommissionTypes.ResidualPercentage` / `ResidualOverCommissionType` | — |
| Varias generaciones o requisitos al patrocinador | `CalculateMatchingBonusHandler.cs:78-125` | `CalculateMatchingBonusHandlerTests` |
| Filtrar la base diaria por tipo | Requiere guardar el tipo en `DailyResidualEarnings` (hoy no existe la columna) y cambiar `:81-88` | `CalculateMatchingBonusHandlerTests.Sobre_el_residual_diario_lee_la_tabla_nueva_del_residual` |
| Dejar de llamarlo desde el residual nocturno | `DailyResidualJob.cs:46-52` | `DailyResidualJobTests.Pasa_el_dia_cerrado_a_los_tres_calculos` |
| Marca de día calculado o índice único | `CalculateMatchingBonusHandler.cs:57-65` (y una migración) | `CalculateMatchingBonusHandlerTests.Handle_WhenCalledTwice_IsIdempotent` |

## 9. Pruebas y verificación

`MLMConquerorGlobalEdition.CommissionEngine.Tests/Features/CalculateMatchingBonusHandlerTests.cs` (base en memoria):

| Prueba | Línea | Qué cubre |
|---|---|---|
| `Sin_tipos_de_Matching_activos_esta_apagado_y_no_es_error` | `:87` | Apagado = éxito sin pagos |
| `Handle_WhenAlreadyRanForPeriod_ReturnsFailure` | `:101` | Idempotencia |
| `Handle_WhenNoBaseEarningsForPeriod_SkipsWithSuccess` | `:132` | Sin base, éxito con omisión |
| `Handle_WhenDownlineHasBaseEarnings_CreatesSponsorMatchingBonus` | `:149` | Paga al patrocinador |
| `Handle_AggregatesTotalEarningsPerDownlineMember` | `:178` | Suma por patrocinador |
| `Handle_WhenCalledTwice_IsIdempotent` | `:203` | Segunda corrida no duplica |
| `Con_el_tipo_inactivo_no_paga_aunque_haya_residual_de_la_linea` | `:227` | `IsActive` lo apaga |
| `Sobre_el_residual_diario_lee_la_tabla_nueva_del_residual` | `:246` | Base diaria desde `DailyResidualEarnings` |

Además `RolesDeCalculoTests` comprueba que el endpoint admite SuperAdmin y Admin, y `MLMConquerorGlobalEdition.CommissionEngine.Tests/Jobs/DailyResidualJobTests.cs` comprueba que el job nocturno calcula el día anterior a la corrida (`El_dia_cerrado_es_el_anterior_a_la_corrida`, con cambio de mes, de año y la noche del cambio a horario de verano) y pasa ese mismo día al residual, al Matching y al Rank Achievement (`Pasa_el_dia_cerrado_a_los_tres_calculos`).

```
dotnet test MLMConquerorGlobalEdition.CommissionEngine.Tests --filter "FullyQualifiedName~CalculateMatchingBonusHandlerTests|FullyQualifiedName~RolesDeCalculoTests|FullyQualifiedName~DailyResidualJobTests"
```

El emulador `MLMConquerorGlobalEdition.EmulacionRecompra` no tiene ninguna opción para el Matching (no lo referencia en `MLMConquerorGlobalEdition.EmulacionRecompra/Program.cs`). Para probarlo encendido en local sin dejar rastro, lo más directo es una prueba nueva en `CalculateMatchingBonusHandlerTests` con el tipo deseado.
