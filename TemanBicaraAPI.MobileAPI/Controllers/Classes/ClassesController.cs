using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TemanBicaraAPI.Contracts.DTOs.Classes;
using TemanBicaraAPI.Contracts.RequestModels.Classes;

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
}
