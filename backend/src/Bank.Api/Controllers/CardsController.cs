using Bank.Api.Security;
using Bank.Application.Features.Cards;
using Bank.Application.Features.Dashboard;
using Bank.Contracts.Cards;
using Bank.Contracts.Dashboard;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Bank.Api.Controllers;

/// <summary>Cards the bank issued to the customer. The credit cards a customer tracks for planning live under api/finance.</summary>
[ApiController]
[Route("api/cards")]
[Authorize]
public sealed class CardsController : ControllerBase
{
    private readonly ISender _sender;

    public CardsController(ISender sender) => _sender = sender;

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<CardItem>>> GetMyCards(CancellationToken ct)
        => Ok((await _sender.Send(new GetDashboardQuery(), ct)).Cards);

    /// <summary>Issues a debit card on one of the customer's lira demand accounts.</summary>
    [HttpPost]
    [EnableRateLimiting(MoneyRateLimiting.Policy)]
    public async Task<ActionResult<CardSettingsResponse>> IssueDebitCard([FromBody] IssueDebitCardRequest request, CancellationToken ct)
    {
        var card = await _sender.Send(new IssueDebitCardCommand(request.AccountId), ct);
        return Created($"/api/cards/{card.Id}", card);
    }

    [HttpPut("{id:long}/settings")]
    public async Task<ActionResult<CardSettingsResponse>> UpdateSettings(
        long id, [FromBody] CardSettingsRequest request, CancellationToken ct)
        => Ok(await _sender.Send(new UpdateCardSettingsCommand(id, request), ct));

    [HttpPost("{id:long}/block")]
    public async Task<ActionResult<CardSettingsResponse>> Block(long id, CancellationToken ct)
        => Ok(await _sender.Send(new SetCardBlockedCommand(id, Blocked: true), ct));

    /// <summary>The newest payments on the card, with the reason for each one that was refused.</summary>
    [HttpGet("{id:long}/payments")]
    public async Task<ActionResult<IReadOnlyList<CardPaymentResponse>>> Payments(long id, CancellationToken ct)
        => Ok(await _sender.Send(new ListCardPaymentsQuery(id), ct));

    [HttpPost("{id:long}/unblock")]
    public async Task<ActionResult<CardSettingsResponse>> Unblock(long id, CancellationToken ct)
        => Ok(await _sender.Send(new SetCardBlockedCommand(id, Blocked: false), ct));
}
