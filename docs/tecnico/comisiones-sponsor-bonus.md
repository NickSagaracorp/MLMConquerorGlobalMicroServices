# Sponsor Bonus (Member Bonus)

**Alcance:** el bono único que cobra el patrocinador directo cuando su patrocinado completa un alta VIP, Elite o Turbo, y su reverso por cancelación en los primeros 14 días. Cubre las Features `CalculateSponsorBonus` y `ReverseSponsorBonus` del CommissionEngine y todo lo que de verdad lo dispara (SignupAPI). El Builder Bonus se calcula en el mismo servicio y se menciona solo donde comparte código; su documento es [comisiones-fast-start.md](comisiones-fast-start.md). Lo común a todas las comisiones está en [comisiones-general.md](comisiones-general.md).

**Última revisión:** 29-nov-2026 (horarios en hora de Nueva York)

---

## 1. Qué es y cómo funciona

Cuando alguien se inscribe con un producto de membresía VIP, Elite o Turbo y el pago queda confirmado, su **patrocinador directo** (`MemberProfiles.SponsorMemberId`) gana un monto fijo según el nivel del alta. En el código y en las tablas se llama **Member Bonus** (categoría 1, "Enrollment Bonuses"); en la ruta del motor se llama **sponsor bonus**. Un alta Lifestyle Ambassador (nivel 1) no lo genera.

Valores vigentes en la base local: VIP **$20**, Elite **$40**, Turbo **$40** (Turbo paga solo su propia fila; ver §6). Se paga con 4 días de demora (`PaymentDate = alta + 4 días`).

Si el miembro cancela su membresía dentro de los **14 días** siguientes a la fecha del pedido de alta, el bono se revierte: si aún no se pagó se cancela; si ya se pagó se crea una fila negativa igual que se descuenta en el siguiente pago.

**Hay dos implementaciones del cálculo y dos del reverso:**

| | Producción (lo que corre solo) | Manual (CommissionEngine) |
|---|---|---|
| Cálculo | `SponsorBonusService.ComputeAsync` en SignupAPI, llamado al activar el alta, más el barrido `BuilderBonusSweepJob` cada 10 minutos | `CalculateSponsorBonusHandler`, ruta `POST /api/v1/commissions/calculate/sponsor-bonus` |
| Reverso | `SponsorBonusService.TryReverseAsync`, llamado al cancelar la membresía | `ReverseSponsorBonusHandler`, ruta `POST /api/v1/commissions/reverse/sponsor-bonus` |

Las rutas del CommissionEngine **no las llama ningún servicio de la solución** (solo existen en el controlador); son para recálculo o reverso manual desde Swagger. Las reglas de las dos versiones no son idénticas (§6.4 y §11).

### 1.1 Flujo del alta

```mermaid
sequenceDiagram
    participant Pago as CompleteSignup / ConfirmCryptoPayment / Entrax
    participant Act as SignupActivationService.ActivateAsync
    participant SB as SponsorBonusService.ComputeAsync
    participant DB as CommissionEarnings
    Pago->>Act: pedido reclamado (Pending→Completed), dentro de transacción
    Act->>SB: sponsorId, newMemberId, orderId, total, actor, now
    SB->>SB: ¿hay sponsor? ¿nivel del pedido > 1?
    SB->>SB: promo de producto activa ahora → AmountPromo
    SB->>DB: ¿ya existe (orderId, tipo, sponsor)? si no, Add Pending
    SB->>SB: Builder (cat 6/7) por la línea de patrocinio
    Act-->>Pago: el que llama hace SaveChanges y Commit
    Note over DB: cada 10 min BuilderBonusSweepJob recupera lo que falte de los últimos 7 días
```

Paso a paso de `ComputeAsync` (`MLMConquerorGlobalEdition.SignupAPI/Services/SponsorBonusService.cs:22-157`):

1. Sin patrocinador → no hace nada (`:31`).
2. Nivel del pedido = el **más alto** de los productos con `MembershipLevelId` del pedido (`:33`, regla en `MLMConquerorGlobalEdition.Repository/Queries/OrderMembershipLevelQueries.cs:37-48`). Nivel ≤ 1 → no hace nada (`:35`).
3. Busca una promo de producto vigente **en este momento** (`now`) que cubra algún producto del pedido (`:40`, `:243-262`).
4. Carga los tipos `IsActive && IsSponsorBonus && LevelNo = nivel` (`:57-60`) y las ganancias ya existentes de ese pedido para esos tipos (`:64-69`).
5. **Member Bonus**: toma el tipo de categoría 1 con ese `LevelNo` (`:78-79`). Monto = `AmountPromo` si la promo está activa y su `TriggerSponsorBonus = true`, si no `Amount`; si el resultado es nulo, `Percentage × total / 100` (`:82-83`). Monto ≤ 0 → no paga (`:84`). Si no existe ya `(tipo, sponsor)` para el pedido, agrega la ganancia (`:86-89`).
6. Builder Bonus por la línea de patrocinio (`:95-156`), ver [comisiones-fast-start.md](comisiones-fast-start.md).
7. **No guarda**: quien llama hace `SaveChanges` (contrato en `MLMConquerorGlobalEdition.SignupAPI/Services/ISponsorBonusService.cs:5-9`).

La ganancia (`MakeEarning`, `:306-331`): `BeneficiaryMemberId` = sponsor, `SourceMemberId` = nuevo miembro, `SourceOrderId` = pedido de alta, `Status = Pending`, `EarnedDate = now`, `PaymentDate = now + PaymentDelayDays`, `PeriodDate = now.Date`, `Notes = "Order {OrderNo} — {nombre} ({memberId})"`, `CreatedBy` = email del nuevo miembro (lo pasa `ActivateAsync`).

### 1.2 Flujo del barrido (`BuilderBonusSweepJob`)

`MLMConquerorGlobalEdition.SignupAPI/Jobs/BuilderBonusSweepJob.cs`, cada 10 minutos, cola `signups`, sin solaparse (`[DisableConcurrentExecution(600)]`, `:23-24`):

1. Tipos `IsActive && IsSponsorBonus && Amount > 0` (`:54-58`).
2. Promos corporativas activas con `SponsorBonusMultiplier > 1` o `BuilderBonusMultiplier > 1` que toquen la ventana (`:71-81`).
3. Pedidos `Completed` creados en los últimos **7 días** (`LookbackDays`, `:27`) con nivel 2, 3 o 4 (`:28`, `:85-88`) y cuyo miembro tiene patrocinador (`:93-108`).
4. Ganancias existentes por `(pedido, tipo, beneficiario)` (`:168-181`), sin mirar el estado: una cancelada también cuenta como existente.
5. Por pedido: promo que cubra la **fecha de creación del pedido** (`:201-205`); Member Bonus = `Amount × SponsorBonusMultiplier` si el multiplicador > 1 (`:278-284`); si falta, lo agrega (`:286-300`). Guarda por pedido (`:231-235`); un error en un pedido se registra y limpia el contexto sin parar el resto (`:237-242`).
6. `CreatedBy = "builder-bonus-sweep · yyyy-MM-dd HH:mm"` (`:401`). Así se distingue en la base qué vía creó cada fila.

### 1.3 Flujo del reverso

```mermaid
flowchart TD
    C1[POST /members/{id}/membership/cancel<br/>CancelMembershipHandler] -->|efecto hoy| W{pedido de alta<br/>≤ 14 días?}
    C2[ProcessScheduledCancellationsJob 01:00 NY] --> W
    W -- no --> X[no revierte]
    W -- sí --> T[SponsorBonusService.TryReverseAsync]
    T --> E{estado de cada ganancia<br/>Member y Builder del pedido}
    E -- Pending --> P[Cancel en sitio → Cancelled]
    E -- Paid --> R{ReverseId > 0 y tipo de<br/>reverso activo y sin reverso previo?}
    R -- sí --> N[nueva fila Amount negativo, tipo ReverseId, Pending]
    R -- no --> S[se salta en silencio]
    E -- Cancelled / OnHold --> S
```

- **Cancelación inmediata** (`MLMConquerorGlobalEdition.SignupAPI/Features/Membership/Commands/CancelMembership/CancelMembershipHandler.cs:49-79`): solo si la fecha efectiva es hoy o antes. Busca la suscripción de alta (`ChangeReason = New` con `LastOrderId`), su pedido y la ventana `(now - Order.OrderDate) <= 14 días` (`:91-114`). Una cancelación con fecha futura no revierte hasta que la ejecuta el job.
- **Cancelación programada** (`MLMConquerorGlobalEdition.SignupAPI/Jobs/ProcessScheduledCancellationsJob.cs:144-174`): la misma regla en lote, con actor `system` y nota "Scheduled cancellation within 14-day window." (registro en `MLMConquerorGlobalEdition.SignupAPI/Program.cs:446-450`, `0 1 * * *` en hora de Nueva York, `TimeZone = HoraNuevaYork.Zona`; vencen las cancelaciones con fecha de hoy o antes en Nueva York; antes 01:00 UTC).
- `TryReverseAsync` (`SponsorBonusService.cs:159-231`): toma **todos** los tipos `IsSponsorBonus` (activos o no, `:167-171`), así que revierte Member Bonus **y** Builder del pedido. Pending → `Cancel(nota)` (`:191-196`). Paid → si el tipo tiene `ReverseId`, el tipo de reverso está activo y no hay ya un reverso de ese tipo para el pedido, agrega la fila negativa (`:198-229`). La nota por defecto es "Cancellation within 14-day window." (`:185-187`). No guarda; guarda el handler o el job.

## 2. Partes que lo componen

| Pieza | Proyecto | Archivo | Papel |
|---|---|---|---|
| `SignupActivationService.ActivateAsync` | SignupAPI | `MLMConquerorGlobalEdition.SignupAPI/Services/SignupActivationService.cs:36` (llama en `:96`) | Punto único de activación del alta: marca el pedido `Completed`, el miembro `Active`, la suscripción, y llama a Sponsor y Fast Start |
| `CompleteSignupHandler` | SignupAPI | `MLMConquerorGlobalEdition.SignupAPI/Features/Signups/Commands/CompleteSignup/CompleteSignupHandler.cs:440-461` | Alta pagada al momento (tarjeta, token…); activa dentro de una transacción |
| `ConfirmCryptoPaymentHandler` | SignupAPI | `.../ConfirmCryptoPayment/ConfirmCryptoPaymentHandler.cs:137` | Alta con cripto confirmada por un aprobador |
| `EntraxSignupSettlement` | SignupAPI | `MLMConquerorGlobalEdition.SignupAPI/Services/Entrax/EntraxSignupSettlement.cs:276` | Alta pagada por QR de Entrax |
| `SponsorBonusService` | SignupAPI | `MLMConquerorGlobalEdition.SignupAPI/Services/SponsorBonusService.cs` (registro `Program.cs:114`) | Cálculo y reverso de producción |
| `BuilderBonusSweepJob` | SignupAPI | `MLMConquerorGlobalEdition.SignupAPI/Jobs/BuilderBonusSweepJob.cs` | Red de seguridad cada 10 min |
| `CancelMembershipHandler`, `ProcessScheduledCancellationsJob` | SignupAPI | ver §1.3 | Disparan el reverso |
| `CalculateSponsorBonusHandler` | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Features/CalculateSponsorBonus/CalculateSponsorBonusHandler.cs` | Cálculo manual |
| `ReverseSponsorBonusHandler` | CommissionEngine | `MLMConquerorGlobalEdition.CommissionEngine/Features/ReverseSponsorBonus/ReverseSponsorBonusHandler.cs` | Reverso manual |
| `OrderMembershipLevelQueries` | Repository | `MLMConquerorGlobalEdition.Repository/Queries/OrderMembershipLevelQueries.cs` | Nivel del pedido (el más alto) |
| Payout | Billing | `MLMConquerorGlobalEdition.Billing/Services/Payout/PayoutOrchestrator.cs` | Paga la ganancia cuando vence (ver general §6.5) |

Quién dispara: el pago confirmado del alta. Quién calcula: SignupAPI. Quién paga: Billing (manual desde admin; el automático está apagado).

### 2.1 `CalculateSponsorBonusHandler` (manual)

`MLMConquerorGlobalEdition.CommissionEngine/Features/CalculateSponsorBonus/CalculateSponsorBonusHandler.cs`:

| Paso | Línea | Resultado |
|---|---|---|
| Pedido `Completed` del miembro indicado | `:33-37` | Si no, falla `ORDER_NOT_FOUND` (`:39-42`) |
| Perfil del nuevo miembro | `:44-46` | Si no, falla `MEMBER_NOT_FOUND` (`:48-50`) |
| Sin patrocinador | `:52-60` | Éxito con 0 registros y motivo |
| Nivel del pedido ≤ 1 | `:65-78` | Éxito con 0 y "Lifestyle Ambassador signup does not trigger a Member Bonus." |
| Tipo `IsActive && IsSponsorBonus && LevelNo = nivel` | `:80-82` | Si no hay, falla `NO_SPONSOR_BONUS_TYPE` (`:84-87`) |
| Ya existe `(SourceOrderId, tipo, sponsor)` | `:89-105` | Éxito con 0 y "already recorded" (idempotente) |
| Monto base = `ActiveAmount` (= `Amount`) o `Total × Percentage / 100` | `:108-109` | |
| Promo corporativa activa con `SponsorBonusMultiplier > 1` en la **fecha de creación del pedido** (la de inicio más reciente) | `:116-122` | Monto × multiplicador; nota "N× Sponsor Bonus — promo '…' (id)" (`:124-129`) |
| Crea la ganancia `Pending` | `:131-149` | `CreatedBy` = usuario del token |

### 2.2 `ReverseSponsorBonusHandler` (manual)

`MLMConquerorGlobalEdition.CommissionEngine/Features/ReverseSponsorBonus/ReverseSponsorBonusHandler.cs`:

| Paso | Línea | Resultado |
|---|---|---|
| Pedido existe | `:32-38` | Si no, falla `ORDER_NOT_FOUND` |
| `(now - OrderDate) > 14 días` | `:40-51` | Éxito con 0 y "outside the 14-day reversal window" |
| Tipos `IsSponsorBonus` | `:53-67` | Si no hay, éxito con 0 |
| **Una** ganancia del pedido y miembro cancelado de esos tipos (`FirstOrDefault`) | `:69-86` | Si no hay, éxito con 0 |
| Nota = `Reason` o "Cancellation within 14-day chargeback window." | `:88-90` | |
| Pending → `Cancel` | `:95-100` | |
| Paid → `ReverseId = 0` falla `NO_REVERSE_TYPE`; tipo de reverso inactivo o inexistente falla `REVERSE_TYPE_NOT_FOUND` | `:101-116` | |
| Si no existe reverso previo, crea fila negativa `Pending` | `:119-141` | Nota "Reversal of sponsor bonus (earning {id}) — …" |
| Cancelled → no hace nada | `:148` (comentario) | |

## 3. API

| Método | Ruta | Controlador:línea | Autorización | Cuerpo |
|---|---|---|---|---|
| POST | `/api/v1/commissions/calculate/sponsor-bonus` | `MLMConquerorGlobalEdition.CommissionEngine/Controllers/CommissionsController.cs:165` | JWT + rol SuperAdmin o Admin (`:48`) | `{ "newMemberId": "...", "orderId": "..." }` (`SponsorBonusRequest`, `:198`) |
| POST | `/api/v1/commissions/reverse/sponsor-bonus` | `CommissionsController.cs:182` | JWT + SuperAdmin o Admin | `{ "cancelledMemberId": "...", "signupOrderId": "...", "reason": "..." }` (`:199`) |
| POST | `/api/v1/members/{memberId}/membership/cancel` | `MLMConquerorGlobalEdition.SignupAPI/Controllers/MembershipController.cs:59` | Autenticado y dueño de la cuenta | — (dispara el reverso) |
| POST | `/api/v1/signups/{signupId}/complete` | `MLMConquerorGlobalEdition.SignupAPI/Controllers/SignupsController.cs:126-127` | Anónimo | Dispara el cálculo si el pago queda confirmado |
| POST | `/api/v1/signups/{signupId}/confirm-crypto-payment` | `SignupsController.cs:167-168` | `AppRoles.CryptoPaymentApprovers` | Dispara el cálculo |

Respuesta de las rutas del motor: `ApiResponse<CalculationResultResponse>` con `CommissionType = "SponsorBonus"` o `"SponsorBonusReversal"`, `RecordsCreated`, `TotalAmountCalculated` y `SkippedReasons`. Los fallos salen como 400 con el código.

Para ver el resultado: `GET /api/v1/admin/commissions` (grid), `GET /api/v1/admin/members/{memberId}/commissions` y, el miembro, `GET /api/v1/bizcenter/commissions` y `/breakdown` (ver general §3).

## 4. Tablas

| Tabla | Lee / escribe | Columnas clave |
|---|---|---|
| `Orders` | Lee | `Id`, `MemberId`, `Status` (debe ser `Completed` = 4), `TotalAmount`, `OrderDate` (ventana de 14 días), `CreationDate` (ancla de promo en barrido y motor), `OrderNo` |
| `OrderDetails` + `Products` | Lee | `Products.MembershipLevelId` de los productos del pedido: el máximo da el nivel. Local: Lifestyle Ambassador = 1, VIP = 2, Elite = 3, Turbo = 4 |
| `MemberProfiles` | Lee | `MemberId`, `SponsorMemberId` (beneficiario), `FirstName`, `LastName` (nota) |
| `CommissionTypes` | Lee | Ids 1-3: `IsActive`, `IsSponsorBonus = 1`, `CommissionCategoryId = 1`, `LevelNo` (2/3/4), `Amount`, `AmountPromo`, `Percentage`, `PaymentDelayDays`, `ReverseId` (29/30/31). Reversos 29-31: `IsActive`, `PaymentDelayDays` |
| `CommissionEarnings` | Lee y escribe | `BeneficiaryMemberId`, `SourceMemberId`, `SourceOrderId`, `CommissionTypeId`, `Amount`, `Status`, `EarnedDate`, `PaymentDate`, `PeriodDate`, `Notes`, `CreatedBy`. Índice único `(SourceOrderId, CommissionTypeId)` (`MLMConquerorGlobalEdition.Repository/Configurations/CommissionEarningConfiguration.cs:20-21`) |
| `CorporatePromos` | Lee | `IsActive`, `StartDate`, `EndDate`, `SponsorBonusMultiplier` (`MLMConquerorGlobalEdition.Domain/Entities/Events/CorporatePromo.cs:20`), `Title` |
| `ProductCommissionPromos` | Lee (solo el alta) | `ProductId`, `CorporatePromoId`, `TriggerSponsorBonus` (`MLMConquerorGlobalEdition.Domain/Entities/Orders/ProductCommissionPromo.cs:15`) |
| `MembershipSubscriptions` | Lee (reverso) | `ChangeReason = New`, `LastOrderId` (pedido de alta) |

Datos en la base local (29-nov): Member Bonus Elite 108 364 Pending y 9 893 Paid; VIP 3 Pending (2 son altas manuales de prueba de 120 y 500) y 1 Paid; Turbo 9 Paid. Ningún reverso (tipos 29-31) ni Member Bonus cancelado.

## 5. Procesos recurrentes

| Proceso | Horario | Registro | Idempotencia |
|---|---|---|---|
| Cálculo en el alta | En línea, al confirmar el pago | `SignupActivationService.cs:96` | Comprueba `(pedido, tipo, sponsor)` antes de agregar; además el reclamo atómico del pedido (`SignupOrderClaim`) impide activar dos veces; y el índice único `(SourceOrderId, CommissionTypeId)` es la última red |
| `builder-bonus-sweep` | `*/10 * * * *` (zona America/New_York), cola `signups` | `MLMConquerorGlobalEdition.SignupAPI/Program.cs:464-468` | Conjunto de existentes por `(pedido, tipo, beneficiario)` incluido lo cancelado; no se solapa |
| `process-scheduled-cancellations` | `0 1 * * *` (01:00 NY), cola `signups` | `MLMConquerorGlobalEdition.SignupAPI/Program.cs:446-450` | El reverso de Paid comprueba que no exista ya; un Cancelled no se vuelve a tocar |

No usa `CommissionPeriodRuns`: no es un bono por periodo.

El barrido solo mira pedidos `Completed`. Los pedidos de renovación de Billing terminan en `Paid` (2), no en `Completed` (en local: 39 406 en `Paid`, 40 534 `Processing`, 78 234 `Cancelled`, ninguno `Completed` ni con Sponsor Bonus), por eso hoy el barrido no paga Member Bonus por renovaciones aunque el pedido de renovación lleve un producto con nivel. Si algún día una renovación quedara en `Completed`, el barrido le pagaría Member Bonus (ver §11).

## 6. Reglas de negocio y parámetros

| Regla | Dónde vive | Valor actual | Cómo cambiarla |
|---|---|---|---|
| Encendido | `CommissionTypes.IsActive` de los tipos 1, 2, 3 | Activos | Pantalla `/admin/config/commission-types` |
| Monto por nivel | `CommissionTypes.Amount` | VIP 20, Elite 40, Turbo 40 | Pantalla de tipos (aplica a altas futuras; no recalcula las existentes) |
| Monto en promo de producto (alta) | `CommissionTypes.AmountPromo` + `ProductCommissionPromos.TriggerSponsorBonus` + `CorporatePromos` vigente ahora | `AmountPromo` NULL en los tres; ninguna `ProductCommissionPromo` en local | Pantalla de tipos y `/admin/events/promos/{PromoId}/commissions` |
| Multiplicador de promo (barrido y motor) | `CorporatePromos.SponsorBonusMultiplier` (> 1) en la fecha de creación del pedido | Una promo activa en local, sin multiplicador | Admin de promos corporativas |
| Porcentaje alternativo | `CommissionTypes.Percentage` (si el monto es nulo) | 0 | Pantalla de tipos |
| Demora de pago | `CommissionTypes.PaymentDelayDays` | 4 | Pantalla de tipos |
| Qué tipo corresponde a cada nivel | `CommissionTypes.LevelNo` = `MembershipLevels.Id` | 2/3/4 | Pantalla de tipos (con cuidado: §6.1) |
| Turbo paga solo su fila | Código: `builderLevels = new[] { membershipLevelId }` | Turbo = $40, no Elite + Turbo | `SponsorBonusService.cs:55` y `BuilderBonusSweepJob.cs:270` (los dos sitios) |
| Nivel mínimo | Código: `membershipLevelId <= 1` no paga | Lifestyle no paga | `SponsorBonusService.cs:35`; `CalculateSponsorBonusHandler.cs:67`; barrido `EligibleLevelIds = [2,3,4]` (`BuilderBonusSweepJob.cs:28`) |
| Ventana del barrido | Constante `LookbackDays` | 7 días | `BuilderBonusSweepJob.cs:27` |
| Ventana del reverso | Literal `14` (días desde `Orders.OrderDate`) | 14 | Tres sitios: `CancelMembershipHandler.cs:110`, `ProcessScheduledCancellationsJob.cs:169`, `ReverseSponsorBonusHandler.cs:40` |
| Tipo de reverso | `CommissionTypes.ReverseId` del tipo original | 1→29, 2→30, 3→31 | Pantalla de tipos |
| Encendido del reverso de pagados | `CommissionTypes.IsActive` de 29-31 | Activos | Pantalla de tipos |

### 6.1 Advertencias de configuración

- El alta elige el Member Bonus por `CommissionCategoryId = 1` y `LevelNo` (`SponsorBonusService.cs:78-79`). Mover un tipo de categoría o cambiar su `LevelNo` cambia quién cobra qué.
- La ruta manual del motor **no** filtra por categoría (`CalculateSponsorBonusHandler.cs:80-82`): con los datos actuales, para Elite hay varios tipos activos `IsSponsorBonus` con `LevelNo = 3` (2, 34 y 47-65) y la consulta usa `FirstOrDefault` sin orden. Ver §11.
- Si se activa una promo de producto con `TriggerSponsorBonus = true` y el tipo tiene `AmountPromo` nulo, el alta calcula 0 y **no paga**; el barrido, 10 minutos después, paga el monto estándar (`Amount × multiplicador`). Poner siempre `AmountPromo` cuando se use ese mecanismo.
- `ProductCommissions.TriggerSponsorBonus` (la configuración de comisiones por producto sin promo) **no** la consulta el Sponsor Bonus; solo la usa el Fast Start (`CalculateFastStartBonusHandler.cs:40`). Desactivar el Sponsor Bonus para un producto concreto no es posible hoy por esa vía.
- `ProductCommissionPromos.TriggerSponsorBonusTurbo` no la lee ningún cálculo.

### 6.2 Montos según la vía

| Vía | Fórmula | Ancla de la promo |
|---|---|---|
| Alta (`SponsorBonusService`) | promo de producto activa y `TriggerSponsorBonus` ? `AmountPromo` : `Amount`; si nulo, `Percentage × total` | `now` (momento de activación) |
| Barrido (`BuilderBonusSweepJob`) | `Amount × SponsorBonusMultiplier` (si > 1); si `Amount` nulo o 0 el tipo ni se carga | `Orders.CreationDate` |
| Motor manual (`CalculateSponsorBonusHandler`) | (`Amount` o `Percentage × total`) × `SponsorBonusMultiplier` (si > 1) | `Orders.CreationDate` |

Gana la vía que escribe primero (las otras ven la fila y no hacen nada). En condiciones normales es el alta.

## 7. Dónde revisar si hay un error

| Síntoma | Dónde mirar |
|---|---|
| El patrocinador no recibió el bono | 1) `SELECT SponsorMemberId FROM MemberProfiles WHERE MemberId = @nuevo`; 2) `SELECT Id, Status, CreationDate FROM Orders WHERE Id = @pedido` (debe ser 4); 3) nivel: `SELECT p.MembershipLevelId FROM OrderDetails d JOIN Products p ON p.Id = d.ProductId WHERE d.OrderId = @pedido`; 4) `IsActive` y `Amount` de los tipos 1-3; 5) si el pedido tiene más de 7 días, el barrido ya no lo recupera |
| El bono apareció 10 minutos después y no en el alta | `CreatedBy` empieza por `builder-bonus-sweep`: el alta no lo escribió (falló el alta, o la promo de producto dio monto 0). Revisar logs del SignupAPI de ese momento |
| Monto distinto del esperado | `Notes` de la ganancia (anota la promo en barrido y motor); `CorporatePromos` vigentes en la fecha; `ProductCommissionPromos` del producto; `Amount`/`AmountPromo` del tipo en ese momento |
| Un Turbo cobró $40 y se esperaba $80 | Es la regla vigente desde el 28-nov (commit 737007c): Turbo paga solo la fila de Turbo. Prueba `Un_alta_Turbo_paga_solo_el_Sponsor_Bonus_de_Turbo_y_no_tambien_el_de_Elite` |
| La ruta manual devuelve `NO_SPONSOR_BONUS_TYPE` | No hay tipo activo con `IsSponsorBonus` y ese `LevelNo` |
| La ruta manual devuelve `ORDER_NOT_FOUND` | El pedido no es `Completed` o no es del miembro indicado |
| Se canceló la membresía y el bono no se revirtió | `Orders.OrderDate` del pedido de alta (> 14 días no revierte); la suscripción de alta debe tener `ChangeReason = New` y `LastOrderId`; si la cancelación es programada, se ejecuta en el job de las 01:00 NY; si fue por devolución, contracargo o desde admin, no revierte |
| Se revirtió pero no apareció la fila negativa | La ganancia estaba `Pending` (se cancela en sitio, no hay fila negativa); o `ReverseId = 0`; o el tipo de reverso está inactivo (SignupAPI lo salta sin error; el motor devuelve `REVERSE_TYPE_NOT_FOUND`) |
| "Duplicate key" en `IX_CommissionEarnings_SourceOrderId_CommissionTypeId` | Dos vías intentaron la misma fila a la vez; la segunda falla. En el barrido se registra y sigue con el siguiente pedido |

Consulta de diagnóstico:

```sql
SELECT e.Id, e.CommissionTypeId, t.Name, e.BeneficiaryMemberId, e.SourceMemberId,
       e.Amount, e.Status, e.EarnedDate, e.PaymentDate, e.CreatedBy, e.Notes
FROM CommissionEarnings e JOIN CommissionTypes t ON t.Id = e.CommissionTypeId
WHERE e.SourceOrderId = @pedido
  AND (t.IsSponsorBonus = 1 OR t.CommissionCategoryId = 5)   -- bono y sus reversos
ORDER BY t.CommissionCategoryId, e.CommissionTypeId;
```

## 8. Dónde modificar

| Quiero cambiar | Dónde | Pruebas a correr |
|---|---|---|
| Monto de VIP, Elite o Turbo | `CommissionTypes.Amount` de 1, 2, 3 (pantalla de tipos) | — |
| Días hasta que es pagable | `CommissionTypes.PaymentDelayDays` | — |
| Apagar el Sponsor Bonus | `IsActive = 0` en 1, 2, 3 | — |
| Que Turbo vuelva a pagar Elite + Turbo | `SponsorBonusService.cs:55` y `BuilderBonusSweepJob.cs:270` | `SponsorBonusServiceTests`, `BuilderBonusSoloCalificadosTests` (`En_el_barrido_un_alta_Turbo_paga_solo_las_filas_de_Turbo`) |
| Ventana de 14 días | Los tres sitios de §6 | `CancelMembershipHandlerTests`, `ReverseSponsorBonusHandlerTests`, `SponsorBonusServiceTests` |
| Ventana del barrido (7 días) | `BuilderBonusSweepJob.cs:27` | `BuilderBonusSoloCalificadosTests` |
| Cómo aplica la promo en el alta | `SponsorBonusService.cs:40`, `:71`, `:82-83`, `:243-262` | `SponsorBonusServiceTests`, `CorporatePromosHandlerTests` |
| Cómo aplica la promo en el barrido | `BuilderBonusSweepJob.cs:71-81`, `:201-208`, `:278-284` | `BuilderBonusSoloCalificadosTests` |
| Lógica de la ruta manual | `CalculateSponsorBonusHandler.cs` / `ReverseSponsorBonusHandler.cs` | `CalculateSponsorBonusHandlerTests`, `ReverseSponsorBonusHandlerTests`, `RolesDeCalculoTests` |
| Que devoluciones o contracargos reviertan el bono | `MLMConquerorGlobalEdition.Billing/Features/Refund/RefundHandler.cs` y `MLMConquerorGlobalEdition.Repository/Services/Billing/RefundedMembershipOrders.cs` (llamar a la lógica de reverso) | Billing.Tests de devolución; nuevas pruebas |
| Regla del nivel del pedido | `OrderMembershipLevelQueries.cs:37-48` (la comparten cinco sitios) | `SponsorBonusServiceTests` (`..._LifestyleInsertedFirst_...`, `..._VipInsertedFirst_...`), `CalculateSponsorBonusHandlerTests` |

## 9. Pruebas existentes

| Proyecto / archivo | Qué cubre |
|---|---|
| `MLMConquerorGlobalEdition.Signups.Tests/Services/SponsorBonusServiceTests.cs` | Sin sponsor (nulo y vacío), Lifestyle no paga, nivel más alto con dos productos en ambos órdenes, Turbo paga solo Turbo (`:151`), sin tipo, idempotencia, monto fijo y por porcentaje, reverso: sin tipos, sin ganancia, Pending se cancela, Paid crea negativo, reverso ya existente, ya cancelado |
| `MLMConquerorGlobalEdition.Signups.Tests/Services/BuilderBonusSoloCalificadosTests.cs` | Builder solo a calificados y el barrido con la misma regla, Turbo en el barrido |
| `MLMConquerorGlobalEdition.Signups.Tests/Features/Membership/CancelMembershipHandlerTests.cs` | Llama a `TryReverseAsync` dentro de 14 días (`:164`) y no fuera (`:199`) |
| `MLMConquerorGlobalEdition.Signups.Tests/Features/Signups/*` y `Entrax/*` | Que el alta (tarjeta, token, cripto, Entrax) llama a `ComputeAsync` una sola vez por pedido (con mock) |
| `MLMConquerorGlobalEdition.CommissionEngine.Tests/Features/CalculateSponsorBonusHandlerTests.cs` | Pedido inexistente, sin sponsor, Lifestyle, VIP válido, nivel con dos productos, idempotencia, promos ×3, ×5 y ×1, sin tipo |
| `MLMConquerorGlobalEdition.CommissionEngine.Tests/Features/ReverseSponsorBonusHandlerTests.cs` | Pedido inexistente, fuera de ventana, Pending se cancela, Paid sin `ReverseId`, Paid con reverso, sin ganancia |
| `MLMConquerorGlobalEdition.CommissionEngine.Tests/RolesDeCalculoTests.cs` | Roles de las rutas de cálculo y reverso |

Todas usan EF InMemory (no validan el índice único ni el orden real de SQL Server).

```bash
dotnet test MLMConquerorGlobalEdition.Signups.Tests --filter "FullyQualifiedName~SponsorBonus|FullyQualifiedName~BuilderBonus|FullyQualifiedName~CancelMembership"
dotnet test MLMConquerorGlobalEdition.CommissionEngine.Tests --filter "FullyQualifiedName~SponsorBonus|FullyQualifiedName~RolesDeCalculo"
```

El emulador `MLMConquerorGlobalEdition.EmulacionRecompra` no ejercita el Sponsor Bonus (cubre Fast Start, Boost, Rank Achievement y los barridos por periodo). Para verificar a mano en local: completar un alta de prueba y consultar `CommissionEarnings` por `SourceOrderId`, o llamar a `POST /api/v1/commissions/calculate/sponsor-bonus` con un pedido `Completed` que aún no tenga bono.

## 10. Relación con otros documentos

- Infraestructura común, payout y estados: [comisiones-general.md](comisiones-general.md).
- Builder Bonus (mismo servicio y mismo barrido) y Fast Start (llamado justo después en la activación): [comisiones-fast-start.md](comisiones-fast-start.md).

## 11. Dudas y riesgos encontrados

1. **La ruta manual de cálculo puede pagar un Builder en lugar del Member Bonus.** `CalculateSponsorBonusHandler.cs:80-82` busca `IsSponsorBonus && LevelNo = nivel` sin filtrar `CommissionCategoryId = 1` y con `FirstOrDefault` sin `OrderBy`. Con los datos actuales hay varios candidatos por nivel (Elite: 2, 34, 47-65). Las pruebas no lo detectan porque solo siembran el tipo de Member Bonus. Hoy la ruta no se usa en ningún flujo automático.
2. **La ruta manual de reverso revierte una sola ganancia cualquiera** del pedido (`ReverseSponsorBonusHandler.cs:69-73`, `FirstOrDefault` entre Member y Builder), no todas. La versión de SignupAPI sí las recorre todas.
3. **Tres maneras de aplicar promociones** (§6.2) con anclas distintas (`now` frente a `CreationDate`) y fórmulas distintas (`AmountPromo` frente a multiplicador). El resultado depende de qué vía escriba primero; con `AmountPromo` nulo el alta no paga y el barrido paga el estándar.
4. **Devoluciones y contracargos no revierten el bono**; tampoco la suspensión o terminación desde el admin. Solo la cancelación de membresía por el miembro o la programada (§1.3).
5. **La ventana de 14 días se cuenta desde `Orders.OrderDate`**, que es cuando se creó el pedido, no cuando se cobró. En cripto o Entrax la activación puede llegar días después, así que la ventana real del miembro es más corta. No verificado si es lo que el plan quiere.
6. **El reverso busca la suscripción de alta por `ChangeReason = New`** (`CancelMembershipHandler.cs:95-99`). No verifiqué si una subida o bajada de nivel dentro de los 14 días cambia `ChangeReason` o `LastOrderId` y deja el reverso sin encontrar el pedido.
7. **El barrido depende de que las renovaciones nunca queden en `Completed`** (§5). Es una suposición implícita, no una regla escrita en el código.
8. Comentarios desactualizados: `CalculateSponsorBonusHandler.cs:62` dice "Turbo=$80" y la descripción del tipo 3 en el seed habla de "combined $80"; la regla vigente paga $40 por un alta Turbo.
