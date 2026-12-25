using Bank.Api.Security;
using Bank.Application.Features.Monitoring;
using Bank.Contracts.Monitoring;
using Bank.Domain.Monitoring;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Bank.Api.Controllers;

/// <summary>Payments the fraud screening found unusual, and the customer's answer to each (docs/adr/0020).</summary>
[ApiController]
[Route("api/security-alerts")]
[Authorize]
public sealed class SecurityAlertsController : ControllerBase
{
    private readonly ISender _sender;

    public SecurityAlertsController(ISender sender) => _sender = sender;

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<SecurityAlertResponse>>> List(CancellationToken ct)
        => Ok(await _sender.Send(new ListSecurityAlertsQuery(), ct));

    /// <summary>
    /// <c>Mine</c> closes the alert and needs the password. <c>NotMine</c> stops the customer's cards and ends every
    /// session, this one included.
    /// </summary>
    [HttpPost("{id:long}/answer")]
    [EnableRateLimiting(AuthRateLimiting.Policy)]
    public async Task<ActionResult<SecurityAlertResponse>> Answer(long id, [FromBody] AnswerSecurityAlertRequest request, CancellationToken ct)
        => Ok(await _sender.Send(new AnswerSecurityAlertCommand(id, Enum.Parse<AlertAnswer>(request.Answer), request.Password), ct));
}
