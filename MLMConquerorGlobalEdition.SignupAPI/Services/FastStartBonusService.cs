using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Queries;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;

namespace MLMConquerorGlobalEdition.SignupAPI.Services;

/// <summary>
/// Fast Start Bonus al activar un alta. La regla vive en <see cref="FastStartReglas"/> (Repository) y es la misma
/// del barrido FastStartBonusSweepJob, del relleno manual del admin y del endpoint del motor.
/// </summary>
public class FastStartBonusService : IFastStartBonusService
{
    private readonly AppDbContext _db;

    public FastStartBonusService(AppDbContext db) => _db = db;

    public async Task ComputeAsync(
        string? sponsorMemberId,
        string newMemberId,
        string orderId,
        DateTime now,
        string createdBy,
        CancellationToken ct)
    {
        if (string.IsNullOrEmpty(sponsorMemberId)) return;

        // Solo un alta Elite/Turbo cuenta para el FSB.
        var membershipLevelId = await _db.GetHighestMembershipLevelIdAsync(orderId, ct);
        if (!FastStartReglas.NivelesQueCuentan.Contains(membershipLevelId)) return;

        // El miembro que se activa cuenta desde ahora: su suscripcion pasa a Active en esta misma transaccion y
        // todavia no esta guardada. Su alta, para la ventana y para la recompra de su parte retenida, es ahora.
        var perfil = await _db.MemberProfiles.AsNoTracking()
            .Where(m => m.MemberId == newMemberId)
            .Select(m => new { m.FirstName, m.LastName })
            .FirstOrDefaultAsync(ct);
        var nuevo = new FastStartReglas.Recluta(
            newMemberId, perfil?.FirstName ?? newMemberId, perfil?.LastName ?? string.Empty, now,
            [new FastStartReglas.Periodo(now, null)]);

        await FastStartReglas.CalcularPatrocinadorAsync(
            _db, sponsorMemberId, now, createdBy,
            pedidoDeOrigen: async pago => pago.R2.MemberId == newMemberId
                ? orderId
                : await FastStartReglas.UltimoPedidoAsync(_db, pago.R2.MemberId, ct)
                  ?? $"SIGNUP-{sponsorMemberId}-W{pago.Ventana}-{now:yyyyMMddHHmm}",
            nuevo: nuevo,
            ct: ct);
    }
}
