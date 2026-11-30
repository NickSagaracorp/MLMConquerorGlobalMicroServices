# Sponsor Bonus (Member Bonus)

**Alcance:** el bono único que cobra el patrocinador directo cuando su patrocinado completa un alta VIP, Elite o Turbo, y su reverso dentro de los 14 días del cobro. Cubre la regla única `BonoDePatrocinio` (Repository), las vías que la usan (alta y barrido del SignupAPI, ruta manual del CommissionEngine) y el reverso único del alta `SignupCommissionReversal`. El Builder Bonus se calcula con la misma regla y se menciona solo donde comparte código; su documento es [comisiones-fast-start.md](comisiones-fast-start.md). Lo común a todas las comisiones está en [comisiones-general.md](comisiones-general.md).

**Última revisión:** 29-nov-2026, después de los commits 23ce3cb (reverso único) y 98bd329 (regla única del Member/Builder) (horarios en hora de Nueva York)

---

## 1. Qué es y cómo funciona

Cuando alguien se inscribe con un producto de membresía VIP, Elite o Turbo y el pago queda confirmado, su **patrocinador directo** (`MemberProfiles.SponsorMemberId`) gana un monto fijo según el nivel del alta. En el código y en las tablas se llama **Member Bonus** (categoría 1, "Enrollment Bonuses"); en la ruta del motor se llama **sponsor bonus**. Un alta Lifestyle Ambassador (nivel 1) no lo genera.

Valores vigentes en la base local: VIP **$20**, Elite **$40**, Turbo **$40** (Turbo paga solo su propia fila; ver §6). Se paga con 4 días de demora (`PaymentDate = alta + 4 días`).

Si dentro de los **14 días siguientes al cobro del alta** el miembro cancela su membresía (inmediata o programada), se le devuelve o se le hace contracargo total del pedido del alta, o el admin lo suspende o lo termina, se revierten **todas** las comisiones del alta (Member Bonus incluido): si aún no se pagaron se cancelan; si ya se pagaron se crea un contra-asiento negativo que se descuenta en el siguiente pago (§1.3).

**Una sola regla de cálculo y una sola de reverso** (desde 98bd329 y 23ce3cb):

| | Regla (Repository) | Vías que la usan |
|---|---|---|
| Cálculo | `BonoDePatrocinio` (`MLMConquerorGlobalEdition.Repository/Services/Commissions/BonoDePatrocinio.cs:44`) | Alta: `SponsorBonusService.ComputeAsync` (SignupAPI) al activar; barrido `BuilderBonusSweepJob` cada 10 minutos; ruta manual `POST /api/v1/commissions/calculate/sponsor-bonus` (`CalculateSponsorBonusHandler`) |
| Reverso | `SignupCommissionReversal` (`MLMConquerorGlobalEdition.Repository/Services/Commissions/SignupCommissionReversal.cs:55`) | Cancelación inmediata y programada (SignupAPI), devolución total desde el admin (Billing), devolución o contracargo de la pasarela (SharedAPICenter), suspensión o terminación desde el admin (AdminAPI), ruta manual `POST /api/v1/commissions/reverse/sponsor-bonus` |

Las rutas del CommissionEngine **no las llama ningún servicio de la solución** (solo existen en el controlador); son para recálculo o reverso manual desde Swagger. Desde 98bd329 dan el mismo resultado que el alta y el barrido.

### 1.1 La regla del cálculo (`BonoDePatrocinio`)

```mermaid
sequenceDiagram
    participant Pago as CompleteSignup / ConfirmCryptoPayment / Entrax
    participant Act as SignupActivationService.ActivateAsync
    participant SB as SponsorBonusService.ComputeAsync
    participant R as BonoDePatrocinio.CalcularPedidoAsync
    participant DB as CommissionEarnings
    Pago->>Act: pedido reclamado (Pending→Completed), dentro de transacción
    Act->>SB: sponsorId, newMemberId, orderId, total, actor, now
    SB->>R: comprobarQueEsAlta = false
    R->>R: ¿hay sponsor? ¿nivel del pedido 2-4?
    R->>R: tipos activos IsSponsorBonus del nivel
    R->>R: promo que cubre Orders.OrderDate
    R->>R: Member Bonus (cat 1) + Builder (cat 6/7) por la línea del nodo vigente
    R->>DB: Add Pending de lo que no exista (pedido, tipo, beneficiario)
    Act-->>Pago: el que llama hace SaveChanges y Commit
    Note over DB: cada 10 min BuilderBonusSweepJob recupera lo que falte de los pedidos de alta de los últimos 7 días
```

Paso a paso de `CalcularPedidoAsync` (`BonoDePatrocinio.cs:244-314`):

1. Sin patrocinador → no hace nada ("Member has no sponsor", `:256-257`).
2. Nivel del pedido = el **más alto** de los productos con `MembershipLevelId` del pedido (`:259`, regla en `MLMConquerorGlobalEdition.Repository/Queries/OrderMembershipLevelQueries.cs:37`). Nivel fuera de 2, 3, 4 (`NivelesQuePagan`, `:51`) → no hace nada (`:260-261`).
3. Con `comprobarQueEsAlta` (barrido y ruta manual), un pedido que no es el **pedido de alta** del miembro no paga (`:263-264`, `PedidosDeAlta`, ver §1.2). El alta no lo comprueba: activa, por definición, el pedido de alta.
4. Tipos `IsActive && IsSponsorBonus && LevelNo = nivel` (`:54-55`, `:266`). Sin tipos → `SinTipos` (la ruta manual lo convierte en `NO_SPONSOR_BONUS_TYPE`).
5. Promo que cubre la **fecha del pedido** (`Orders.OrderDate`, no la hora del cálculo; `:270-277`, `PromosAsync` en `:169-220`).
6. **Member Bonus** (`Calcular`, `:99-108`): el tipo de **categoría 1** con ese `LevelNo` (el de menor Id si hubiera dos). Monto según §6.2; monto ≤ 0 no paga; si ya existe `(tipo, sponsor)` para el pedido, no repite.
7. **Builder** por la línea de inscripción del **nodo vigente** del patrocinador (`CaminosVigentes`, `:293-303`; diferencial en `:110-140`), ver [comisiones-fast-start.md](comisiones-fast-start.md).
8. **No guarda** (`:308-309`): agrega las ganancias al contexto; guarda quien llama.

La ganancia (`Asiento`, `:145-163`): `BeneficiaryMemberId` = sponsor, `SourceMemberId` = nuevo miembro, `SourceOrderId` = pedido de alta, `Status = Pending`, `EarnedDate = ahora`, `PaymentDate = ahora + PaymentDelayDays`, `PeriodDate = ahora.Date`, `Notes = "Order {OrderNo} — {nombre} ({memberId})"` más " — {nota de la promo}" si la hubo, `CreatedBy` = lo que pase la vía (el email del nuevo miembro en el alta, `SignupActivationService.cs:114-116`).

`SponsorBonusService.ComputeAsync` (`MLMConquerorGlobalEdition.SignupAPI/Services/SponsorBonusService.cs:27-37`) solo delega en esta regla con `comprobarQueEsAlta: false`.

### 1.2 Flujo del barrido (`BuilderBonusSweepJob`)

`MLMConquerorGlobalEdition.SignupAPI/Jobs/BuilderBonusSweepJob.cs`, cada 10 minutos, cola `signups`, sin solaparse (`[DisableConcurrentExecution(600)]`, `:23-24`):

1. Tipos de la regla: `BonoDePatrocinio.Tipos` (`IsActive && IsSponsorBonus`, `:53`).
2. Pedidos `Completed` creados en los últimos **7 días** (`LookbackDays`, `:27`) que sean **pedidos de alta** (`SoloDeAlta`, `:63-65`) con nivel 2, 3 o 4 (`:66-67`) y cuyo miembro tiene patrocinador (`:72-86`). `PedidosDeAlta` (`MLMConquerorGlobalEdition.Repository/Queries/PedidosDeAlta.cs:18-38`) define el pedido de alta como el primer pedido del miembro con productos de membresía, por `OrderDate`, `CreationDate` e `Id` (la regla de `SignupMembershipLevel`); una renovación o un pedido posterior no paga aunque termine en `Completed`.
3. Línea de cada patrocinador desde su nodo vigente (`CaminosVigentes.DeAsync`, `:99-109`), rangos de por vida y calificados en lote (`:112-114`).
4. Promos ancladas en la fecha de cada pedido, con la misma regla que el alta (`:117-118`).
5. Ganancias existentes por `(pedido, tipo, beneficiario)` (`:124-136`), sin mirar el estado: una cancelada también cuenta como existente.
6. Por pedido calcula con `BonoDePatrocinio.Calcular` (`:157-160`) y guarda por pedido (`:174-178`); un error en un pedido se registra y limpia el contexto sin parar el resto (`:180-185`).
7. `CreatedBy = "builder-bonus-sweep · yyyy-MM-dd HH:mm"` (`:138`). Así se distingue en la base qué vía creó cada fila.

### 1.3 Flujo del reverso (`SignupCommissionReversal`)

```mermaid
flowchart TD
    C1[Cancelación inmediata<br/>CancelMembershipHandler] --> W
    C2[ProcessScheduledCancellationsJob 01:00 NY] --> W
    C3[Devolución total desde admin<br/>RefundHandler] -->|pedido indicado| W
    C4[Devolución o contracargo total<br/>ProcessRefundWebhookHandler] -->|pedido indicado| W
    C5[Suspensión o terminación<br/>UpdateMemberStatusHandler] --> W
    C6[Ruta manual reverse/sponsor-bonus] -->|pedido indicado| W
    W{¿pedido = primer pedido del miembro<br/>y cobro hace ≤ 14 días?}
    W -- no --> X[no revierte nada]
    W -- sí --> T[Member, Builder de todos los niveles,<br/>Fast Start y Boost del alta]
    T --> E{estado de cada ganancia}
    E -- Pending / OnHold --> P[Cancel en sitio con marca signup-reversal]
    E -- Paid --> R{ReverseId > 0?}
    R -- sí, tipo de reverso activo --> N[contra-asiento negativo del tipo ReverseId, Pending]
    R -- sí, tipo de reverso apagado --> S[sin contra-asiento, anotado en Skipped]
    R -- no --> M[contra-asiento negativo del mismo tipo, sin pedido]
    E -- Cancelled --> Z[nada]
```

- **Pedido del alta:** el primero del miembro por `OrderDate`, `CreationDate` e `Id` (`SignupCommissionReversal.cs:84-88`), no el `LastOrderId` de la suscripción (lo pisa cada renovación; un cambio de nivel crea otra suscripción). Si el disparador trae un pedido y no es ese, no hace nada.
- **Ventana:** 14 días completos desde el **cobro** (`WindowDays`, `:58`; `IsWithinWindow`, `:77`). El cobro es la activación `Pending → Active` de la suscripción; si no hay rastro, el primer pago cobrado del pedido que no creó el webhook; si tampoco, `OrderDate` (`ChargedAtAsync`, `:95-116`).
- **Qué revierte y cómo:** ver [comisiones-general.md §6.6](comisiones-general.md). Las filas canceladas o contra-asentadas llevan `[signup-reversal]` en `Notes`; el contra-asiento cita `earning {Id}`. Idempotente.
- **No guarda:** guarda el disparador junto con la cancelación o el cambio de estado.

Disparadores:

| Disparador | Archivo:línea | Actor y nota |
|---|---|---|
| Cancelación inmediata (efecto hoy o antes) | `MLMConquerorGlobalEdition.SignupAPI/Features/Membership/Commands/CancelMembership/CancelMembershipHandler.cs:76-77` | El miembro; `Reason` del pedido o la nota por defecto "Signup reversal within 14 days of the charge." |
| Cancelación programada que vence | `MLMConquerorGlobalEdition.SignupAPI/Jobs/ProcessScheduledCancellationsJob.cs:144-146` (job `0 1 * * *` NY, `MLMConquerorGlobalEdition.SignupAPI/Program.cs:450-454`) | `system`; "Scheduled cancellation within 14-day window." |
| Devolución total desde el admin | `MLMConquerorGlobalEdition.Billing/Features/Refund/RefundHandler.cs:133-135` | Usuario del admin; solo si el pedido es el del alta |
| Devolución o contracargo total de la pasarela | `MLMConquerorGlobalEdition.SharedAPICenter/Features/ProcessRefundWebhook/ProcessRefundWebhookHandler.cs:103-105` | Actor del webhook; "Refund or chargeback of the signup order within 14 days of the charge." |
| Suspensión o terminación desde el admin | `MLMConquerorGlobalEdition.AdminAPI/Features/Members/UpdateMemberStatus/UpdateMemberStatusHandler.cs:159-164` | Usuario del admin; volver a Active no devuelve nada |
| Ruta manual | `MLMConquerorGlobalEdition.CommissionEngine/Features/ReverseSponsorBonus/ReverseSponsorBonusHandler.cs:47-48` | Usuario del token; `Reason` o "Cancellation within 14-day chargeback window." |

`SponsorBonusService.TryReverseAsync` (`SponsorBonusService.cs:43-50`) sigue en la interfaz y delega en `SignupCommissionReversal.ReverseOrderAsync` (sin mirar la ventana), pero ningún disparador lo llama ya: todos usan `ReverseAsync`, que comprueba pedido y ventana.

## 2. Partes que lo componen

| Pieza | Proyecto | Archivo | Papel |
|---|---|---|---|
| `BonoDePatrocinio` | Repository | `MLMConquerorGlobalEdition.Repository/Services/Commissions/BonoDePatrocinio.cs` | Regla única del Member y del Builder: tipos, promos, diferencial, asiento |
| `PedidosDeAlta` | Repository | `MLMConquerorGlobalEdition.Repository/Queries/PedidosDeAlta.cs` | Qué pedido es el de alta (barrido y ruta manual) |
| `CaminosVigentes` | Repository | `MLMConquerorGlobalEdition.Repository/Queries/CaminosVigentes.cs` | Camino del nodo vigente del árbol (línea del Builder) |
| `SignupCommissionReversal` | Repository | `MLMConquerorGlobalEdition.Repository/Services/Commissions/SignupCommissionReversal.cs` | Reverso único del alta |
| `SignupActivationService.ActivateAsync` | SignupAPI | `MLMConquerorGlobalEdition.SignupAPI/Services/SignupActivationService.cs:39` (llama en `:114`) | Punto único de activación del alta: marca el pedido `Completed`, el miembro `Active`, la suscripción, y llama a Sponsor y Fast Start |
| `CompleteSignupHandler` | SignupAPI | `MLMConquerorGlobalEdition.SignupAPI/Features/Signups/Commands/CompleteSignup/CompleteSignupHandler.cs:492` | Alta pagada al momento (tarjeta, token…); activa dentro de una transacción |
| `ConfirmCryptoPaymentHandler` | SignupAPI | `.../ConfirmCryptoPayment/ConfirmCryptoPaymentHandler.cs:137` (`ActivatePendingSignupAsync`) | Alta con cripto confirmada por un aprobador |
| `EntraxSignupSettlement` | SignupAPI | `MLMConquerorGlobalEdition.SignupAPI/Services/Entrax/EntraxSignupSettlement.cs:276` (`ActivatePendingSignupAsync`) | Alta pagada por QR de Entrax |
| `SponsorBonusService` | SignupAPI | `MLMConquerorGlobalEdition.SignupAPI/Services/SponsorBonusService.cs` (registro `Program.cs:114`) | Delega en `BonoDePatrocinio` y en `SignupCommissionReversal` |
| `BuilderBonusSweepJob` | SignupAPI | `MLMConquerorGlobalEdition.SignupAPI/Jobs/BuilderBonusSweepJob.cs` | Red de seguridad cada 10 min |
| Disparadores del reverso | SignupAPI, Billing, SharedAPICenter, AdminAPI | ver §1.3 | Llaman a `SignupCommissionReversal` |
| `CalculateSponsorBonusHandler` | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Features/CalculateSponsorBonus/CalculateSponsorBonusHandler.cs` | Cálculo manual con la regla única |
| `ReverseSponsorBonusHandler` | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Features/ReverseSponsorBonus/ReverseSponsorBonusHandler.cs` | Reverso manual con la lógica única |
| `OrderMembershipLevelQueries` | Repository | `MLMConquerorGlobalEdition.Repository/Queries/OrderMembershipLevelQueries.cs` | Nivel del pedido (el más alto) |
| Payout | Billing | `MLMConquerorGlobalEdition.Billing/Services/Payout/PayoutOrchestrator.cs` | Paga la ganancia cuando vence (ver general §6.5) |

Quién dispara: el pago confirmado del alta. Quién calcula: SignupAPI con la regla de Repository. Quién paga: Billing (manual desde admin; el automático está desregistrado a propósito).

### 2.1 `CalculateSponsorBonusHandler` (manual)

`MLMConquerorGlobalEdition.CommissionEngine/Features/CalculateSponsorBonus/CalculateSponsorBonusHandler.cs`:

| Paso | Línea | Resultado |
|---|---|---|
| Pedido `Completed` del miembro indicado | `:33-37` | Si no, falla `ORDER_NOT_FOUND` (`:39-42`) |
| Perfil del nuevo miembro | `:44-46` | Si no, falla `MEMBER_NOT_FOUND` (`:48-50`) |
| Calificación del Builder armada en el handler (el motor no la registra) | `:56` | — |
| `BonoDePatrocinio.CalcularPedidoAsync` con `comprobarQueEsAlta: true` | `:57-59` | Member Bonus de categoría 1 y Builder, mismas promos que el alta |
| Sin tipos activos para el nivel | `:61-64` | Falla `NO_SPONSOR_BONUS_TYPE` |
| Sin patrocinador, Lifestyle o pedido que no es el de alta | `:66-67` | Éxito con 0 y el motivo en `SkippedReasons` |
| Nada nuevo y el Member Bonus ya estaba | `:68-69` | Éxito con 0 y "already recorded" (idempotente) |
| Guarda si creó algo | `:71-72` | `CreatedBy` = usuario del token |

Desde 98bd329 la ruta manual paga también el Builder que falte del pedido (antes solo el Member Bonus).

### 2.2 `ReverseSponsorBonusHandler` (manual)

`MLMConquerorGlobalEdition.CommissionEngine/Features/ReverseSponsorBonus/ReverseSponsorBonusHandler.cs`:

| Paso | Línea | Resultado |
|---|---|---|
| Pedido existe | `:38-41` | Si no, falla `ORDER_NOT_FOUND` |
| Nota = `Reason` o "Cancellation within 14-day chargeback window." | `:43-45` | |
| `SignupCommissionReversal.ReverseAsync` con el pedido indicado | `:47-48` | |
| No es el pedido de alta del miembro | `:53-56` | Éxito con 0 y el motivo |
| Fuera de los 14 días del cobro | `:57-60` | Éxito con 0 y la fecha del cobro |
| Dentro de la ventana | `:61-68` | Guarda; `RecordsCreated` = contra-asientos, `TotalAmountCalculated` = su suma (negativa); en `SkippedReasons`, cuántas se cancelaron en sitio y los tipos de reverso apagados |

Ya no existen `NO_REVERSE_TYPE` ni `REVERSE_TYPE_NOT_FOUND`: un tipo sin `ReverseId` recibe el contra-asiento del mismo tipo y un tipo de reverso apagado se informa en `SkippedReasons`.

## 3. API

| Método | Ruta | Controlador:línea | Autorización | Cuerpo |
|---|---|---|---|---|
| POST | `/api/v1/commissions/calculate/sponsor-bonus` | `MLMConquerorGlobalEdition.CommissionEngine/Controllers/CommissionsController.cs:166-167` | JWT + rol SuperAdmin o Admin (`:48`) | `{ "newMemberId": "...", "orderId": "..." }` (`SponsorBonusRequest`, `:199`) |
| POST | `/api/v1/commissions/reverse/sponsor-bonus` | `CommissionsController.cs:183-184` | JWT + SuperAdmin o Admin | `{ "cancelledMemberId": "...", "signupOrderId": "...", "reason": "..." }` (`:200`) |
| POST | `/api/v1/members/{memberId}/membership/cancel` | `MLMConquerorGlobalEdition.SignupAPI/Controllers/MembershipController.cs:59` | Autenticado y dueño de la cuenta | — (dispara el reverso) |
| POST | `/api/v1/signups/{signupId}/complete` | `MLMConquerorGlobalEdition.SignupAPI/Controllers/SignupsController.cs:129` | Anónimo | Dispara el cálculo si el pago queda confirmado |
| POST | `/api/v1/signups/{signupId}/confirm-crypto-payment` | `SignupsController.cs:173` | `AppRoles.CryptoPaymentApprovers` | Dispara el cálculo |

Las rutas de devolución del admin, del webhook de la pasarela y de cambio de estado del miembro también disparan el reverso (§1.3).

Respuesta de las rutas del motor: `ApiResponse<CalculationResultResponse>` con `CommissionType = "SponsorBonus"` o `"SponsorBonusReversal"`, `RecordsCreated`, `TotalAmountCalculated` y `SkippedReasons`. Los fallos salen como 400 con el código.

Para ver el resultado: `GET /api/v1/admin/commissions` (grid), `GET /api/v1/admin/members/{memberId}/commissions` y, el miembro, `GET /api/v1/bizcenter/commissions` y `/breakdown` (ver general §3).

## 4. Tablas

| Tabla | Lee / escribe | Columnas clave |
|---|---|---|
| `Orders` | Lee | `Id`, `MemberId`, `Status` (debe ser `Completed` = 4 para el barrido y la ruta manual), `TotalAmount`, `OrderDate` (ancla de la promo y orden del pedido de alta), `CreationDate` (ventana del barrido y desempate), `OrderNo` |
| `OrderDetails` + `Products` | Lee | `Products.MembershipLevelId` de los productos del pedido: el máximo da el nivel y su presencia define el pedido de alta. Local: Lifestyle Ambassador = 1, VIP = 2, Elite = 3, Turbo = 4 |
| `MemberProfiles` | Lee | `MemberId`, `SponsorMemberId` (beneficiario), `FirstName`, `LastName` (nota) |
| `GenealogyTree` | Lee | `HierarchyPath` del nodo vigente del patrocinador (línea del Builder) |
| `CommissionTypes` | Lee | Ids 1-3: `IsActive`, `IsSponsorBonus = 1`, `CommissionCategoryId = 1`, `LevelNo` (2/3/4), `Amount`, `AmountPromo`, `Percentage`, `PaymentDelayDays`, `ReverseId` (29/30/31). Reversos 29-31: `IsActive`, `PaymentDelayDays` |
| `CommissionEarnings` | Lee y escribe | `BeneficiaryMemberId`, `SourceMemberId`, `SourceOrderId`, `CommissionTypeId`, `Amount`, `Status`, `EarnedDate`, `PaymentDate`, `PeriodDate`, `Notes`, `CreatedBy`. Índice único `(SourceOrderId, CommissionTypeId)` (`MLMConquerorGlobalEdition.Repository/Configurations/CommissionEarningConfiguration.cs:20-21`) |
| `CorporatePromos` | Lee | `IsActive`, `StartDate`, `EndDate`, `SponsorBonusMultiplier`, `BuilderBonusMultiplier`, `Title` |
| `ProductCommissionPromos` | Lee (las tres vías) | `ProductId`, `CorporatePromoId`, `TriggerSponsorBonus`, `TriggerBuilderBonus`, `TriggerBuilderBonusTurbo` |
| `MembershipStatusHistories`, `PaymentHistories` | Lee (reverso) | Fecha del cobro del alta |

Datos en la base local (consulta del 29-nov, antes de las correcciones): Member Bonus Elite 108 364 Pending y 9 893 Paid; VIP 3 Pending (2 son altas manuales de prueba de 120 y 500) y 1 Paid; Turbo 9 Paid. Ningún reverso (tipos 29-31) ni Member Bonus cancelado.

## 5. Procesos recurrentes

| Proceso | Horario | Registro | Idempotencia |
|---|---|---|---|
| Cálculo en el alta | En línea, al confirmar el pago | `SignupActivationService.cs:114` | Comprueba `(pedido, tipo, beneficiario)` antes de agregar; además el reclamo atómico del pedido (`SignupOrderClaim`) impide activar dos veces; y el índice único `(SourceOrderId, CommissionTypeId)` es la última red |
| `builder-bonus-sweep` | `*/10 * * * *` (zona America/New_York), cola `signups` | `MLMConquerorGlobalEdition.SignupAPI/Program.cs:468-472` | Conjunto de existentes por `(pedido, tipo, beneficiario)` incluido lo cancelado; no se solapa |
| `process-scheduled-cancellations` | `0 1 * * *` (01:00 NY), cola `signups` | `MLMConquerorGlobalEdition.SignupAPI/Program.cs:450-454` | El reverso es idempotente (lo cancelado no se toca; el contra-asiento no se repite) |

No usa `CommissionPeriodRuns`: no es un bono por periodo.

`builder-bonus-sweep` aparece con `JobLoadException` en el Hangfire local: otro servicio que comparte la base toma el turno del planificador y no conoce la clase del SignupAPI. Se arregla con el patrón de `IDailyResidualJob` (interfaz en Repository y cola explícita) y limpiando el registro envenenado tras desplegar (ver [comisiones-general.md §11](comisiones-general.md)). Mientras tanto, el cálculo en el alta no depende del barrido.

## 6. Reglas de negocio y parámetros

| Regla | Dónde vive | Valor actual | Cómo cambiarla |
|---|---|---|---|
| Encendido | `CommissionTypes.IsActive` de los tipos 1, 2, 3 | Activos | Pantalla `/admin/config/commission-types` |
| Monto por nivel | `CommissionTypes.Amount` | VIP 20, Elite 40, Turbo 40 | Pantalla de tipos (aplica a altas futuras; no recalcula las existentes) |
| Monto en promo de producto | `CommissionTypes.AmountPromo` + `ProductCommissionPromos.TriggerSponsorBonus` + `CorporatePromos` vigente en `Orders.OrderDate` | `AmountPromo` NULL en los tres; ninguna `ProductCommissionPromo` en local | Pantalla de tipos y `/admin/events/promos/{PromoId}/commissions` |
| Multiplicador de promo | `CorporatePromos.SponsorBonusMultiplier` (> 1) en `Orders.OrderDate`, si la promo no tiene regla de producto para el pedido | Una promo activa en local, sin multiplicador | Admin de promos corporativas |
| Porcentaje alternativo | `CommissionTypes.Percentage` (si el monto es nulo) | 0 | Pantalla de tipos |
| Demora de pago | `CommissionTypes.PaymentDelayDays` | 4 | Pantalla de tipos |
| Qué tipo corresponde a cada nivel | Categoría 1 y `CommissionTypes.LevelNo` = `MembershipLevels.Id` | 2/3/4 | Pantalla de tipos (con cuidado: §6.1) |
| Turbo paga solo su fila | Código: los tipos se filtran por `LevelNo == nivel` | Turbo = $40, no Elite + Turbo | `BonoDePatrocinio.cs:100` y `:118` (un solo sitio para las tres vías) |
| Niveles que pagan | `BonoDePatrocinio.NivelesQuePagan = [2, 3, 4]` | Lifestyle no paga | `BonoDePatrocinio.cs:51` (el barrido repite `EligibleLevelIds`, `BuilderBonusSweepJob.cs:28`, para la consulta de niveles) |
| Solo el pedido de alta | `PedidosDeAlta` (barrido y ruta manual) | Primer pedido con membresía | `PedidosDeAlta.cs:21-33` |
| Ventana del barrido | Constante `LookbackDays` | 7 días | `BuilderBonusSweepJob.cs:27` |
| Ventana del reverso | `SignupCommissionReversal.WindowDays`, contada desde el cobro | 14 | Un solo sitio: `SignupCommissionReversal.cs:58` |
| Tipo de reverso | `CommissionTypes.ReverseId` del tipo original | 1→29, 2→30, 3→31 | Pantalla de tipos |
| Encendido del contra-asiento de pagados | `CommissionTypes.IsActive` de 29-31 | Activos | Pantalla de tipos |

### 6.1 Advertencias de configuración

- Las tres vías eligen el Member Bonus por `CommissionCategoryId = 1` y `LevelNo` (`BonoDePatrocinio.cs:99-102`). Mover un tipo de categoría o cambiar su `LevelNo` cambia quién cobra qué.
- Con promo de producto y `AmountPromo` nulo o 0 se paga el monto estándar (nunca 0), en las tres vías por igual.
- `ProductCommissions.TriggerSponsorBonus` (la configuración de comisiones por producto sin promo) **no** la consulta el Sponsor Bonus; solo la usa el Fast Start. Desactivar el Sponsor Bonus para un producto concreto no es posible hoy por esa vía.
- La descripción sembrada del tipo 3 dice "combined $80" (`MLMConquerorGlobalEdition.Repository/Configurations/CommissionTypeSeedConfiguration.cs:169-176`); la regla vigente paga $40. Se puede corregir el texto en la base desde la pantalla de tipos; cambiar el seed requiere migración (§11).

### 6.2 Monto

| Caso | Monto |
|---|---|
| Sin promo que cubra `OrderDate` | `Amount`; si es nulo, `Percentage × total / 100` |
| Promo con regla de producto para un producto del pedido y `TriggerSponsorBonus` | `AmountPromo` si es > 0; si no, el estándar. Nota "monto de promo '…' (id)" |
| Promo sin esa regla y `SponsorBonusMultiplier > 1` | Estándar × multiplicador. Nota "N× promo '…' (id)" |
| Varias promos cubren la fecha | Gana la de inicio más reciente que afecte al pedido |

Código: `BonoDePatrocinio.Monto` (`:58-79`) y `PromosAsync` (`:169-220`). Igual en alta, barrido y ruta manual: da lo mismo qué vía escriba primero.

## 7. Dónde revisar si hay un error

| Síntoma | Dónde mirar |
|---|---|
| El patrocinador no recibió el bono | 1) `SELECT SponsorMemberId FROM MemberProfiles WHERE MemberId = @nuevo`; 2) `SELECT Id, Status, OrderDate, CreationDate FROM Orders WHERE MemberId = @nuevo ORDER BY OrderDate` (debe ser el primero con membresía y estar en 4); 3) nivel: `SELECT p.MembershipLevelId FROM OrderDetails d JOIN Products p ON p.Id = d.ProductId WHERE d.OrderId = @pedido`; 4) `IsActive`, `CommissionCategoryId` y `Amount` de los tipos 1-3; 5) si el pedido tiene más de 7 días, el barrido ya no lo recupera |
| El bono apareció 10 minutos después y no en el alta | `CreatedBy` empieza por `builder-bonus-sweep`: el alta no lo escribió (falló el alta). Revisar logs del SignupAPI de ese momento |
| El barrido no recupera un pedido | ¿Es el pedido de alta (`PedidosDeAlta`)? ¿`Completed` y creado hace ≤ 7 días? ¿El recurrente `builder-bonus-sweep` tiene `JobLoadException` en Hangfire (§5)? |
| Monto distinto del esperado | `Notes` de la ganancia (anota la promo); `CorporatePromos` vigentes en `Orders.OrderDate`; `ProductCommissionPromos` del producto; `Amount`/`AmountPromo` del tipo en ese momento |
| Un Turbo cobró $40 y se esperaba $80 | Es la regla vigente desde el 28-nov (commit 737007c): Turbo paga solo la fila de Turbo. La descripción sembrada del tipo 3 aún habla de $80 (§6.1) |
| La ruta manual devuelve `NO_SPONSOR_BONUS_TYPE` | No hay tipo activo `IsSponsorBonus` con ese `LevelNo` |
| La ruta manual devuelve `ORDER_NOT_FOUND` | El pedido no es `Completed` o no es del miembro indicado |
| La ruta manual dice "is not the member's signup order" | El pedido es una renovación u otro pedido posterior: no paga Member Bonus |
| No se revirtió | El cobro del alta fue hace más de 14 días (`MembershipStatusHistories` Pending→Active, primer pago cobrado u `OrderDate`); el pedido devuelto no es el primero del miembro; la devolución fue parcial; si la cancelación es programada, se ejecuta en el job de las 01:00 NY |
| Se revirtió pero no apareció la fila negativa | La ganancia estaba `Pending` u `OnHold` (se cancela en sitio con `[signup-reversal]` en `Notes`); o el tipo de reverso está inactivo (la ruta manual lo informa en `SkippedReasons`) |
| "Duplicate key" en `IX_CommissionEarnings_SourceOrderId_CommissionTypeId` | Dos vías intentaron la misma fila a la vez; la segunda falla. En el barrido se registra y sigue con el siguiente pedido |

Consulta de diagnóstico:

```sql
SELECT e.Id, e.CommissionTypeId, t.Name, e.BeneficiaryMemberId, e.SourceMemberId,
       e.Amount, e.Status, e.EarnedDate, e.PaymentDate, e.CreatedBy, e.Notes
FROM CommissionEarnings e JOIN CommissionTypes t ON t.Id = e.CommissionTypeId
WHERE e.SourceOrderId = @pedido
   OR (e.SourceMemberId = @nuevo AND e.Notes LIKE '%signup-reversal%')   -- contra-asientos sin pedido
ORDER BY t.CommissionCategoryId, e.CommissionTypeId;
```

## 8. Dónde modificar

| Quiero cambiar | Dónde | Pruebas a correr |
|---|---|---|
| Monto de VIP, Elite o Turbo | `CommissionTypes.Amount` de 1, 2, 3 (pantalla de tipos) | — |
| Días hasta que es pagable | `CommissionTypes.PaymentDelayDays` | — |
| Apagar el Sponsor Bonus | `IsActive = 0` en 1, 2, 3 | — |
| Que Turbo vuelva a pagar Elite + Turbo | `BonoDePatrocinio.Calcular` (`:99-102`) | `SponsorBonusServiceTests`, `BuilderBonusSoloCalificadosTests`, `BonoDePatrocinioReglaUnicaTests` |
| Cómo aplica la promo (las tres vías) | `BonoDePatrocinio.Monto` y `PromosAsync` | `BonoDePatrocinioReglaUnicaTests`, `SponsorBonusReglaUnicaTests`, `CalculateSponsorBonusHandlerTests` |
| Qué pedido es el de alta | `PedidosDeAlta.cs` (también lo usa `SignupMembershipLevel`) | `BonoDePatrocinioReglaUnicaTests` (`El_barrido_no_paga_Sponsor_Bonus_por_una_renovacion`), `SponsorBonusReglaUnicaTests` |
| Ventana del barrido (7 días) | `BuilderBonusSweepJob.cs:27` | `BuilderBonusSoloCalificadosTests` |
| Ventana de 14 días o qué revierte | `SignupCommissionReversal.cs` | `SignupCommissionReversalTests` y las pruebas de cada disparador (§9) |
| Regla del nivel del pedido | `OrderMembershipLevelQueries.cs:37` (la comparten varios sitios) | `SponsorBonusServiceTests` (`..._LifestyleInsertedFirst_...`, `..._VipInsertedFirst_...`), `CalculateSponsorBonusHandlerTests` |

## 9. Pruebas existentes

| Proyecto / archivo | Qué cubre |
|---|---|
| `MLMConquerorGlobalEdition.Signups.Tests/Services/SponsorBonusServiceTests.cs` | Sin sponsor (nulo y vacío), Lifestyle no paga, nivel más alto con dos productos en ambos órdenes, Turbo paga solo Turbo, sin tipo, idempotencia, monto fijo y por porcentaje, delegación del reverso |
| `MLMConquerorGlobalEdition.Signups.Tests/Services/BonoDePatrocinioReglaUnicaTests.cs` | Promo de producto con `AmountPromo` nulo paga el estándar, multiplicador en el alta, promo anclada en la fecha del pedido, el barrido usa la promo como el alta, el barrido no paga renovaciones, línea del nodo vigente |
| `MLMConquerorGlobalEdition.Signups.Tests/Services/BuilderBonusSoloCalificadosTests.cs` | Builder solo a calificados y el barrido con la misma regla, Turbo en el barrido |
| `MLMConquerorGlobalEdition.Signups.Tests/Services/SignupCommissionReversalTests.cs` | Pendientes de Member y Builder se cancelan, pagado con y sin `ReverseId`, idempotencia, reverso anterior, tipo de reverso apagado, Fast Start, Boost (conserva o revierte entero), fuera y dentro de los 14 días, ventana desde la activación y desde el pago, pedido que no es el del alta, no toca otros miembros |
| `MLMConquerorGlobalEdition.Signups.Tests/Features/Membership/CancelMembershipHandlerTests.cs` | La cancelación inmediata revierte dentro de la ventana y no fuera |
| `MLMConquerorGlobalEdition.Signups.Tests/Jobs/CancelacionProgramadaRevierteComisionesDelAltaTests.cs` | La cancelación programada revierte |
| `MLMConquerorGlobalEdition.Signups.Tests/Webhooks/DevolucionDeLaPasarelaRevierteComisionesDelAltaTests.cs` | Devolución o contracargo de la pasarela |
| `MLMConquerorGlobalEdition.Billing.Tests/Features/DevolucionRevierteComisionesDelAltaTests.cs` | Devolución total desde el admin |
| `MLMConquerorGlobalEdition.AdminAPI.Tests/Features/Members/SuspensionYTerminacionRevierteComisionesDelAltaTests.cs` | Suspensión y terminación desde el admin |
| `MLMConquerorGlobalEdition.Signups.Tests/Features/Signups/*` y `Entrax/*` | Que el alta (tarjeta, token, cripto, Entrax) llama a `ComputeAsync` una sola vez por pedido (con mock) |
| `MLMConquerorGlobalEdition.CommissionEngine.Tests/Features/CalculateSponsorBonusHandlerTests.cs` | Pedido inexistente, sin sponsor, Lifestyle, VIP válido, nivel con dos productos, idempotencia, promos, sin tipo |
| `MLMConquerorGlobalEdition.CommissionEngine.Tests/Features/SponsorBonusReglaUnicaTests.cs` | Con un Builder del mismo nivel paga el Member Bonus de categoría 1, promo anclada en la fecha del pedido, `AmountPromo` y su caso nulo, un pedido de renovación no paga |
| `MLMConquerorGlobalEdition.CommissionEngine.Tests/Features/ReverseSponsorBonusHandlerTests.cs` | Ruta manual con la lógica única: pedido inexistente, fuera de ventana, pendiente, pagado, pedido que no es el del alta |
| `MLMConquerorGlobalEdition.CommissionEngine.Tests/RolesDeCalculoTests.cs` | Roles de las rutas de cálculo y reverso |

Casi todas usan EF InMemory (no validan el índice único ni el orden real de SQL Server).

```bash
dotnet test MLMConquerorGlobalEdition.Signups.Tests --filter "FullyQualifiedName~SponsorBonus|FullyQualifiedName~BonoDePatrocinio|FullyQualifiedName~BuilderBonus|FullyQualifiedName~SignupCommissionReversal|FullyQualifiedName~CancelMembership|FullyQualifiedName~RevierteComisionesDelAlta"
dotnet test MLMConquerorGlobalEdition.CommissionEngine.Tests --filter "FullyQualifiedName~SponsorBonus|FullyQualifiedName~RolesDeCalculo"
dotnet test MLMConquerorGlobalEdition.Billing.Tests --filter "FullyQualifiedName~RevierteComisionesDelAlta"
dotnet test MLMConquerorGlobalEdition.AdminAPI.Tests --filter "FullyQualifiedName~RevierteComisionesDelAlta"
```

El emulador `MLMConquerorGlobalEdition.EmulacionRecompra` no ejercita el Sponsor Bonus (cubre Fast Start, Boost, Rank Achievement y los barridos por periodo). Para verificar a mano en local: completar un alta de prueba y consultar `CommissionEarnings` por `SourceOrderId`, o llamar a `POST /api/v1/commissions/calculate/sponsor-bonus` con un pedido de alta `Completed` que aún no tenga bono.

## 10. Relación con otros documentos

- Infraestructura común, payout, estados y reverso único del alta: [comisiones-general.md](comisiones-general.md) (§6.6).
- Builder Bonus (misma regla y mismo barrido) y Fast Start (llamado justo después en la activación): [comisiones-fast-start.md](comisiones-fast-start.md).
- Alta y su activación: [signup.md](signup.md).

## 11. Dudas y riesgos encontrados

1. **La ruta manual de cálculo podía pagar un Builder en lugar del Member Bonus** (sin filtro de categoría y `FirstOrDefault` sin orden). **CORREGIDO (29-nov-2026, commit 98bd329):** la ruta manual usa `BonoDePatrocinio`, que elige el tipo de categoría 1 del nivel (el de menor Id); prueba `Con_un_Builder_del_mismo_nivel_paga_el_Member_Bonus_de_categoria_1`.
2. **La ruta manual de reverso revertía una sola ganancia cualquiera del pedido.** **CORREGIDO (29-nov-2026, commit 23ce3cb):** usa `SignupCommissionReversal` y revierte todas las comisiones del alta (Member, Builder de todos los niveles, Fast Start y Boost).
3. **Tres maneras de aplicar promociones** con anclas y fórmulas distintas. **CORREGIDO (29-nov-2026, commit 98bd329):** una sola regla en las tres vías, anclada en `Orders.OrderDate`, con `AmountPromo` (o el estándar si es nulo) y, si no hay regla de producto, el multiplicador (§6.2).
4. **Devoluciones, contracargos, suspensión y terminación no revertían el bono.** **CORREGIDO (29-nov-2026, commit 23ce3cb):** todos llaman a `SignupCommissionReversal` dentro de los 14 días del cobro (§1.3).
5. **La ventana de 14 días se contaba desde `Orders.OrderDate`**, no desde el cobro. **CORREGIDO (29-nov-2026, commit 23ce3cb):** se cuenta desde la activación `Pending → Active`, o el primer pago cobrado, o `OrderDate` como último recurso (`ChargedAtAsync`).
6. **El reverso buscaba la suscripción de alta por `ChangeReason = New` y `LastOrderId`**, que una renovación o un cambio de nivel podían mover. **CORREGIDO (29-nov-2026, commit 23ce3cb):** el pedido del alta es el primero del miembro por fecha, sin depender de la suscripción.
7. **El barrido dependía de que las renovaciones nunca quedaran en `Completed`.** **CORREGIDO (29-nov-2026, commit 98bd329):** el barrido y la ruta manual solo pagan el pedido de alta (`PedidosDeAlta`); prueba `El_barrido_no_paga_Sponsor_Bonus_por_una_renovacion`.
8. **Comentarios y descripción desactualizados con "Turbo = $80".** **CORREGIDO en parte (29-nov-2026, commit 98bd329):** los comentarios del código ya dicen $40 (el de `CalculateSponsorBonusHandler` desapareció con la regla única). **Abierto:** la descripción sembrada del tipo 3 sigue diciendo "combined $80" (`CommissionTypeSeedConfiguration.cs:176`); cambiarla en el seed requiere una migración que sobrescribe la fila en todas las bases. Mientras tanto se puede corregir el texto desde la pantalla de tipos.
9. **Abierto: `builder-bonus-sweep` con `JobLoadException` en el Hangfire local** (§5). Motivo: sigue registrado con la clase del SignupAPI; se arregla con el patrón de `IDailyResidualJob` y limpiando el registro envenenado tras desplegar. El alta sigue pagando en línea.
10. **Abierto (menor): `SponsorBonusService.TryReverseAsync` ya no lo usa ningún disparador** (solo la interfaz, `SponsorBonusServiceTests` y los mocks de `CancelMembershipHandlerTests`). No mira la ventana; si alguien lo vuelve a llamar debe decidir la ventana antes. Se puede quitar cuando se ajusten esas pruebas.
