using Application.Cms.Commands;
using Application.Cms.Queries;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class CmsController(ISender mediator) : ControllerBase
{
    /// <summary>
    /// Get dynamic home page content (Hero, Featured Courses, Categories, Metrics).
    /// </summary>
    [HttpGet("home")]
    [AllowAnonymous]
    public async Task<IActionResult> GetHomePageContent()
    {
        var query = new GetHomePageContentQuery();
        var result = await mediator.Send(query);
        return Ok(result);
    }

    public record NewsletterRequest(string Email);

    /// <summary>
    /// Subscribe to the platform newsletter.
    /// </summary>
    [HttpPost("newsletter/subscribe")]
    [AllowAnonymous]
    public async Task<IActionResult> SubscribeNewsletter([FromBody] NewsletterRequest request)
    {
        var command = new SubscribeNewsletterCommand(request.Email);
        var result = await mediator.Send(command);

        if (!result.Succeeded)
        {
            return BadRequest(result);
        }

        return Ok(result);
    }
}
