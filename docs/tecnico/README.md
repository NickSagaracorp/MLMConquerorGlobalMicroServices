# Documentación técnica interna

**Alcance:** cómo funciona cada parte del sistema, qué la compone, dónde revisar un error y dónde cambiar una regla o un parámetro. Documentación interna: no viaja al repositorio del cliente (`docs/tecnico/` está en `docs/entrega/no-viaja.txt`).

Última revisión: 29-nov-2026, sobre master 65d9ae4: los documentos describen el sistema tras las correcciones de los commits 2f367af, 28e8862, 23ce3cb, 98bd329, 063555f y 34d64ee; en cada sección de riesgos, lo corregido va marcado **CORREGIDO (29-nov-2026, commit X)** y lo que sigue abierto lleva su motivo (todas las horas en hora de Nueva York)

## 1. Documentos

| Documento | Qué cubre |
|---|---|
| [signup.md](signup.md) | Alta de ambassadors y clientes: pantallas, API, pago, colocación en árboles, jobs de SignupAPI y lo que dispara en otros servicios. |
| [comisiones-general.md](comisiones-general.md) | Lo común a todas las comisiones: CommissionTypes (IsActive es el único interruptor), ganancias y estados, CommissionPeriodRuns, pago, reversos, pantallas e índice de tipos. |
| [comisiones-sponsor-bonus.md](comisiones-sponsor-bonus.md) | Member/Sponsor Bonus: se calcula en el SignupAPI al activar el alta y en el barrido; reverso a 14 días. |
| [comisiones-fast-start.md](comisiones-fast-start.md) | Fast Start Bonus (ventanas, mitades retenidas hasta la recompra) y Builder Bonus. |
| [comisiones-boost.md](comisiones-boost.md) | Boost Bonus semanal: a quién le cuenta cada alta, niveles, paga el más alto, mitades retenidas. |
| [comisiones-car.md](comisiones-car.md) | Car Bonus mensual con las suscripciones activas al cierre del mes; barrido del mes anterior. |
| [comisiones-presidential.md](comisiones-presidential.md) | Presidential Bonus mensual. |
| [comisiones-matching.md](comisiones-matching.md) | Matching Bonus: conectado al job del residual, hoy sin ningún tipo configurado. |
| [rank-engine.md](rank-engine.md) | Rank Engine: rango calificado, de por vida y perseguido, topes por pierna y rama, cola y barrido, Rank Achievement Bonus. |
| [daily-residual.md](daily-residual.md) | Daily Residual y la foto diaria de puntos (DailyPointsSnapshots): cálculo, escritura con SWITCH, 45 días, pantallas del pasado. |

**Versión en PDF para leer (30-nov-2026):** `docs/tecnico/pdf/` tiene un PDF por parte, pensado para quien llega nuevo: diagramas de relaciones, secuencia, datos y estados; el porqué de cada regla; a qué proyecto pertenece cada pieza y los estándares de cada servicio. Empezar por `00-arquitectura-general.pdf`; luego 01-signup, 02-rank-engine, 03-daily-residual, 04-comisiones-general y 05 a 10 (un PDF por bono). Las fuentes son HTML en `pdf/fuentes/` (misma hoja `pdf/estilo.css`, Mermaid); se rearman con `cd docs/tecnico/pdf && python armar.py [filtro]` (Edge sin cabecera + PyMuPDF, avisa si un diagrama tiene error). Si cambia el código, se actualiza el HTML y se rearma.

Cada documento sigue el mismo orden: cómo funciona, partes y proyectos, API, tablas, procesos recurrentes, reglas y parámetros, dónde revisar un error, dónde modificar, pruebas. Las referencias `ruta:línea` apuntan al código de master 65d9ae4 (29-nov-2026) y pueden moverse con cambios posteriores.

## 2. Hora del sistema

Decisión del dueño: **todas las fechas y horas del sistema van en hora de Nueva York** (America/New_York, con horario de verano), sin depender de la zona horaria del servidor ni del contenedor.

- Fuente única: `MLMConquerorGlobalEdition.SharedKernel/HoraNuevaYork.cs` (`Zona`, `Ahora`, `Hoy`, `DesdeUtc`, `AUtc`). La zona es `America/New_York`; si el sistema no la reconoce, `Eastern Standard Time`; y si no hay datos de zonas, una zona propia con la regla de EE. UU. desde 2007.
- Todas las implementaciones de `IDateTimeProvider` devuelven `Now = HoraNuevaYork.Ahora`. `UtcNow` sigue siendo UTC real, solo para JWT, protocolos, cookies y cachés.
- Todos los `RecurringJob` de Hangfire se registran con `TimeZone = HoraNuevaYork.Zona` (antes `TimeZoneInfo.Utc`). Las menciones a "hora de servidor" o a crons en UTC que queden en notas históricas describen cómo era antes.
- Pruebas: `MLMConquerorGlobalEdition.Domain.Tests/HoraNuevaYorkTests.cs`.

Procesos recurrentes (cron en hora de Nueva York):

| Servicio | Job | Cron | Qué periodo / nota |
|---|---|---|---|
| CommissionEngine | `daily-residual` | `30 0 * * *` | 00:30; el día que cerró (ayer), luego Matching y Rank Achievement del mismo día |
| | `boost-bonus` | `0 2 * * 1` | lunes 02:00; la semana lunes-domingo que cerró ayer |
| | `boost-bonus-sweep` | `*/5 * * * *` | semanas cerradas que falten |
| | `presidential-bonus` | `0 1 1 * *` | día 1, 01:00; el mes que cerró |
| | `car-bonus` | `30 1 1 * *` | día 1, 01:30; el mes que cerró |
| | `car-bonus-sweep` | `30 2 * * *` | 02:30 diario; el mes anterior |
| | `daily-residual-consolidation` | `0 3 * * 1` | lunes 03:00, después del residual del domingo |
| RankEngine | `process-rank-queue` | `*/5 * * * *` | — |
| | `rank-evaluation-sweep` | `30 3 * * *` | 03:30 |
| BizCenter | `member-statistic-snapshot` | `30 23 * * *` | 23:30; foto del mes en curso dentro de su último día |
| | `member-country-snapshot` | `30 0 * * *` | 00:30; ayer |
| | `club-recognition` | `45 0 * * *` | 00:45; ayer |
| | `report-snapshot` | `15 1 * * 1` | lunes 01:15; la semana que cerró el domingo |
| | `expired-token-cleanup` | `0 1 * * *` | 01:00 |
| | `loyalty-points-monthly-rollup` | `30 2 1 * *` | día 1, 02:30 |
| | `auto-placement` | `0 */6 * * *` | cada 6 horas |
| | `apply-dual-leg-deltas` | `* * * * *` | cada minuto |
| SignupAPI | `process-scheduled-cancellations` | `0 1 * * *` | 01:00; cancelaciones con fecha de hoy o antes |
| | `fsb-sweep` | `*/5 * * * *` | — |
| | `builder-bonus-sweep` | `*/10 * * * *` | — |
| | `contest-points-sweep` | `*/10 * * * *` | — |
| | `entrax-signup-sweep` | `*/2 * * * *` | — |
| | `apply-member-statistic-deltas` | `* * * * *` | cada minuto |
| Billing | `annual-fee-state-enrollment` | `30 0 * * *` | solo si está encendido (antes 04:30 UTC) |
| | `annual-fee-stale-pending` | `45 * * * *` | — |
| | `exchange-rate-refresh` | `0 * * * *` | — |
| | `recurring-billing-planning` | `0 1 * * *` | 01:00; lo que vence hoy (antes 05:00 UTC) |
| | `recurring-billing-sweep` | `0 3 * * *` | 03:00 (antes 07:00 UTC) |
| | `receipt-anchor` | `30 1 * * *` | 01:30 (antes 05:00 UTC) |
| | `rebill-hold-sweep` | `15 * * * *` | — |
| | `payout-reconciliation` | `*/30 * * * *` | — |
| | `deferred-payout-accounts` | `*/15 * * * *` | — |
| | `token-purchase-crypto-expiry` | `0 * * * *` | — |
| | `token-purchase-stale-pending` | `30 * * * *` | — |
| TicketManagementSystem | `sla-checker` | `*/5 * * * *` | — |
| | `auto-close` | cada hora | — |
| | `metrics-aggregator` | `0 1 * * *` | 01:00; ayer (antes ayer UTC y sin zona) |

`RecurringBilling:BatchStartTimeUtc` solo fija la hora prevista que se anota en el lote; pese al nombre, se interpreta como hora de pared del día en Nueva York.

## 3. Pendientes abiertos

Lo que quedó sin corregir tras los commits del 29-nov-2026, con el documento donde se explica.

| Pendiente | Motivo | Documento |
|---|---|---|
| Ascenso de por vida sin días seguidos (la regla de por vida no exige la racha que sí exige el Rank Achievement) | Decidido 29-nov: correcto así (por vida = lograr el rango; el bono, días seguidos) | [rank-engine.md §10, punto 5](rank-engine.md#10-riesgos-y-puntos-abiertos-encontrados) |
| La puerta de rango cuenta patrocinados de cualquier tipo y estado | Decidido 29-nov: correcto así (cuenta los puntos sin filtrar tipo ni estado) | [rank-engine.md §10, punto 8](rank-engine.md#10-riesgos-y-puntos-abiertos-encontrados) |
| Descripción sembrada del Turbo con "$80" (el monto es 40 dólares) | Cambiarla requiere migración | [comisiones-sponsor-bonus.md §11, punto 8](comisiones-sponsor-bonus.md#11-dudas-y-riesgos-encontrados), [comisiones-general.md §11, punto 11](comisiones-general.md#11-dudas-y-riesgos-abiertos) |
| Recurrentes con `JobLoadException` en el Hangfire local: Billing (`annual-fee-stale-pending`, `deferred-payout-accounts`, `exchange-rate-refresh`, `payout-reconciliation`), SignupAPI (`builder-bonus-sweep`, `contest-points-sweep`, `entrax-signup-sweep`, `fsb-sweep`), Tickets (`auto-close`, `metrics-aggregator`) y CommissionEngine (`boost-bonus-sweep`) | Se arreglan con el mismo patrón que los jobs de rango y `daily-residual` (clase en Repository registrada por interfaz, cola explícita) | [rank-engine.md §10, punto 13](rank-engine.md#10-riesgos-y-puntos-abiertos-encontrados), [comisiones-general.md §11, punto 8](comisiones-general.md#11-dudas-y-riesgos-abiertos), [signup.md §5](signup.md#5-procesos-recurrentes), [comisiones-fast-start.md](comisiones-fast-start.md#riesgos-encontrados), [comisiones-boost.md](comisiones-boost.md#riesgos-encontrados) |
| Limpieza de los registros envenenados de Hangfire en cada entorno tras desplegar | Paso operativo; el SQL está en el documento | [rank-engine.md §5.1](rank-engine.md#51-limpieza-de-los-recurrentes-envenenados-tras-desplegar), [daily-residual.md §7.1](daily-residual.md#71-riesgos-conocidos-del-código) |
| Índices recomendados: `IsDeleted` en `IX_MemberRankHistories_MemberId_AchievedAt` y `Orders(MemberId, OrderDate)` | Requieren migración | [rank-engine.md §10, punto 14](rank-engine.md#10-riesgos-y-puntos-abiertos-encontrados) |
| Migración `IndiceContadoresPorMiembro` (índice en `CommissionCountDowns.MemberId`) creada pero no aplicada | Falta aplicarla en cada base | [signup.md §10, punto 11](signup.md#10-riesgos-y-puntos-dudosos-detectados) |
| Botón ForcePay de `CommissionEarningsTable` roto (manda `CommissionId` en vez de `CommissionIds` y sin `Reason`) | No se tocó; hay que corregirlo o quitarlo | [comisiones-general.md §11, punto 9](comisiones-general.md#11-dudas-y-riesgos-abiertos) |
| `CommissionPayoutJob` desregistrado | A propósito: el pago es manual desde el admin | [comisiones-general.md §11, punto 10](comisiones-general.md#11-dudas-y-riesgos-abiertos) |
| El Boost sigue contando a quien cancela antes del cálculo de la semana | Solo se corrigió el reverso posterior al pago (23ce3cb) | [comisiones-boost.md, R4](comisiones-boost.md#riesgos-encontrados) |
| Las partes retenidas del Boost llevan `EarnedDate` de la corrida, no del cierre de la semana | Pendiente; afecta recompras entre el cierre y una corrida tardía | [comisiones-boost.md, R7](comisiones-boost.md#riesgos-encontrados) |
| Front del alta sin localización (textos solo en inglés) | CORREGIDO (29-nov): nueve idiomas, selector compartido y errores por código. CORREGIDO (30-nov): la descripción de los productos sale en el idioma de la página (`ProductTranslations`, editable en el admin, traducciones iniciales de los seis productos en la migración `TraduccionesDeProducto`); el nombre del producto no se traduce (decisión de Nick) y los nombres de países siguen en inglés | [signup.md §10, punto 15](signup.md#10-riesgos-y-puntos-dudosos-detectados) |
| Ruteo de los cobros con tarjeta | Decidido 30-nov (Nick): lo hace Spreedly con sus Workflows. Interruptor `Billing.CardRouting` en `GlobalParameters` (migración `RuteoDeTarjetaPorSpreedly`, sembrado en `Spreedly`; `Rules` vuelve al motor propio, que se conserva), se cambia en Billing → Gateways (solo SuperAdmin, auditado). En modo Spreedly el plan es un paso `CardProcessor.SpreedlyWorkflow` (8) en USD, sin fallback, cola Hangfire `billing-spreedly`. Pendiente: la llamada HTTP real al endpoint de workflows (hoy stub) y fijar `Billing__Spreedly__Environment` (Sandbox/Production) fuera de Development | [signup.md §1](signup.md) |

Otros abiertos menores (filtros por nombre, restos de reglas repetidas, días del residual no recuperables, etc.) están en la sección de riesgos de cada documento.

## 4. Nota de versionado

`.gitignore` ignora `*.md`; estos archivos se agregan con `git add -f`, igual que el resto de `docs/`.
