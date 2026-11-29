using MediatR;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Queries;
using MLMConquerorGlobalEdition.Repository.Services.Billing;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.SignupAPI.Features.Membership.Commands.CancelMembership;

public class CancelMembershipHandler : IRequestHandler<CancelMembershipCommand, Result<bool>>
{
    private readonly AppDbContext _db;
    private readonly IDateTimeProvider _dateTime;

    public CancelMembershipHandler(AppDbContext db, IDateTimeProvider dateTime)
    {
        _db = db;
        _dateTime = dateTime;
    }

    public async Task<Result<bool>> Handle(CancelMembershipCommand command, CancellationToken ct)
    {
        var now = _dateTime.Now;
        var effectiveDate = command.ScheduledCancellationDate ?? now;

        var member = await _db.MemberProfiles
            .FirstOrDefaultAsync(x => x.MemberId == command.MemberId, ct);
        if (member is null)
            return Result<bool>.Failure("MEMBER_NOT_FOUND", $"Member '{command.MemberId}' not found.");

        var subscription = await _db.MembershipSubscriptions
            .FirstOrDefaultAsync(x => x.MemberId == command.MemberId
                                   && x.SubscriptionStatus == MembershipStatus.Active, ct);
        if (subscription is null)
            return Result<bool>.Failure(
                "NO_ACTIVE_SUBSCRIPTION", "Member has no active membership subscription.");

        subscription.IsAutoRenew = false;
        subscription.CancellationDate = effectiveDate;
        subscription.LastUpdateBy = command.MemberId;

        if (effectiveDate.Date <= now.Date
            && subscription.SubscriptionStatus != MembershipStatus.Cancelled)
        {
            subscription.SubscriptionStatus = MembershipStatus.Cancelled;
            subscription.EndDate = now;
            subscription.LastUpdateBy = command.MemberId;

            // Mark member inactive and log the status change
            var previousStatus = member.Status;
            member.Status = MemberAccountStatus.Inactive;
            member.LastUpdateDate = now;

            await _db.MemberStatusHistories.AddAsync(new MemberStatusHistory
            {
                MemberId = command.MemberId,
                OldStatus = previousStatus,
                NewStatus = MemberAccountStatus.Inactive,
                Reason = command.Reason ?? "Membership cancelled.",
                ChangedAt = now,
                CreatedBy = command.MemberId,
                CreationDate = now
            }, ct);

            await ReverseUplineStatsAsync(command.MemberId, now, ct);

            // El motor de renovación no debe volver a cobrar esta membresía.
            await MembershipBillingStops.StopForSubscriptionsAsync(_db, new[] { subscription.Id },
                MembershipBillingStops.ReasonMembershipCancelled, now, command.MemberId, ct);

            // Las comisiones del alta (Member, Builder, Fast Start, Boost) se revierten solo dentro de los 14 dias del cobro.
            await new SignupCommissionReversal(_db).ReverseAsync(
                command.MemberId, command.Reason, now, command.MemberId, ct);
        }
        // else: effective date is in the future — leave status Active.
        // ProcessScheduledCancellationsJob will finalise it when the date arrives.

        await _db.SaveChangesAsync(ct);
        return Result<bool>.Success(true);
    }

    /// <summary>
    /// Resta el miembro del tamano del equipo de su linea de patrocinio y, al patrocinador directo, un patrocinado
    /// calificado. Los PUNTOS ya no se tocan aqui; al pasar la suscripcion de Active a Cancelled,
    /// MembershipPointsDeltas (interceptor) resta lo que aportaba de PersonalPoints, de EnrollmentPoints del propio y de
    /// su linea y de las piernas del binario (antes solo se restaba de la linea de patrocinio, con topes en 0).
    /// </summary>
    private async Task ReverseUplineStatsAsync(
        string memberId, DateTime now, CancellationToken ct)
    {
        // Member's genealogy node — provides the full ancestor chain via HierarchyPath
        var memberNode = await _db.GenealogyTree
            .AsNoTracking()
            .CurrentOfAsync(memberId, ct); // nodo vigente

        if (memberNode is null) return;

        // Extract ancestor IDs from the member's own path:
        // "/A/B/sponsorId/memberId/" → [A, B, sponsorId, memberId] → remove memberId → [A, B, sponsorId]
        var uplineIds = memberNode.HierarchyPath
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(id => id != memberId)
            .ToList();

        if (uplineIds.Count == 0) return;

        var uplineStats = await _db.MemberStatistics
            .Where(s => uplineIds.Contains(s.MemberId))
            .ToListAsync(ct);

        foreach (var stat in uplineStats)
        {
            stat.EnrollmentTeamSize = Math.Max(0, stat.EnrollmentTeamSize - 1);

            // Direct sponsor also loses one qualified sponsored member
            if (stat.MemberId == memberNode.ParentMemberId)
                stat.QualifiedSponsoredMembers = Math.Max(0, stat.QualifiedSponsoredMembers - 1);
        }
    }
}
