using Application.Common.Interfaces;
using Domain.Catalog;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Catalog.Commands.ManageAssets;

// ─── Add Lesson Asset ─────────────────────────────────────────────────────────

public record AddLessonAssetCommand(
    Guid LessonId,
    Guid InstructorId,
    string FileName,
    string StorageKey,
    long SizeBytes,
    bool AllowedDownload = true
) : IRequest<Guid>;

public class AddLessonAssetCommandValidator : AbstractValidator<AddLessonAssetCommand>
{
    public AddLessonAssetCommandValidator()
    {
        RuleFor(x => x.LessonId).NotEmpty();
        RuleFor(x => x.InstructorId).NotEmpty();
        RuleFor(x => x.FileName).NotEmpty().MaximumLength(250);
        RuleFor(x => x.StorageKey).NotEmpty().MaximumLength(500);
        RuleFor(x => x.SizeBytes).GreaterThan(0);
    }
}

public class AddLessonAssetCommandHandler(ICatalogDbContext dbContext)
    : IRequestHandler<AddLessonAssetCommand, Guid>
{
    public async Task<Guid> Handle(AddLessonAssetCommand request, CancellationToken cancellationToken)
    {
        var lesson = await dbContext.Lessons
            .Include(l => l.Section).ThenInclude(s => s.Course)
            .FirstOrDefaultAsync(l => l.Id == request.LessonId, cancellationToken);

        if (lesson == null)
            throw new KeyNotFoundException($"Lesson '{request.LessonId}' not found.");

        if (lesson.Section.Course.InstructorId != request.InstructorId)
            throw new UnauthorizedAccessException("You are not authorized to add assets to this lesson.");

        var asset = new LessonAsset
        {
            LessonId = request.LessonId,
            FileName = request.FileName,
            StorageKey = request.StorageKey,
            SizeBytes = request.SizeBytes,
            AllowedDownload = request.AllowedDownload
        };

        dbContext.LessonAssets.Add(asset);
        await dbContext.SaveChangesAsync(cancellationToken);

        return asset.Id;
    }
}

// ─── Delete Lesson Asset ──────────────────────────────────────────────────────

public record DeleteLessonAssetCommand(Guid AssetId, Guid InstructorId) : IRequest<bool>;

public class DeleteLessonAssetCommandValidator : AbstractValidator<DeleteLessonAssetCommand>
{
    public DeleteLessonAssetCommandValidator()
    {
        RuleFor(x => x.AssetId).NotEmpty();
        RuleFor(x => x.InstructorId).NotEmpty();
    }
}

public class DeleteLessonAssetCommandHandler(ICatalogDbContext dbContext)
    : IRequestHandler<DeleteLessonAssetCommand, bool>
{
    public async Task<bool> Handle(DeleteLessonAssetCommand request, CancellationToken cancellationToken)
    {
        var asset = await dbContext.LessonAssets
            .Include(a => a.Lesson).ThenInclude(l => l.Section).ThenInclude(s => s.Course)
            .FirstOrDefaultAsync(a => a.Id == request.AssetId, cancellationToken);

        if (asset == null)
            throw new KeyNotFoundException($"Asset '{request.AssetId}' not found.");

        if (asset.Lesson.Section.Course.InstructorId != request.InstructorId)
            throw new UnauthorizedAccessException("You are not authorized to delete this asset.");

        dbContext.LessonAssets.Remove(asset);
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }
}

// ─── Get Lesson Assets ────────────────────────────────────────────────────────

public record GetLessonAssetsQuery(Guid LessonId, Guid InstructorId, bool IsAdmin = false) : IRequest<IReadOnlyList<LessonAssetDto>>;

public record LessonAssetDto(Guid Id, string FileName, string StorageKey, long SizeBytes, bool AllowedDownload);

public class GetLessonAssetsQueryHandler(ICatalogDbContext dbContext)
    : IRequestHandler<GetLessonAssetsQuery, IReadOnlyList<LessonAssetDto>>
{
    public async Task<IReadOnlyList<LessonAssetDto>> Handle(GetLessonAssetsQuery request, CancellationToken cancellationToken)
    {
        var query = dbContext.LessonAssets
            .AsNoTracking()
            .Where(a => a.LessonId == request.LessonId);

        // Ownership check: instructors may only see assets of their own courses.
        if (!request.IsAdmin)
        {
            query = query.Where(a => a.Lesson.Section.Course.InstructorId == request.InstructorId);
        }

        return await query
            .Select(a => new LessonAssetDto(a.Id, a.FileName, a.StorageKey, a.SizeBytes, a.AllowedDownload))
            .ToListAsync(cancellationToken);
    }
}
