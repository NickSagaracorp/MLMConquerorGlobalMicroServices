using MediatR;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.AnnualFee;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;
using MLMConquerorGlobalEdition.Repository.Services.Teams;
using MLMConquerorGlobalEdition.CommissionEngine.DTOs;
using MLMConquerorGlobalEdition.CommissionEngine.Services;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateSponsorBonus;

public class CalculateSponsorBonusHandler
    : IRequestHandler<CalculateSponsorBonusCommand, Result<CalculationResultResponse>>
{
    private readonly AppDbContext _db;
    private readonly IDateTimeProvider _dateTime;
    private readonly ICurrentUserService _currentUser;

    public CalculateSponsorBonusHandler(
        AppDbContext db, IDateTimeProvider dateTime, ICurrentUserService currentUser)
    {
        _db = db;
        _dateTime = dateTime;
        _currentUser = currentUser;
    }

    public async Task<Result<CalculationResultResponse>> Handle(
        CalculateSponsorBonusCommand command, CancellationToken ct)
    {
        var now = _dateTime.Now;

        var order = await _db.Orders
            .AsNoTracking()
            .FirstOrDefaultAsync(o => o.Id == command.OrderId
                                   && o.MemberId == command.NewMemberId
                                   && o.Status == Domain.Entities.Orders.OrderStatus.Completed, ct);

        if (order is null)
            return Result<CalculationResultResponse>.Failure(
                "ORDER_NOT_FOUND",
                $"Completed order '{command.OrderId}' for member '{command.NewMemberId}' not found.");

        var member = await _db.MemberProfiles
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.MemberId == command.NewMemberId, ct);

        if (member is null)
            return Result<CalculationResultResponse>.Failure(
                "MEMBER_NOT_FOUND", $"Member '{command.NewMemberId}' not found.");

        // La misma regla que el alta y el barrido (BonoDePatrocinio): Member Bonus de categoria 1 del nivel del pedido
        // (nunca un Builder del mismo nivel), Builder diferencial por la linea del nodo vigente, promociones ancladas
        // en la fecha del pedido, y solo sobre el pedido de alta del miembro (no una renovacion).
        // La calificacion del Builder se arma aqui (el anfitrion del motor no la registra en el contenedor).
        var calificacion = new QualificationService(_db, _dateTime, new BillingStateAnnualFeeStatus(_db, _dateTime));
        var resultado = await BonoDePatrocinio.CalcularPedidoAsync(
            _db, calificacion, member.SponsorMemberId, command.NewMemberId, command.OrderId, order.TotalAmount,
            _currentUser.UserId ?? "system", now, comprobarQueEsAlta: true, ct);

        if (resultado.SinTipos)
            return Result<CalculationResultResponse>.Failure(
                "NO_SPONSOR_BONUS_TYPE",
                "No active sponsor bonus commission type configured for the order's membership level.");

        var omitidos = new List<string>();
        if (resultado.Omitido is not null) omitidos.Add(resultado.Omitido);
        else if (resultado.Creadas.Count == 0 && resultado.MemberBonusYaRegistrado)
            omitidos.Add($"Sponsor bonus for order '{command.OrderId}' already recorded.");

        if (resultado.Creadas.Count > 0)
            await _db.SaveChangesAsync(ct);

        return Result<CalculationResultResponse>.Success(new CalculationResultResponse
        {
            CommissionType        = "SponsorBonus",
            RecordsCreated        = resultado.Creadas.Count,
            TotalAmountCalculated = resultado.Creadas.Sum(e => e.Amount),
            PeriodDate            = now,
            SkippedReasons        = omitidos
        });
    }
}

