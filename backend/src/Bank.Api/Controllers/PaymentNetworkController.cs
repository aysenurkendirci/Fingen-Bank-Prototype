using Bank.Api.Security;
using Bank.Application.Features.Transfers;
using Bank.Contracts.Payments;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Bank.Api.Controllers;

/// <summary>
/// Where the clearing system delivers money other banks sent to this bank's customers (docs/adr/0021). Not for
/// customers: it is reached with the network's key, not a sign-in.
/// </summary>
[ApiController]
[Route("api/payment-network")]
[AllowAnonymous]
[PaymentNetworkKey]
public sealed class PaymentNetworkController : ControllerBase
{
    private const string ReplayedHeader = "Idempotent-Replayed";

    private readonly ISender _sender;

    public PaymentNetworkController(ISender sender) => _sender = sender;

    /// <summary>
    /// Credits the customer, or says why not. A refusal is answered with 200 and the reason; the same reference
    /// delivered again gets the first answer, marked as replayed.
    /// </summary>
    [HttpPost("incoming")]
    public async Task<ActionResult<IncomingPaymentResponse>> Incoming([FromBody] IncomingPaymentRequest request, CancellationToken ct)
    {
        var result = await _sender.Send(new ReceiveIncomingPaymentCommand(request), ct);
        if (result.Replayed)
            Response.Headers[ReplayedHeader] = "true";
        return Ok(result.Response);
    }
}
