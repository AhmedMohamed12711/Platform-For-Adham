using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers;

[ApiController]
[Route("api/payments/webhook")]
public class WebhookController : ControllerBase
{
    /// <summary>Online-gateway webhooks are disabled while payments are verified manually through InstaPay.</summary>
    [HttpPost("{gateway}")]
    public IActionResult ProcessWebhook(string gateway)
    {
        return StatusCode(StatusCodes.Status410Gone, new
        {
            message = "Online payment webhooks are disabled. Payments are verified manually through InstaPay."
        });
    }
}
