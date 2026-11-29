using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Constants;
using MLMConquerorGlobalEdition.Domain.Entities.General;
using MLMConquerorGlobalEdition.Domain.Entities.Rank;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;

namespace MLMConquerorGlobalEdition.AdminAPI.Features.Ranks.SetLifetimeRank;

/// <summary>PUT api/v1/admin/members/{memberId}/ranks/lifetime: fija a mano el rango de por vida de un miembro.</summary>
public record SetLifetimeRankCommand(string MemberId, int RankDefinitionId) : IRequest<Result<SetLifetimeRankResult>>;

public record SetLifetimeRankResult(string RankName, bool Changed);

/// <summary>
/// Override del rango de por vida, coherente en todas sus lecturas:
/// <list type="bullet">
/// <item>el rango de por vida (mayor SortOrder del historial vivo) y el vigente (fila mas reciente) quedan en el rango
/// indicado: si es menor que el de por vida, las filas por encima se borran logicamente (IsDeleted; todas las consultas
/// de rango las ignoran) y se inserta una fila con el rango indicado; antes la fila nueva bajaba el vigente pero el de
/// por vida seguia arriba;</item>
/// <item>el Rank Achievement no paga lo fijado a mano: <c>HighestAwardedSortOrder</c> pasa a max(rango indicado, el mas
/// alto ya pagado), con <c>IsBaseline</c> si queda por encima de lo pagado, y se borran las rachas de los rangos que ya
/// no estan abiertos (bajar nunca reabre un bono ya pagado);</item>
/// <item>se invalida la cache del Rank Dashboard del miembro y queda una fila en AuditTracking con el antes y el
/// despues.</item>
/// </list>
/// </summary>
public class SetLifetimeRankHandler : IRequestHandler<SetLifetimeRankCommand, Result<SetLifetimeRankResult>>
{
    public const string AuditEntity = "MemberLifetimeRank";
    public const string AuditAction = "LifetimeRankOverride";

    private readonly AppDbContext _db;
    private readonly ICurrentUserService _user;
    private readonly IDateTimeProvider _clock;
    private readonly ICacheService _cache;

    public SetLifetimeRankHandler(AppDbContext db, ICurrentUserService user, IDateTimeProvider clock, ICacheService cache)
    {
        _db = db;
        _user = user;
        _clock = clock;
        _cache = cache;
    }

    public async Task<Result<SetLifetimeRankResult>> Handle(SetLifetimeRankCommand request, CancellationToken ct)
    {
        var target = await _db.RankDefinitions.AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == request.RankDefinitionId && r.Status == RankDefinitionStatus.Active, ct);
        if (target is null)
            return Result<SetLifetimeRankResult>.Failure("RANK_NOT_FOUND", "Rank definition not found or inactive.");

        if (!await _db.MemberProfiles.AsNoTracking().AnyAsync(m => m.MemberId == request.MemberId, ct))
            return Result<SetLifetimeRankResult>.Failure("MEMBER_NOT_FOUND", "Member not found.");

        var sortOf = await _db.RankDefinitions.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.SortOrder, ct);
        var live = await _db.MemberRankHistories
            .Where(h => h.MemberId == request.MemberId && !h.IsDeleted)
            .ToListAsync(ct);

        MemberRankHistory? Lifetime(IEnumerable<MemberRankHistory> rows) =>
            rows.OrderByDescending(h => sortOf.GetValueOrDefault(h.RankDefinitionId)).ThenBy(h => h.Id, StringComparer.Ordinal).FirstOrDefault();
        MemberRankHistory? Current(IEnumerable<MemberRankHistory> rows) =>
            rows.OrderByDescending(h => h.AchievedAt).ThenBy(h => h.Id, StringComparer.Ordinal).FirstOrDefault();

        var lifetimeBefore = Lifetime(live);
        var currentBefore = Current(live);
        var state = await _db.MemberRankAchievementStates.FirstOrDefaultAsync(s => s.MemberId == request.MemberId, ct);
        var before = new
        {
            LifetimeRankId = lifetimeBefore?.RankDefinitionId,
            CurrentRankId = currentBefore?.RankDefinitionId,
            HighestAwardedSortOrder = state?.HighestAwardedSortOrder,
            state?.IsBaseline
        };

        if (lifetimeBefore?.RankDefinitionId == target.Id && currentBefore?.RankDefinitionId == target.Id)
            return Result<SetLifetimeRankResult>.Success(new SetLifetimeRankResult(target.Name, Changed: false));

        var now = _clock.Now;
        var by = string.IsNullOrWhiteSpace(_user.UserId) ? "admin" : _user.UserId;

        // 1. Bajar: lo que esta por encima del rango indicado deja de contar (borrado logico, se conserva).
        var removed = new List<string>();
        foreach (var h in live.Where(h => sortOf.GetValueOrDefault(h.RankDefinitionId) > target.SortOrder))
        {
            h.IsDeleted = true;
            h.LastUpdateDate = now;
            h.LastUpdateBy = by;
            removed.Add(h.Id);
        }

        // 2. El rango indicado queda como vigente (y, con lo anterior, como de por vida).
        _db.MemberRankHistories.Add(new MemberRankHistory
        {
            MemberId = request.MemberId,
            RankDefinitionId = target.Id,
            PreviousRankId = currentBefore?.RankDefinitionId,
            AchievedAt = now,
            CreatedBy = by,
            CreationDate = now,
            LastUpdateDate = now
        });

        // 3. Rank Achievement: lo fijado a mano no se paga; lo ya pagado no se reabre.
        var highestPaid = await (
            from e in _db.CommissionEarnings.AsNoTracking()
            join t in _db.CommissionTypes.AsNoTracking() on e.CommissionTypeId equals t.Id
            where e.BeneficiaryMemberId == request.MemberId && t.CommissionCategoryId == RankAchievementBonus.CategoryId
            select (int?)t.LifeTimeRank).MaxAsync(ct) ?? 0;
        var highest = Math.Max(target.SortOrder, highestPaid);
        if (state is null && highest > 0)
        {
            state = new MemberRankAchievementState { MemberId = request.MemberId, CreatedBy = by, CreationDate = now };
            _db.MemberRankAchievementStates.Add(state);
        }
        if (state is not null)
        {
            state.HighestAwardedSortOrder = highest;
            state.IsBaseline = highest > highestPaid;
            state.LastUpdateDate = now;
            var closedRanks = sortOf.Where(kv => kv.Value <= highest).Select(kv => kv.Key).ToList();
            _db.MemberRankStreaks.RemoveRange(await _db.MemberRankStreaks
                .Where(s => s.MemberId == request.MemberId && closedRanks.Contains(s.RankDefinitionId))
                .ToListAsync(ct));
        }

        _db.AuditTracking.Add(new GeneralAuditTracking
        {
            EntityName = AuditEntity,
            EntityId = request.MemberId,
            Action = AuditAction,
            OldValues = JsonSerializer.Serialize(before),
            NewValues = JsonSerializer.Serialize(new
            {
                LifetimeRankId = target.Id,
                CurrentRankId = target.Id,
                HighestAwardedSortOrder = state?.HighestAwardedSortOrder,
                state?.IsBaseline,
                DeletedHistoryRowIds = removed
            }),
            ChangedBy = by,
            ChangedAt = now
        });

        await _db.SaveChangesAsync(ct);
        await _cache.RemoveAsync(CacheKeys.MemberRank(request.MemberId), ct);

        return Result<SetLifetimeRankResult>.Success(new SetLifetimeRankResult(target.Name, Changed: true));
    }
}
