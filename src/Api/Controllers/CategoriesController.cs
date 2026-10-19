using Application.Catalog.Queries.GetCategories;
using Application.Catalog.Queries.GetSoftwareTags;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers;

[ApiController]
[Route("api")]
public class CategoriesController(ISender mediator) : ControllerBase
{
    /// <summary>
    /// Get list of course categories.
    /// </summary>
    [HttpGet("categories")]
    public async Task<IActionResult> GetCategories()
    {
        var categories = await mediator.Send(new GetCategoriesQuery());
        return Ok(categories);
    }

    /// <summary>
    /// Get list of 3D software tags (e.g. 3ds Max, Corona, V-Ray, Unreal Engine).
    /// </summary>
    [HttpGet("software-tags")]
    public async Task<IActionResult> GetSoftwareTags()
    {
        var tags = await mediator.Send(new GetSoftwareTagsQuery());
        return Ok(tags);
    }
}
