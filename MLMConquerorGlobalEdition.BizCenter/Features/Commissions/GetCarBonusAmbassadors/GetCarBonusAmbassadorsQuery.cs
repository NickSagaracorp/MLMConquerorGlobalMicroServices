using MediatR;
using MLMConquerorGlobalEdition.BizCenter.DTOs.Commissions;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.BizCenter.Features.Commissions.GetCarBonusAmbassadors;

/// <summary>El equipo que suma al Car en el mes de <paramref name="Month"/> (null = el mes en curso).</summary>
public record GetCarBonusAmbassadorsQuery(DateTime? Month = null)
    : IRequest<Result<List<CarBonusAmbassadorDto>>>;
