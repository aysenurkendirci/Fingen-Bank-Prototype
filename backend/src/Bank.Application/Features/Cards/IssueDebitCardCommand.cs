using System.Security.Cryptography;
using Bank.Application.Abstractions.Repositories;
using Bank.Application.Abstractions.Security;
using Bank.Application.Common;
using Bank.Application.Common.Behaviors;
using Bank.Application.Common.Exceptions;
using Bank.Application.Features.Notifications;
using Bank.Contracts.Cards;
using Bank.Domain.Cards;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Bank.Application.Features.Cards;

/// <summary>
/// Issues a debit card on one of the customer's lira demand accounts. It starts active, with contactless and online
/// use on and the bank's default limits, which the customer can change straight away.
/// </summary>
public sealed record IssueDebitCardCommand(long AccountId) : IRequest<CardSettingsResponse>, ITransactionalCommand;

public sealed class IssueDebitCardCommandHandler : IRequestHandler<IssueDebitCardCommand, CardSettingsResponse>
{
    private readonly IBankCardRepository _cards;
    private readonly ICurrentUser _currentUser;
    private readonly Notices _notices;
    private readonly BankingRules _rules;
    private readonly ILogger<IssueDebitCardCommandHandler> _logger;

    public IssueDebitCardCommandHandler(
        IBankCardRepository cards,
        ICurrentUser currentUser,
        Notices notices,
        IOptions<BankingRules> rules,
        ILogger<IssueDebitCardCommandHandler> logger)
    {
        _cards = cards;
        _currentUser = currentUser;
        _notices = notices;
        _rules = rules.Value;
        _logger = logger;
    }

    public async Task<CardSettingsResponse> Handle(IssueDebitCardCommand command, CancellationToken ct)
    {
        var userId = _currentUser.UserId;

        // Only the last four digits are kept (PCI DSS); the full number would come from the card scheme's
        // tokenisation, which this prototype does not have, so the digits shown are made up here.
        var lastFour = RandomNumberGenerator.GetInt32(0, 10_000).ToString("D4");
        var result = await _cards.IssueDebitCardAsync(
            new NewDebitCard(userId, command.AccountId, lastFour, _rules.DebitCardDailyLimit, _rules.DebitCardMonthlyLimit), ct);

        switch (result.Outcome)
        {
            case IssueCardOutcome.AccountNotFound:
                throw new NotFoundException("Hesap bulunamadı.");
            case IssueCardOutcome.AccountNotUsable:
                throw new ConflictException("İşleme kapalı bir hesaba kart verilemez.");
            case IssueCardOutcome.NotLiraDemandAccount:
                throw new BadRequestException("Banka kartı yalnızca vadesiz TL hesaba verilir.");
            case IssueCardOutcome.AlreadyHasCard:
                throw new ConflictException("Bu hesabın zaten bir banka kartı var.");
        }

        var card = new BankCard(result.CardId!.Value, userId, BankCardStatus.Active, contactless: true, onlineUse: true,
            _rules.DebitCardDailyLimit, _rules.DebitCardMonthlyLimit);
        await _notices.CardIssuedAsync(userId, lastFour, ct);

        _logger.LogInformation("User {UserId} was issued debit card {CardId} on account {AccountId}", userId, card.Id, command.AccountId);
        return BankCardMapping.ToResponse(card);
    }
}
