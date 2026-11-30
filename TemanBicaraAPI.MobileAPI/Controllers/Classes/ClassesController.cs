using System.Security.Claims;
using System.Text.Json;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using TemanBicaraAPI.Contracts.DTOs.Classes;
using TemanBicaraAPI.Contracts.RequestModels.Classes;
using TemanBicaraAPI.Contracts.ResponseModels.Common;

namespace TemanBicaraAPI.MobileAPI.Controllers.Classes;

[ApiController]
[Authorize]
public sealed class ClassesController(IMediator mediator) : ControllerBase
{
    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet("me/classes")]
    public async Task<ActionResult<IReadOnlyList<ClassSummaryDto>>> Mine(CancellationToken ct) =>
        Ok(await mediator.Send(new GetMyClassesRequest(CurrentUserId), ct));

    [HttpPost("classes")]
    [Authorize(Roles = "Teacher")]
    public async Task<ActionResult<ClassSummaryDto>> Create(CreateClassBody body, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created,
            await mediator.Send(new CreateClassRequest(CurrentUserId, body.ClassName), ct));

    [HttpGet("classes/{classId:long}/students")]
    [Authorize(Roles = "Teacher")]
    public async Task<ActionResult<IReadOnlyList<ClassStudentDto>>> Students(long classId, CancellationToken ct) =>
        Ok(await mediator.Send(new GetClassStudentsRequest(CurrentUserId, classId), ct));

    [HttpDelete("classes/{classId:long}/students/{studentId:guid}")]
    [Authorize(Roles = "Teacher")]
    public async Task<IActionResult> RemoveStudent(long classId, Guid studentId, CancellationToken ct)
    {
        await mediator.Send(new RemoveClassStudentRequest(CurrentUserId, classId, studentId), ct);
        return NoContent();
    }

    [HttpDelete("me/classes/{classId:long}")]
    [Authorize(Roles = "Student")]
    public async Task<IActionResult> Leave(long classId, CancellationToken ct)
    {
        await mediator.Send(new LeaveClassRequest(CurrentUserId, classId), ct);
        return NoContent();
    }

    [HttpDelete("classes/{classId:long}")]
    [Authorize(Roles = "Teacher")]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status501NotImplemented)]
    public async Task<IActionResult> Delete(long classId, CancellationToken ct) =>
        StatusCode(StatusCodes.Status501NotImplemented,
            await mediator.Send(new DeleteClassRequest(CurrentUserId, classId), ct));

    [HttpPost("classes/{classId:long}/join-code")]
    [Authorize(Roles = "Teacher")]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status501NotImplemented)]
    public async Task<IActionResult> CreateJoinCode(long classId, CancellationToken ct) =>
        StatusCode(StatusCodes.Status501NotImplemented,
            await mediator.Send(new CreateClassJoinCodeRequest(CurrentUserId, classId), ct));

    [HttpPost("me/classes/join")]
    [Authorize(Roles = "Student")]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status501NotImplemented)]
    public async Task<IActionResult> Join(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] JsonElement? payload, CancellationToken ct) =>
        StatusCode(StatusCodes.Status501NotImplemented,
            await mediator.Send(new JoinClassRequest(CurrentUserId, payload), ct));

    [HttpGet("classes/{classId:long}/activity-summary")]
    [Authorize(Roles = "Teacher")]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status501NotImplemented)]
    public async Task<IActionResult> ActivitySummary(long classId, CancellationToken ct) =>
        StatusCode(StatusCodes.Status501NotImplemented,
            await mediator.Send(new GetClassActivitySummaryRequest(CurrentUserId, classId), ct));
}
