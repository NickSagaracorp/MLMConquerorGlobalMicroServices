using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Wallet;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Identity;
using MLMConquerorGlobalEdition.Repository.Services.Crypto;
using MLMConquerorGlobalEdition.Repository.Services.Funds;
using MLMConquerorGlobalEdition.Repository.Services.Signup;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SharedKernel.Billing;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;
using MLMConquerorGlobalEdition.SignupAPI.DTOs;
using MLMConquerorGlobalEdition.SignupAPI.Services;
using MLMConquerorGlobalEdition.SignupAPI.Services.Entrax;

namespace MLMConquerorGlobalEdition.SignupAPI.Features.Signups.Commands.CompleteSignup;

/// <summary>
/// Fase 3 del asistente de alta.
///
/// Con token esta fase activa al miembro y dispara las comisiones.
///
/// CON CÓDIGO DE DESCUENTO, NUNCA. No existe ningún sistema de códigos de descuento (ni entidad, ni
/// validación, ni pantalla que lo use): antes cualquier cadena de 4 a 32 caracteres activaba la membresía y
/// generaba comisiones gratis. Se rechaza siempre con DISCOUNT_CODES_DISABLED antes de leer nada. No hay
/// interruptor porque no hay nada que encender: cuando exista un sistema de códigos real, esta rama lo valida.
///
/// CON TARJETA NO SE COBRA NADA AQUÍ, y tampoco antes: la tokenización del navegador es simulada y el
/// gateway de tarjeta (SpreedlyCardGatewayService) es un stub. Esta rama solo guarda la tarjeta y activa,
/// así que activaría membresía y comisiones sin dinero. Por eso va detrás de Signup:CardEnabled
/// (<see cref="SignupCardPayments"/>), apagado por defecto y si falta: apagado, la tarjeta se rechaza con
/// CARD_PAYMENTS_DISABLED antes de leer el pedido —no activa, no guarda la tarjeta, no sube la captura ni
/// reclama el pedido, que sigue en Pending para pagar con otro método—. No se enciende en producción hasta
/// que haya cobro real con 3DS.
///
/// CON CRIPTO NO. El cobro llega por fuera —no hay pasarela integrada, es el diseño— y hasta que
/// alguien de la casa confirme que la transferencia entró, el alta queda registrada pero la
/// membresía no se activa y no se genera ni una comisión. Lo que sí ocurre igual es la
/// COLOCACIÓN: el nodo de genealogía se creó en la fase 1 y no se toca aquí, para que la
/// estructura del árbol no dependa de cuándo alguien se siente a aprobar.
///
/// La razón de no adelantar las comisiones la dio el dueño del producto: nadie cobra sobre dinero
/// no recibido, y si la transferencia nunca llega no hay comisiones que revertir.
///
/// CON TOKEN, el canje va bajo el candado de fondos del dueño del código (<see cref="IMemberFundsGate"/>,
/// el mismo con el que el BizCenter distribuye y transfiere): se lee el dueño sin seguimiento, se toma
/// su candado, el servicio de canje relee el código y comprueba que sigue siendo suyo, y activar,
/// guardar y confirmar ocurren dentro. Así un canje y una distribución simultáneos del mismo código
/// no se pisan. Si aun así el guardado choca con los tokens de concurrencia de <c>TokenTransaction</c>
/// (dueño y estado), el alta falla con TOKEN_NOT_VALID y no se guarda nada.
///
/// CON ENTRAX (rublos por SBP) pasa lo mismo que con cripto —pedido en Processing, miembro y
/// suscripción en Pending, usuario inactivo, ni una comisión— pero el cobro no lo confirma nadie de
/// la casa: lo liquida EntraxSignupSettlement cuando Entrax dice "paid". Aquí solo se emite el QR.
/// </summary>
public class CompleteSignupHandler : IRequestHandler<CompleteSignupCommand, Result<SignupResponse>>
{
    private readonly AppDbContext                 _db;
    private readonly IDateTimeProvider            _dateTime;
    private readonly IS3FileService               _s3;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IJwtService                  _jwtService;
    private readonly IEncryptionService           _encryption;
    private readonly ITokenRedemptionService      _tokenRedemption;
    private readonly ISignupActivationService     _activation;
    private readonly ICryptoDepositAddressReader  _cryptoAddresses;
    private readonly IMemberFundsGate             _gate;
    private readonly IEntraxSignupCheckout?       _entraxCheckout;
    private readonly ISignupOrderClaim            _orderClaim;
    private readonly ILectorDePagosDelAlta?       _pagosDelAlta;
    private readonly ISignupCardGateway?          _cardGateway;
    private readonly IErrorTrackingService?       _errorTracking;

    /// <summary>La tarjeta del alta está apagada (Signup.CardEnabled, admin): no se hizo nada. 400.</summary>
    public const string CardPaymentsDisabledCode = TokenPurchaseErrors.CardPaymentsDisabled;

    /// <summary>No hay sistema de códigos de descuento: el alta con DiscountCode no hace nada. 400.</summary>
    public const string DiscountCodesDisabledCode = "DISCOUNT_CODES_DISABLED";

    /// <summary>Un método que no está en la lista de admitidos (también uno fuera del enum). 400.</summary>
    public const string PaymentMethodNotSupportedCode = TokenPurchaseErrors.PaymentMethodNotSupported;

    /// <summary>El candado del dueño del token está ocupado: no se hizo nada y se puede repetir.</summary>
    public const string TokenBusyCode = "TOKEN_BUSY";

    /// <summary>
    /// Otro pago (un QR de Entrax tardío, una cripto) activó este alta entre la lectura y la activación:
    /// esta llamada no activa nada. 409.
    /// </summary>
    public const string SignupAlreadySettledCode = SignupOrderClaim.SignupAlreadySettledCode;

    /// <summary>
    /// El alta no está en Pending: se dice POR QUÉ en vez de un "no encontrada" que no ayuda.
    ///  - Completed: ya está pagada y activa (por un QR tardío, cripto, tarjeta o token) -> 409
    ///    SIGNUP_ALREADY_SETTLED; la pantalla manda a iniciar sesión.
    ///  - Con un pago de Entrax esperando (AwaitingPayment), con CUALQUIER método: 409
    ///    ENTRAX_QR_ALREADY_ACTIVE si su QR sigue vivo (o recién pedido), y ENTRAX_PAYMENT_CONFIRMING si
    ///    ya caducó pero el servidor aún no lo cerró (hasta unos 12 min). La pantalla no reintenta.
    ///  - Cualquier otro caso (no existe, no es el pedido de un alta, o cripto en proceso) sigue siendo
    ///    SIGNUP_NOT_FOUND: el 409 no puede servir para averiguar si un id de pedido cualquiera existe.
    /// </summary>
    private async Task<Result<SignupResponse>> ExplainMissingPendingOrderAsync(
        string signupId, PaymentMethodType method, DateTime now, CancellationToken ct)
    {
        var status = await SignupEnrollmentOrder.GetStatusAsync(_db, signupId, ct);

        if (status == OrderStatus.Completed)
            return Result<SignupResponse>.Failure(SignupAlreadySettledCode,
                "This signup is already paid and active. Please sign in.");

        if (status is not null)
        {
            var waiting = await _db.EntraxPayments.AsNoTracking()
                .Where(p => p.OrderId == signupId && p.Status == EntraxPaymentStatus.AwaitingPayment)
                .Select(p => p.ExpiresAt)
                .ToListAsync(ct);

            if (waiting.Count > 0)
                return waiting.Any(expires => expires is null || expires > now)
                    ? Result<SignupResponse>.Failure(EntraxSignupErrors.QrAlreadyActive,
                        "There is already an active QR for this signup in another window.")
                    : Result<SignupResponse>.Failure(EntraxSignupErrors.PaymentConfirming,
                        "An SBP payment for this signup is being confirmed; please wait a few minutes and try again");
        }

        return Result<SignupResponse>.Failure("SIGNUP_NOT_FOUND", "Pending signup not found.");
    }

    private async Task<Result<SignupResponse>> CardGatewayNotChargingAsync(string signupId)
    {
        if (_errorTracking is not null)
            await _errorTracking.TrackAsync(
                apiName: "SignupAPI",
                endpoint: $"POST api/v1/signups/{signupId}/complete",
                codeSection: nameof(CompleteSignupHandler),
                errorCode: SignupCardPayments.GatewayNotChargingCode,
                exception: new InvalidOperationException(
                    "Signup.CardEnabled is on in the admin but the signup card gateway does not charge (stub). The card signup was rejected."),
                httpStatusCode: StatusCodes.Status503ServiceUnavailable,
                ct: CancellationToken.None);
        return Result<SignupResponse>.Failure(SignupCardPayments.GatewayNotChargingCode,
            "Card payments are not available right now. Please choose another payment method.");
    }

    private const string TokenNotValidMessage = "This token is not valid for this signup.";

    public CompleteSignupHandler(
        AppDbContext db,
        IDateTimeProvider dateTime,
        IS3FileService s3,
        UserManager<ApplicationUser> userManager,
        IJwtService jwtService,
        IEncryptionService encryption,
        ITokenRedemptionService tokenRedemption,
        ISignupActivationService activation,
        ICryptoDepositAddressReader cryptoAddresses,
        IMemberFundsGate gate,
        // Opcional a propósito: sin él (pruebas antiguas, o Entrax sin registrar) el método no está
        // disponible y el alta lo rechaza con ENTRAX_NOT_AVAILABLE. El contenedor lo inyecta.
        IEntraxSignupCheckout? entraxCheckout = null,
        // Opcional por lo mismo; el contenedor inyecta SignupOrderClaim.
        ISignupOrderClaim? orderClaim = null,
        // Los interruptores del admin (tarjeta, Entrax). Sin él, todo apagado (falla cerrada). El contenedor
        // inyecta LectorDePagosDelAlta.
        ILectorDePagosDelAlta? pagosDelAlta = null,
        // Sin pasarela, la tarjeta no cobra: el alta con tarjeta falla cerrada aunque el interruptor esté
        // encendido. El contenedor inyecta la registrada (hoy StubSignupCardGateway, que no cobra).
        ISignupCardGateway? cardGateway = null,
        // Para dejar en ErrorLogs el intento de alta con tarjeta sin pasarela que cobre.
        IErrorTrackingService? errorTracking = null)
    {
        _db              = db;
        _dateTime        = dateTime;
        _s3              = s3;
        _userManager     = userManager;
        _jwtService      = jwtService;
        _encryption      = encryption;
        _tokenRedemption = tokenRedemption;
        _activation      = activation;
        _cryptoAddresses = cryptoAddresses;
        _gate            = gate;
        _entraxCheckout  = entraxCheckout;
        _orderClaim      = orderClaim ?? new SignupOrderClaim(db);
        _pagosDelAlta    = pagosDelAlta;
        _cardGateway     = cardGateway;
        _errorTracking   = errorTracking;
    }

    public async Task<Result<SignupResponse>> Handle(CompleteSignupCommand command, CancellationToken ct)
    {
        var req = command.Request;
        var now = _dateTime.Now;

        // LISTA DE ADMITIDOS, antes de leer nada (ni pedido, ni captura, ni reclamo). Lo que no está aquí no
        // llega a la rama que activa: un método nuevo, o un número fuera del enum, no puede activar sin que
        // alguien decida cómo cobra.
        //  - Token, Crypto y Entrax: cada uno tiene su cobro o su espera más abajo.
        //  - CreditCard: solo con Signup.CardEnabled (admin). Apagada, no se activa, no se guarda la tarjeta, no se
        //    sube la captura y el pedido no se reclama. (Sin el cuerpo creditCard la petición ni llega aquí: la
        //    validación del modelo la rechaza antes con su 400.)
        //  - DiscountCode: no existe sistema de códigos que validar; nunca paga nada.
        var interruptores = req.PaymentMethod == PaymentMethodType.CreditCard && _pagosDelAlta is not null
            ? await _pagosDelAlta.LeerAsync(ct)
            : InterruptoresDePagoDelAlta.Apagados;
        var methodRejection = req.PaymentMethod switch
        {
            PaymentMethodType.Token or PaymentMethodType.Crypto or PaymentMethodType.Entrax => null,
            PaymentMethodType.CreditCard when SignupCardPayments.IsUsable(interruptores.Tarjeta, _cardGateway) => null,
            // Encendida pero sin pasarela que cobre (el stub de hoy): falla cerrada y queda en ErrorLogs.
            // Nunca se activa una membresía sin cobro.
            PaymentMethodType.CreditCard when interruptores.Tarjeta => await CardGatewayNotChargingAsync(command.SignupId),
            PaymentMethodType.CreditCard => Result<SignupResponse>.Failure(CardPaymentsDisabledCode,
                "Card payments are not available right now. Please choose another payment method."),
            PaymentMethodType.DiscountCode => Result<SignupResponse>.Failure(DiscountCodesDisabledCode,
                "Discount codes are not available. Please choose another payment method."),
            _ => Result<SignupResponse>.Failure(PaymentMethodNotSupportedCode,
                "Payment method not supported. Please choose another payment method.")
        };
        if (methodRejection is not null)
            return methodRejection;

        // La moneda se valida contra las direcciones configuradas ANTES de tocar nada, igual que
        // Billing en la compra de tokens: aceptar un alta en una moneda sin dirección deja al
        // aspirante sin saber a dónde pagar y a tesorería con un cobro imposible de conciliar.
        string? cryptoCurrency = null;
        if (req.PaymentMethod == PaymentMethodType.Crypto)
        {
            cryptoCurrency = req.CryptoCurrency?.Trim().ToUpperInvariant();
            if (cryptoCurrency is null || !TokenPurchaseRules.CryptoCurrencies.Contains(cryptoCurrency))
                return Result<SignupResponse>.Failure(TokenPurchaseErrors.CryptoCurrencyNotSupported,
                    $"Supported currencies: {string.Join(", ", TokenPurchaseRules.CryptoCurrencies)}.");

            var configured = await _cryptoAddresses.GetConfiguredAsync(ct);
            if (!configured.Any(c => c.Currency == cryptoCurrency))
                return Result<SignupResponse>.Failure(TokenPurchaseErrors.CryptoAddressNotConfigured,
                    $"Payments in {cryptoCurrency} are not available right now.");
        }

        var order = await _db.Orders
            .FirstOrDefaultAsync(o => o.Id == command.SignupId && o.Status == OrderStatus.Pending, ct);

        if (order is null)
            return await ExplainMissingPendingOrderAsync(command.SignupId, req.PaymentMethod, now, ct);

        var productsExistInCatalog = await _db.Products
            .AnyAsync(p => p.IsActive && !p.IsDeleted, ct);

        var hasProducts = await _db.OrderDetails
            .AnyAsync(d => d.OrderId == order.Id, ct);

        if (productsExistInCatalog && !hasProducts)
            return Result<SignupResponse>.Failure(
                "NO_PRODUCTS_SELECTED", "Please select at least one product before completing signup.");

        var member = await _db.MemberProfiles
            .FirstOrDefaultAsync(m => m.MemberId == order.MemberId, ct);

        if (member is null)
            return Result<SignupResponse>.Failure("MEMBER_NOT_FOUND", "Associated member not found.");

        var subscription = await _db.MembershipSubscriptions
            .FirstOrDefaultAsync(
                s => s.MemberId == member.MemberId && s.SubscriptionStatus == MembershipStatus.Pending, ct);

        if (subscription is null)
            return Result<SignupResponse>.Failure("SUBSCRIPTION_NOT_FOUND", "Pending subscription not found.");

        var appUser = await _userManager.FindByEmailAsync(member.Email);
        if (appUser is null || appUser.IsActive)
            return Result<SignupResponse>.Failure(
                "USER_NOT_FOUND", "Pending user account not found for this signup.");

        // Rublos por SBP solo donde está encendido y para el país del aspirante (MemberProfile.Country,
        // ISO2). Se comprueba aquí aunque la pantalla ya esconda la pestaña.
        if (req.PaymentMethod == PaymentMethodType.Entrax
            && (_entraxCheckout is null || !await _entraxCheckout.IsOfferedForAsync(member.Country, ct)))
            return Result<SignupResponse>.Failure(EntraxSignupErrors.NotAvailable,
                "Payment in rubles (SBP) is not available for your country.");

        // La captura se sube ANTES del canje: es red hacia S3 y no debe ir dentro del candado del dueño
        // del token. Si luego el canje falla, el objeto queda huérfano en S3 (el pedido no se guarda).
        if (!string.IsNullOrEmpty(req.CheckoutScreenshotBase64))
        {
            var screenshotBytes = Convert.FromBase64String(req.CheckoutScreenshotBase64);
            var extension = req.CheckoutScreenshotContentType.Contains("png") ? "png" : "jpg";
            var s3Key = $"signups/screenshots/{member.MemberId}_{now:yyyyMMddHHmmss}.{extension}";

            using var stream = new MemoryStream(screenshotBytes);
            order.CheckoutScreenshotUrl = await _s3.UploadAsync(
                s3Key, stream, req.CheckoutScreenshotContentType, ct);
        }

        IDbContextTransaction? tokenLock = null;
        try
        {
            // Token-based payment: validate, then consume the token instance.
            // Token always covers the full order amount — no other payment processing happens.
            if (req.PaymentMethod == PaymentMethodType.Token)
            {
                // El dueño guardado, sin seguimiento: nombra el candado (member-funds:{id}). El servicio de
                // canje relee el código ya bajo el candado y comprueba que sigue siendo de este dueño.
                var code = (req.TokenCode ?? string.Empty).Trim().ToUpperInvariant();
                var owner = code.Length == 0
                    ? null
                    : await _db.TokenTransactions.AsNoTracking()
                        .Where(t => t.ReferenceId == code)
                        .Select(t => t.MemberId)
                        .FirstOrDefaultAsync(ct);

                if (owner is not null)
                {
                    try
                    {
                        tokenLock = await _gate.EnterAsync(owner, ct);
                    }
                    catch (MemberFundsBusyException)
                    {
                        return Result<SignupResponse>.Failure(TokenBusyCode,
                            "This token is being used in another operation. Please try again in a moment.");
                    }
                }

                // Selected products on the pending order — the validator needs this to enforce
                // that the user can only pick products covered by the TokenType.
                var selectedProductIds = await _db.OrderDetails
                    .AsNoTracking()
                    .Where(od => od.OrderId == order.Id)
                    .Select(od => od.ProductId)
                    .ToListAsync(ct);

                // Sin dueño (código inexistente) el servicio devuelve TOKEN_NOT_VALID.
                var redemption = await _tokenRedemption.RedeemForSignupAsync(
                    tokenCode:             req.TokenCode ?? string.Empty,
                    newMemberId:           member.MemberId,
                    orderId:               order.Id,
                    selectedProductIds:    selectedProductIds,
                    expectedOwnerMemberId: owner,
                    now:                   now,
                    ct:                    ct);

                if (!redemption.IsSuccess)
                    return Result<SignupResponse>.Failure(redemption.ErrorCode!, redemption.Error!);
            }

            if (req.PaymentMethod == PaymentMethodType.CreditCard && req.CreditCard is not null)
            {
                var cc = req.CreditCard;

                // El cobro del total del pedido, ANTES de guardar la tarjeta y de activar. Rechazado: no se
                // toca nada y el pedido sigue en Pending. (Solo se llega aquí con una pasarela que cobra.)
                var charge = await _cardGateway!.ChargeAsync(order.Id, order.TotalAmount, cc, ct);
                if (!charge.Approved)
                    return Result<SignupResponse>.Failure(SignupCardPayments.CardDeclinedCode,
                        "Your card was declined. Please try another card or payment method.");

                await _db.CreditCards.AddAsync(new MemberCreditCard
                {
                    MemberId         = member.MemberId,
                    Last4            = cc.Last4,
                    First6           = cc.First6,
                    MaskedCardNumber = BuildMaskedCardNumber(cc.First6, cc.Last4),
                    CardBrand        = cc.CardBrand,
                    EncryptedExpiry  = _encryption.Encrypt($"{cc.ExpiryMonth:00}/{cc.ExpiryYear:0000}"),
                    EncryptedCvv     = null, // signup flow does not capture CVV — gateway already tokenized
                    Gateway          = cc.Gateway,
                    GatewayToken     = cc.GatewayToken,
                    CardToken        = cc.CardToken,
                    IsDefault        = true,
                    IsExpired        = false,
                    CreatedBy        = member.Email,
                    CreationDate     = now,
                    LastUpdateDate   = now
                }, ct);
            }

            var totalQualPoints = await _db.OrderDetails
                .AsNoTracking()
                .Where(od => od.OrderId == order.Id)
                .Join(_db.Products.AsNoTracking(), od => od.ProductId, p => p.Id, (od, p) => p.QualificationPoins)
                .SumAsync(ct);

            // Los puntos del producto cuentan solo mientras la membresia esta
            // activa. La fila nace a 0 y, al activarse la suscripcion, MembershipPointsDeltas (interceptor) suma los
            // puntos del producto a PersonalPoints, a EnrollmentPoints del propio y de su linea de patrocinio y a las
            // piernas del binario. Antes se sembraban aqui los puntos del pedido, tambien en altas aun sin pagar.
            //
            // Sprint-15 Bug A: the new leaf's own stat row never races (member just created)
            // so we can still use AddAsync here. Ancestor rows DO race — see below.
            //
            // Un alta que volvió a Pending (QR de Entrax fallido o caducado) se completa otra vez: la
            // fila ya existe del primer intento y no se duplica.
            if (!await _db.MemberStatistics.AnyAsync(s => s.MemberId == member.MemberId, ct))
            {
                await _db.MemberStatistics.AddAsync(new MemberStatisticEntity
                {
                    MemberId         = member.MemberId,
                    PersonalPoints   = 0,
                    EnrollmentPoints = 0,
                    CreatedBy        = member.Email,
                    CreationDate     = now
                }, ct);
            }

            if (req.PaymentMethod == PaymentMethodType.Entrax)
            {
                // StartAsync reserva el pedido (Processing), guarda —también la fila de estadísticas de
                // arriba— y pide el QR. Si Entrax falla, deja el pedido en Pending para reintentar.
                var started = await _entraxCheckout!.StartAsync(order, member, now, ct);
                if (!started.IsSuccess)
                    return Result<SignupResponse>.Failure(started.ErrorCode!, started.Error!);

                return Result<SignupResponse>.Success(new SignupResponse
                {
                    SignupId   = order.Id,
                    MemberId   = member.MemberId,
                    Email      = member.Email,
                    MemberType = member.MemberType.ToString(),
                    EnrollDate = member.EnrollDate,
                    Entrax     = started.Value
                });
            }

            if (req.PaymentMethod == PaymentMethodType.Crypto)
            {
                // El pedido queda EN PROCESO, no completado: el dinero está anunciado pero no
                // recibido. Y es lo que impide que esta misma llamada se repita —CompleteSignup solo
                // encuentra pedidos en Pending— y que la herramienta de altas zombis
                // (AdminSignupsController.RetryComplete, que también filtra por Pending) active por
                // detrás un alta que está esperando cobro.
                order.Status         = OrderStatus.Processing;
                order.LastUpdateDate = now;
                order.LastUpdateBy   = member.Email;

                // El miembro se queda en Pending, que es donde lo dejó la fase 1. Pending, y no
                // Inactive, porque en esta base Inactive significa "estuvo activo y dejó de estarlo":
                // lo escriben CancelMembershipHandler y ProcessScheduledCancellationsJob al dar de
                // baja. Pending significa "dado de alta, todavía no activado", que es exactamente
                // esto. Marcarlo Inactive lo contaría como bajas en GetMemberStatsHandler y en el
                // panel del CEO, y ensuciaría la métrica de cancelaciones con gente que nunca llegó
                // a entrar. La suscripción, por lo mismo, sigue en MembershipStatus.Pending.
                member.LastUpdateDate = now;
                member.LastUpdateBy   = member.Email;

                await _db.CryptoPaymentConfirmations.AddAsync(new CryptoPaymentConfirmation
                {
                    OrderId        = order.Id,
                    MemberId       = member.MemberId,
                    MemberEmail    = member.Email,
                    CryptoCurrency = cryptoCurrency!,
                    AmountDue      = order.TotalAmount,
                    Status         = CryptoPaymentConfirmationStatus.AwaitingPayment,
                    // CryptoTransactionId se queda a null a propósito: el identificador de la
                    // transferencia lo captura quien confirma el cobro, no el aspirante.
                    CreatedBy      = member.Email,
                    CreationDate   = now,
                    LastUpdateDate = now
                }, ct);

                await _db.SaveChangesAsync(ct);

                // Ni IsActive ni EmailConfirmed ni tokens: la cuenta no puede entrar al portal hasta
                // que el cobro esté confirmado. LoginHandler rechaza a los usuarios con IsActive=false.
                return Result<SignupResponse>.Success(new SignupResponse
                {
                    SignupId   = order.Id,
                    MemberId   = member.MemberId,
                    Email      = member.Email,
                    MemberType = member.MemberType.ToString(),
                    EnrollDate = member.EnrollDate
                });
            }

            // Activar puede guardar por su cuenta (el alta en la facturación recurrente): por eso el choque de
            // concurrencia se recoge de las dos llamadas. Con token, todo va en la transacción del candado y
            // se deshace al soltarla; sin token se abre una aquí, porque el pedido se reclama dentro.
            var ownTx = tokenLock is null && _db.Database.IsRelational()
                ? await _db.Database.BeginTransactionAsync(ct)
                : null;
            try
            {
                // El pedido pasa de Pending a Completed de forma atómica ANTES de activar: si un pago de
                // Entrax tardío o la cripto lo activó entre la lectura y aquí, esta llamada no activa nada
                // (y la transacción se deshace al soltarla, con el canje del token si lo hubo).
                if (!await _orderClaim.TryCompleteFromPendingAsync(order, now, member.Email, ct))
                {
                    _db.ChangeTracker.Clear();
                    return Result<SignupResponse>.Failure(SignupAlreadySettledCode,
                        "This signup was already completed with another payment.");
                }

                await _activation.ActivateAsync(
                    order, member, subscription, totalQualPoints, now, member.Email, ct);

                await _db.SaveChangesAsync(ct);

                if (ownTx is not null)
                    await ownTx.CommitAsync(ct);
            }
            catch (DbUpdateConcurrencyException) when (req.PaymentMethod == PaymentMethodType.Token)
            {
                // Otro proceso canjeó o movió el código entre la lectura y el guardado.
                _db.ChangeTracker.Clear();
                return Result<SignupResponse>.Failure("TOKEN_NOT_VALID", TokenNotValidMessage);
            }
            finally
            {
                if (ownTx is not null)
                    await ownTx.DisposeAsync();
            }

            if (tokenLock is not null)
                await tokenLock.CommitAsync(ct);
        }
        finally
        {
            // Sin confirmar, soltar la transacción la deshace (y suelta el candado).
            if (tokenLock is not null)
                await tokenLock.DisposeAsync();
        }

        appUser.IsActive       = true;
        appUser.EmailConfirmed = true;

        var role         = member.MemberType == MemberType.Ambassador ? "Ambassador" : "Member";
        var accessToken  = _jwtService.GenerateAccessToken(appUser.Id, member.MemberId, member.Email, [role]);
        var refreshToken = _jwtService.GenerateRefreshToken();

        appUser.RefreshToken       = HashToken(refreshToken);
        appUser.RefreshTokenExpiry = now.Add(_jwtService.RefreshTokenExpiry);
        await _userManager.UpdateAsync(appUser);

        return Result<SignupResponse>.Success(new SignupResponse
        {
            SignupId     = order.Id,
            MemberId     = member.MemberId,
            Email        = member.Email,
            MemberType   = member.MemberType.ToString(),
            EnrollDate   = member.EnrollDate,
            AccessToken  = accessToken,
            RefreshToken = refreshToken,
            TokenExpiry  = now.Add(_jwtService.AccessTokenExpiry)
        });
    }

    private static string BuildMaskedCardNumber(string first6, string last4)
        => string.IsNullOrEmpty(first6) || string.IsNullOrEmpty(last4)
            ? $"******{last4}"
            : $"{first6}******{last4}";

    private static string HashToken(string value)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(value));
        return Convert.ToBase64String(bytes);
    }
}
