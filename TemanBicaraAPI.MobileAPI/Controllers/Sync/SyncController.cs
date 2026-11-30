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
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status501NotImplemented)]
    public async Task<IActionResult> SubmitBatch(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] JsonElement? payload, CancellationToken ct) =>
        StatusCode(StatusCodes.Status501NotImplemented,
            await mediator.Send(new SubmitSyncBatchRequest(
                Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!), payload), ct));
}
