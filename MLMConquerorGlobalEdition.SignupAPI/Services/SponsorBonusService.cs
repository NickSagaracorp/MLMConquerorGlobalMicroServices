using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;
using MLMConquerorGlobalEdition.Repository.Services.Teams;

namespace MLMConquerorGlobalEdition.SignupAPI.Services;

public class SponsorBonusService : ISponsorBonusService
{
    private readonly AppDbContext _db;
    private readonly IQualificationService _qualification;

    public SponsorBonusService(AppDbContext db, IQualificationService qualification)
    {
        _db = db;
        _qualification = qualification;
    }

    /// <summary>
    /// Member Bonus y Builder Bonus del alta. La regla vive en <see cref="BonoDePatrocinio"/> (Repository) y es la
    /// misma del barrido BuilderBonusSweepJob y de la ruta manual del motor: tipo por categoria y nivel, promociones
    /// ancladas en la fecha del pedido y Builder diferencial por la linea del nodo vigente.
    /// </summary>
    public async Task ComputeAsync(
        string? sponsorMemberId,
        string newMemberId,
        string orderId,
        decimal orderTotal,
        string createdBy,
        DateTime now,
        CancellationToken ct)
        => await BonoDePatrocinio.CalcularPedidoAsync(
            _db, _qualification, sponsorMemberId, newMemberId, orderId, orderTotal, createdBy, now,
            comprobarQueEsAlta: false, ct);

    /// <summary>
    /// Revierte todas las comisiones del alta (Member, Builder de todos los niveles, Fast Start y Boost) con la logica
    /// unica de <see cref="SignupCommissionReversal"/>. No mira la ventana de 14 dias (la decide quien llama). No guarda.
    /// </summary>
    public Task TryReverseAsync(
        string cancelledMemberId,
        string signupOrderId,
        string? reason,
        DateTime now,
        string actorId,
        CancellationToken ct)
        => new SignupCommissionReversal(_db).ReverseOrderAsync(cancelledMemberId, signupOrderId, reason, now, actorId, ct);
}
