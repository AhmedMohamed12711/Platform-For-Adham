using Application.Catalog.DTOs;
using Application.Common.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Catalog.Queries.GetSoftwareTags;

public record GetSoftwareTagsQuery : IRequest<IReadOnlyList<SoftwareTagDto>>;

public class GetSoftwareTagsQueryHandler(ICatalogDbContext dbContext)
    : IRequestHandler<GetSoftwareTagsQuery, IReadOnlyList<SoftwareTagDto>>
{
    public async Task<IReadOnlyList<SoftwareTagDto>> Handle(GetSoftwareTagsQuery request, CancellationToken cancellationToken)
    {
        return await dbContext.SoftwareTags
            .AsNoTracking()
            .OrderBy(st => st.Name)
            .Select(st => new SoftwareTagDto(st.Id, st.Name, st.Slug, st.IconUrl))
            .ToListAsync(cancellationToken);
    }
}
