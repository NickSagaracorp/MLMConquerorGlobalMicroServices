using MediatR;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.CommissionEngine.DTOs;
using MLMConquerorGlobalEdition.CommissionEngine.Services;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateMatchingBonus;

/// <summary>
/// Matching Bonus: al patrocinador directo le paga un porcentaje de lo que ganaron sus inscritos en el
/// periodo sobre la comision base (<see cref="CommissionType.ResidualOverCommissionType"/>).
/// No es parte del plan actual: esta programado pero apagado. Solo corre con
/// <c>Commissions:MatchingBonus:Enabled = true</c>; si no, termina sin hacer nada (ni el job ni el endpoint).
/// Si la comision base es un residual diario, lo lee de <c>DailyResidualEarnings</c> (donde escribe el
/// residual hoy); cualquier otra base, de <c>CommissionEarnings</c> por PeriodDate.
/// </summary>
public class CalculateMatchingBonusHandler
    : IRequestHandler<CalculateMatchingBonusCommand, Result<CalculationResultResponse>>
{
    public const string EnabledKey = "Commissions:MatchingBonus:Enabled";

    private readonly AppDbContext _db;
    private readonly IDateTimeProvider _dateTime;
    private readonly ICurrentUserService _currentUser;
    private readonly IConfiguration _config;

    public CalculateMatchingBonusHandler(
        AppDbContext db, IDateTimeProvider dateTime, ICurrentUserService currentUser, IConfiguration config)
    {
        _db = db;
        _dateTime = dateTime;
        _currentUser = currentUser;
        _config = config;
    }

    public async Task<Result<CalculationResultResponse>> Handle(
        CalculateMatchingBonusCommand command, CancellationToken ct)
    {
        var now = _dateTime.Now;
        var periodDate = (command.PeriodDate ?? now).Date;
        var dayEnd = periodDate.AddDays(1);

        if (!_config.GetValue(EnabledKey, false))
            return Result<CalculationResultResponse>.Success(new CalculationResultResponse
            {
                CommissionType = "MatchingBonus",
                PeriodDate = periodDate,
                SkippedReasons = [$"Matching Bonus apagado ({EnabledKey} = false)."]
            });

        // Matching bonus types: ResidualBased + ResidualOverCommissionType > 0
        var matchingTypes = await _db.CommissionTypes
            .AsNoTracking()
            .Where(t => t.IsActive && t.ResidualBased && t.ResidualOverCommissionType > 0)
            .ToListAsync(ct);

        if (matchingTypes.Count == 0)
            return Result<CalculationResultResponse>.Failure(
                "NO_MATCHING_TYPES", "No active Matching Bonus commission types configured.");

        var matchingIds = matchingTypes.Select(t => t.Id).ToList();
        var alreadyRan = await _db.CommissionEarnings
            .AnyAsync(e => matchingIds.Contains(e.CommissionTypeId)
                        && e.PeriodDate >= periodDate && e.PeriodDate < dayEnd, ct);

        if (alreadyRan)
            return Result<CalculationResultResponse>.Failure(
                "ALREADY_CALCULATED",
                $"Matching Bonus for period {periodDate:yyyy-MM-dd} was already calculated.");

        // Las bases que son residual diario (el residual ya no escribe en CommissionEarnings).
        var baseIds = matchingTypes.Select(t => t.ResidualOverCommissionType).Distinct().ToList();
        var dailyResidualBases = (await _db.CommissionTypes.AsNoTracking()
                .Where(t => baseIds.Contains(t.Id) && t.ResidualBased && !t.IsPaidOnSignup)
                .Select(t => t.Id)
                .ToListAsync(ct))
            .ToHashSet();

        var skipped = new List<string>();
        var earnings = new List<CommissionEarning>();

        foreach (var matchType in matchingTypes)
        {
            // Total por patrocinador directo, agrupado en la base: una consulta, sin IN de miembros.
            var porPatrocinador = dailyResidualBases.Contains(matchType.ResidualOverCommissionType)
                ? from e in _db.DailyResidualEarnings.AsNoTracking()
                  where e.EarnedDate >= periodDate && e.EarnedDate < dayEnd
                     && e.Status != CommissionEarningStatus.Cancelled
                  join m in _db.MemberProfiles.AsNoTracking() on e.BeneficiaryMemberId equals m.MemberId
                  where m.SponsorMemberId != null
                  group e.Amount by m.SponsorMemberId into g
                  select new { SponsorId = g.Key!, Total = g.Sum() }
                : from e in _db.CommissionEarnings.AsNoTracking()
                  where e.CommissionTypeId == matchType.ResidualOverCommissionType
                     && e.PeriodDate >= periodDate && e.PeriodDate < dayEnd
                     && e.Status != CommissionEarningStatus.Cancelled
                  join m in _db.MemberProfiles.AsNoTracking() on e.BeneficiaryMemberId equals m.MemberId
                  where m.SponsorMemberId != null
                  group e.Amount by m.SponsorMemberId into g
                  select new { SponsorId = g.Key!, Total = g.Sum() };

            var sponsorTotals = await porPatrocinador.ToListAsync(ct);
            if (sponsorTotals.Count == 0)
            {
                skipped.Add($"{matchType.Name}: no base commissions found for type {matchType.ResidualOverCommissionType} on {periodDate:yyyy-MM-dd}.");
                continue;
            }

            foreach (var (sponsorId, baseAmount) in sponsorTotals.Select(s => (s.SponsorId, s.Total)))
            {
                var matchAmount = Math.Round(baseAmount * (decimal)matchType.ResidualPercentage / 100, 2);
                if (matchAmount <= 0) continue;

                earnings.Add(new CommissionEarning
                {
                    BeneficiaryMemberId = sponsorId,
                    CommissionTypeId = matchType.Id,
                    Amount = matchAmount,
                    Status = CommissionEarningStatus.Pending,
                    EarnedDate = now,
                    PaymentDate = now.AddDays(matchType.PaymentDelayDays),
                    PeriodDate = periodDate,
                    Notes = $"Matching {matchType.ResidualPercentage}% on ${baseAmount:F2} downline earnings",
                    CreatedBy = _currentUser.UserId,
                    CreationDate = now,
                    LastUpdateDate = now
                });
            }
        }

        if (earnings.Count > 0)
        {
            await _db.CommissionEarnings.AddRangeAsync(earnings, ct);
            await _db.SaveChangesAsync(ct);
        }

        return Result<CalculationResultResponse>.Success(new CalculationResultResponse
        {
            CommissionType = "MatchingBonus",
            RecordsCreated = earnings.Count,
            TotalAmountCalculated = earnings.Sum(e => e.Amount),
            PeriodDate = periodDate,
            SkippedReasons = skipped
        });
    }
}
