using MediatR;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Rank;
using MLMConquerorGlobalEdition.RankEngine.DTOs;
using MLMConquerorGlobalEdition.RankEngine.Mappings;
using MLMConquerorGlobalEdition.RankEngine.Services;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Ranks;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.RankEngine.Features.GetRankProgress;

/// <summary>
/// Barra de progreso de rango. Usa la MISMA regla que la evaluacion y el residual: la foto de
/// <see cref="IRankQualificationService"/> (puerta universal, piernas con su tope, ramas con su tope, PersonalPoints de
/// MemberStatistics), el rango actual de <see cref="RangoActual.Evaluar"/> y el que persigue de
/// <see cref="RangoActual.Persigue"/>. Antes contaba el Dual Team como «pierna menor × 2», el Enrollment Team sin tope
/// por rama, los puntos personales con todos los pedidos completados, y medía contra el siguiente del rango de por vida:
/// podia marcar 100 % sin calificar o al reves.
/// </summary>
public class GetRankProgressHandler : IRequestHandler<GetRankProgressQuery, Result<RankProgressResponse>>
{
    private readonly AppDbContext _db;
    private readonly IDateTimeProvider _dateTime;
    private readonly IRankQualificationService _qualification;

    public GetRankProgressHandler(AppDbContext db, IDateTimeProvider dateTime, IRankQualificationService qualification)
    {
        _db = db;
        _dateTime = dateTime;
        _qualification = qualification;
    }

    public async Task<Result<RankProgressResponse>> Handle(GetRankProgressQuery request, CancellationToken ct)
    {
        var exists = await _db.MemberProfiles.AsNoTracking().AnyAsync(m => m.MemberId == request.MemberId, ct);
        if (!exists)
            return Result<RankProgressResponse>.Failure("MEMBER_NOT_FOUND", $"Member '{request.MemberId}' not found.");

        // Rango de por vida (mayor SortOrder del historial, sin borrados), como EvaluateRankHandler.
        var lifetime = await _db.MemberRankHistories
            .AsNoTracking()
            .Include(h => h.RankDefinition)
            .Where(h => h.MemberId == request.MemberId && !h.IsDeleted)
            .OrderByDescending(h => h.RankDefinition!.SortOrder)
            .Select(h => h.RankDefinition)
            .FirstOrDefaultAsync(ct);

        var definitions = await _db.RankDefinitions
            .AsNoTracking()
            .Include(r => r.Requirements)
            .Where(r => r.Status == RankDefinitionStatus.Active)
            .ToDictionaryAsync(r => r.Id, ct);

        var rangos = await RangoActual.RangosAsync(_db, ct);
        var foto = await _qualification.GetQualificationInputsAsync(request.MemberId, ct);

        var actual = RangoActual.Evaluar(foto, rangos)?.Rango;
        var persigue = RangoActual.Persigue(actual, rangos);
        // En el tope el rango que persigue es el mismo: no queda siguiente que medir.
        var objetivo = persigue is not null && persigue.Id != actual?.Id ? persigue : null;

        var metrics = await ComputeMetricsAsync(request.MemberId, foto, (objetivo ?? actual)?.Requirement, ct);

        return Result<RankProgressResponse>.Success(new RankProgressResponse
        {
            MemberId = request.MemberId,
            CurrentRank = Respuesta(actual, definitions),
            NextRank = Respuesta(objetivo, definitions),
            LifetimeRank = lifetime is not null ? RankEngineMappingExtensions.ToResponse(lifetime) : null,
            CurrentMetrics = metrics,
            ProgressToNextRank = objetivo is null ? null : ComputeProgress(foto, objetivo.Requirement),
            EvaluatedAt = _dateTime.Now
        });
    }

    private static RankDefinitionResponse? Respuesta(RangoEvaluable? rango, IReadOnlyDictionary<int, RankDefinition> definitions)
        => rango is not null && definitions.TryGetValue(rango.Id, out var d) ? RankEngineMappingExtensions.ToResponse(d) : null;

    /// <summary>
    /// Las metricas de la foto. Los puntos que cuentan (Dual Team y Enrollment Team con sus topes) son los del requisito
    /// <paramref name="medidoContra"/> (el rango que persigue, o el actual en el tope); sin rangos, los brutos.
    /// </summary>
    internal async Task<RankMetricsResponse> ComputeMetricsAsync(
        string memberId, RankQualificationInputs foto, RankRequirement? medidoContra, CancellationToken ct)
    {
        var rawEt = foto.EnrollmentBranches.Sum(b => b.BranchPoints);
        var eligibleDt = medidoContra is null ? foto.LeftLegPoints + foto.RightLegPoints
            : RankCaps.EligibleDualTeam(medidoContra, foto.LeftLegPoints, foto.RightLegPoints);
        var eligibleEt = medidoContra is null ? rawEt : RankCaps.EligibleEnrollmentTeam(medidoContra, foto.EnrollmentBranches);

        // Contadores informativos que mantienen las colas: O(1).
        var enrollmentQualifiedCount = await _db.MemberStatistics.AsNoTracking()
            .Where(s => s.MemberId == memberId).OrderBy(s => s.Id)
            .Select(s => s.EnrollmentQualifiedTeamMembers).FirstOrDefaultAsync(ct);
        var dual = await _db.DualTeamTree.AsNoTracking()
            .Where(d => d.MemberId == memberId && !d.IsDeleted)
            .Select(d => new { d.LeftLegQualified, d.RightLegQualified })
            .FirstOrDefaultAsync(ct);

        return new RankMetricsResponse
        {
            PersonalPoints = foto.PersonalPoints,
            TotalTeamPoints = foto.LeftLegPoints + foto.RightLegPoints,
            LeftLegPoints = foto.LeftLegPoints,
            RightLegPoints = foto.RightLegPoints,
            QualifyingTeamPoints = eligibleDt,
            EnrollmentTeamPoints = rawEt,
            QualifyingEnrollmentTeamPoints = eligibleEt,
            PersonalCustomerPoints = foto.PersonalCustomerPoints,
            MeetsGate = foto.MeetsGate,
            PlacementQualifiedTeamMembers = dual is null ? 0 : dual.LeftLegQualified + dual.RightLegQualified,
            EnrollmentQualifiedTeamMembers = enrollmentQualifiedCount,
            SponsoredMembers = foto.SponsoredMembersCount,
            ExternalMembers = foto.ExternalMembersCount,
            SalesVolume = foto.SalesVolume
        };
    }

    /// <summary>
    /// Avance hacia <paramref name="req"/> con la evaluacion de la regla unica: cada eje con lo elegible (topes por pierna
    /// y rama), la puerta universal por el mejor de sus dos caminos y el total como promedio de los ejes activos mas la
    /// puerta. El total llega a 100 % solo si el miembro califica.
    /// </summary>
    internal static RankThresholdProgress ComputeProgress(RankQualificationInputs foto, RankRequirement req)
    {
        static double Pct(double actual, double threshold)
            => threshold <= 0 ? 100.0 : Math.Min(100.0, actual / threshold * 100.0);

        var r = RankQualificationService.Evaluate(foto, req);

        var pp = Pct(foto.PersonalPoints, req.PersonalPoints);
        var dt = Pct(r.EligibleDualTeamPoints, req.TeamPoints);
        var et = Pct(r.EligibleEnrollmentTeamPoints, req.EnrollmentTeam);
        var sponsored = Pct(foto.SponsoredMembersCount, foto.GateMinSponsoredMembers);
        var external = Pct(foto.ExternalMembersCount, req.ExternalMembers);
        var sales = Pct((double)foto.SalesVolume, (double)req.SalesVolume);

        // Puerta: (patrocinados y PCP con patrocinados) o PCP sin patrocinados; avanza por el camino mas adelantado.
        var gate = foto.MeetsGate ? 100.0 : Math.Min(99.99, Math.Max(
            Math.Min(sponsored, Pct(foto.PersonalCustomerPoints, foto.GateMinPersonalPointsWithSponsors)),
            Pct(foto.PersonalCustomerPoints, foto.GateMinPersonalPointsWithoutSponsors)));

        var active = new List<double> { gate };
        if (req.PersonalPoints > 0) active.Add(pp);
        if (req.TeamPoints > 0) active.Add(dt);
        if (req.EnrollmentTeam > 0) active.Add(et);
        if (req.ExternalMembers > 0) active.Add(external);
        if (req.SalesVolume > 0) active.Add(sales);

        var overall = active.Average();
        if (!r.Qualifies) overall = Math.Min(overall, 99.99);

        return new RankThresholdProgress
        {
            PersonalPointsPercent = Math.Round(pp, 2),
            TeamPointsPercent = Math.Round(dt, 2),
            EnrollmentTeamPercent = Math.Round(et, 2),
            SponsoredMembersPercent = Math.Round(sponsored, 2),
            ExternalMembersPercent = Math.Round(external, 2),
            SalesVolumePercent = Math.Round(sales, 2),
            GatePercent = Math.Round(gate, 2),
            Qualifies = r.Qualifies,
            OverallPercent = r.Qualifies ? 100.0 : Math.Round(overall, 2, MidpointRounding.ToZero)
        };
    }
}
