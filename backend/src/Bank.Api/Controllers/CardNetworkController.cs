using Bank.Api.Security;
using Bank.Application.Features.Cards;
using Bank.Contracts.Cards;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Bank.Api.Controllers;

/// <summary>
/// Where the card processor asks the bank whether a payment on one of its cards may go through (docs/adr/0018).
/// Not for customers: it is reached with the processor's key, not a sign-in.
/// </summary>
[ApiController]
[Route("api/card-network")]
[AllowAnonymous]
[CardNetworkKey]
public sealed class CardNetworkController : ControllerBase
{
    private const string ReplayedHeader = "Idempotent-Replayed";

    private readonly ISender _sender;

    public CardNetworkController(ISender sender) => _sender = sender;

    /// <summary>
    /// Decides a payment and, when it is approved, takes the money from the card's account. A refusal is answered
    /// with 200 and the reason; the same reference asked again gets the first answer, marked as replayed.
    /// </summary>
    [HttpPost("authorisations")]
    public async Task<ActionResult<CardAuthorisationResponse>> Authorise([FromBody] CardAuthorisationRequest request, CancellationToken ct)
    {
        var result = await _sender.Send(new AuthoriseCardPaymentCommand(request), ct);
        if (result.Replayed)
            Response.Headers[ReplayedHeader] = "true";
        return Ok(result.Response);
    }
}
