using MediatR;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;

namespace MLMConquerorGlobalEdition.AdminAPI.Features.RankRequirements.DeleteRankRequirement;

public class DeleteRankRequirementHandler
    : IRequestHandler<DeleteRankRequirementCommand, Result<bool>>
{
    private readonly AppDbContext _db;
    private readonly ICacheService _cache;

    public DeleteRankRequirementHandler(AppDbContext db, ICacheService cache)
    {
        _db = db;
        _cache = cache;
    }

    public async Task<Result<bool>> Handle(
        DeleteRankRequirementCommand request, CancellationToken cancellationToken)
    {
        var entity = await _db.RankRequirements
            .FirstOrDefaultAsync(r => r.Id == request.Id && r.RankDefinitionId == request.RankId, cancellationToken);

        if (entity is null)
            return Result<bool>.Failure("RANK_REQUIREMENT_NOT_FOUND", "Rank requirement not found.");

        _db.RankRequirements.Remove(entity);
        await _db.SaveChangesAsync(cancellationToken);
        // Las definiciones con requisitos se cachean 24 h (GET api/v1/ranks/definitions): se invalidan al guardar.
        await _cache.RemoveAsync(CacheKeys.RankDefinitions, cancellationToken);

        return Result<bool>.Success(true);
    }
}
