using Application.Catalog.DTOs;
using Application.Common.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Catalog.Queries.GetCategories;

public record GetCategoriesQuery : IRequest<IReadOnlyList<CategoryDto>>;

public class GetCategoriesQueryHandler(ICatalogDbContext dbContext, ICacheService? cache = null)
    : IRequestHandler<GetCategoriesQuery, IReadOnlyList<CategoryDto>>
{
    public async Task<IReadOnlyList<CategoryDto>> Handle(GetCategoriesQuery request, CancellationToken cancellationToken)
    {
        if (cache is not null)
        {
            return await cache.GetOrSetAsync(
                CacheKeys.CategoriesAll,
                async ct => (IReadOnlyList<CategoryDto>)await dbContext.Categories
                    .AsNoTracking()
                    .OrderBy(c => c.DisplayOrder)
                    .ThenBy(c => c.Name)
                    .Select(c => new CategoryDto(c.Id, c.Name, c.Slug, c.Description, c.DisplayOrder))
                    .ToListAsync(ct),
                TimeSpan.FromMinutes(10),
                cancellationToken);
        }

        return await dbContext.Categories
            .AsNoTracking()
            .OrderBy(c => c.DisplayOrder)
            .ThenBy(c => c.Name)
            .Select(c => new CategoryDto(c.Id, c.Name, c.Slug, c.Description, c.DisplayOrder))
            .ToListAsync(cancellationToken);
    }
}
