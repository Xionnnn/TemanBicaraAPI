using System.Security.Claims;
using System.Text.Json;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using TemanBicaraAPI.Contracts.RequestModels.Sync;
using TemanBicaraAPI.Contracts.ResponseModels.Common;

namespace TemanBicaraAPI.MobileAPI.Controllers.Sync;

[ApiController]
[Route("sync")]
[Authorize(Roles = "Teacher,Student")]
public sealed class SyncController(IMediator mediator) : ControllerBase
{
    [HttpPost("batches")]
    [RequestSizeLimit(512 * 1024)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> SubmitBatch(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] JsonElement? payload, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        await mediator.Send(new SubmitSyncBatchRequest(
            Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!), payload), ct);
        return NoContent();
    }
}
