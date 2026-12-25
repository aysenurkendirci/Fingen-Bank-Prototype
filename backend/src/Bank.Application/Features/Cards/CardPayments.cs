using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Bank.Application.Abstractions.Messaging;
using Bank.Application.Abstractions.Repositories;
using Bank.Application.Abstractions.Security;
using Bank.Application.Common.Behaviors;
using Bank.Application.Common.Exceptions;
using Bank.Application.Features.Notifications;
using Bank.Contracts.Cards;
using Bank.Contracts.Events;
using Bank.Domain.Accounts;
using Bank.Domain.Cards;
using Bank.Domain.ValueObjects;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Bank.Application.Features.Cards;

/// <summary>A card processor asks whether a payment may go through (docs/adr/0018).</summary>
public sealed record AuthoriseCardPaymentCommand(CardAuthorisationRequest Request)
    : IRequest<CardAuthorisationResult>, ITransactionalCommand;

/// <param name="Replayed">True when the reference was answered before and that answer is returned again.</param>
public sealed record CardAuthorisationResult(CardAuthorisationResponse Response, bool Replayed);

/// <summary>The newest payments on one of the signed-in customer's cards.</summary>
public sealed record ListCardPaymentsQuery(long CardId) : IRequest<IReadOnlyList<CardPaymentResponse>>;

public sealed class AuthoriseCardPaymentCommandValidator : AbstractValidator<AuthoriseCardPaymentCommand>
{
    public AuthoriseCardPaymentCommandValidator()
        => RuleFor(c => c.Request.Amount)
            .Must(amount => decimal.Round(amount, 2) == amount).WithMessage("Tutar en fazla iki ondalık basamak içerebilir.")
            .OverridePropertyName("amount");
}

public sealed class AuthoriseCardPaymentCommandHandler : IRequestHandler<AuthoriseCardPaymentCommand, CardAuthorisationResult>
{
    private readonly ICardAuthorisationRepository _authorisations;
    private readonly ITransferRepository _transfers;
    private readonly IOutbox _outbox;
    private readonly Notices _notices;
    private readonly ILogger<AuthoriseCardPaymentCommandHandler> _logger;

    public AuthoriseCardPaymentCommandHandler(
        ICardAuthorisationRepository authorisations,
        ITransferRepository transfers,
        IOutbox outbox,
        Notices notices,
        ILogger<AuthoriseCardPaymentCommandHandler> logger)
    {
        _authorisations = authorisations;
        _transfers = transfers;
        _outbox = outbox;
        _notices = notices;
        _logger = logger;
    }

    public async Task<CardAuthorisationResult> Handle(AuthoriseCardPaymentCommand command, CancellationToken ct)
    {
        var request = command.Request;
        var hash = Hash(request);

        // Processors resend when an answer is lost; the payment must not be taken twice.
        if (await _authorisations.FindByReferenceAsync(request.Reference, ct) is { } earlier)
        {
            if (!earlier.RequestHash.AsSpan().SequenceEqual(hash))
                throw new IdempotencyKeyReusedException();
            return new CardAuthorisationResult(ToResponse(earlier), Replayed: true);
        }

        var found = await _authorisations.LockCardAsync(request.CardId, ct)
                    ?? throw new NotFoundException("Kart bulunamadı.");
        var card = found.Card;
        var channel = Enum.Parse<CardChannel>(request.Channel);
        var merchant = request.MerchantName.Trim();

        // The card is locked above, so these sums cannot change before this payment is recorded.
        var (settlementId, _) = await _transfers.ClearingAccountAsync(ClearingAccounts.Card, ct);
        var accounts = await _transfers.LockAccountsAsync([found.AccountId, settlementId], ct);
        var account = accounts.Single(a => a.Id == found.AccountId);
        var settlement = accounts.Single(a => a.Id == settlementId);
        var (today, thisMonth) = await _authorisations.SumApprovedAsync(card.Id, ct);

        // A payment abroad in a currency the bank does not hold is a refusal to record, not a malformed request.
        var outcome = request.CurrencyCode == Currency.TRY.Code
            ? CardAuthorisation.Decide(card, found.Debit, account, new Money(request.Amount, Currency.TRY), channel, today, thisMonth)
            : AuthorisationOutcome.CurrencyNotSupported;

        long? transferId = null;
        if (outcome == AuthorisationOutcome.Approved)
        {
            var amount = new Money(request.Amount, Currency.TRY);
            var postings = CardAuthorisation.Post(account, settlement, amount);
            var stored = await _transfers.AddAsync(new NewTransfer(
                card.UserId, TransferKey(request.Reference), hash, account, settlement, amount,
                $"Kart: {merchant}", postings, TransferKind.Card), ct);
            transferId = stored.TransferId;

            // Same transaction as the payment, like every other movement of money.
            await _outbox.AddAsync(new TransferCompleted(
                stored.TransferId, account.Id, settlement.Id, amount.Amount, amount.Currency.Code, stored.CreatedAt), ct);
        }

        var saved = await _authorisations.AddAsync(new NewAuthorisation(
            card.Id, card.UserId, request.Reference, hash, request.Amount, request.CurrencyCode, channel, merchant, outcome, transferId), ct);

        if (outcome == AuthorisationOutcome.Approved)
            await _notices.CardPaymentApprovedAsync(card.UserId, request.Amount, request.CurrencyCode, merchant, ct);
        else
            await _notices.CardPaymentDeclinedAsync(card.UserId, request.Amount, request.CurrencyCode, merchant, CardPaymentReasons.For(outcome)!, ct);

        _logger.LogInformation("Card {CardId} payment {AuthorisationId} of {Amount} {Currency} ({Channel}): {Outcome}",
            card.Id, saved.AuthorisationId, request.Amount, request.CurrencyCode, channel, outcome);

        return new CardAuthorisationResult(ToResponse(saved), Replayed: false);
    }

    // Customers' idempotency keys cannot contain '#', so a card payment's key never collides with one of theirs.
    private static string TransferKey(string reference) => "card#" + reference;

    private static CardAuthorisationResponse ToResponse(StoredAuthorisation a)
        => new(a.AuthorisationId, a.Reference, a.Outcome == nameof(AuthorisationOutcome.Approved), a.Outcome);

    private static byte[] Hash(CardAuthorisationRequest request)
    {
        var canonical = string.Join('\n',
            request.CardId.ToString(CultureInfo.InvariantCulture),
            request.Amount.ToString("0.00", CultureInfo.InvariantCulture),
            request.CurrencyCode,
            request.Channel,
            request.MerchantName.Trim());

        return SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
    }
}

public sealed class ListCardPaymentsQueryHandler : IRequestHandler<ListCardPaymentsQuery, IReadOnlyList<CardPaymentResponse>>
{
    private const int Shown = 50;

    private readonly ICardAuthorisationRepository _authorisations;
    private readonly IBankCardRepository _cards;
    private readonly ICurrentUser _currentUser;

    public ListCardPaymentsQueryHandler(ICardAuthorisationRepository authorisations, IBankCardRepository cards, ICurrentUser currentUser)
    {
        _authorisations = authorisations;
        _cards = cards;
        _currentUser = currentUser;
    }

    public async Task<IReadOnlyList<CardPaymentResponse>> Handle(ListCardPaymentsQuery query, CancellationToken ct)
    {
        // Someone else's card answers like a missing one.
        _ = await _cards.GetAsync(_currentUser.UserId, query.CardId, ct) ?? throw new NotFoundException(BankCardMapping.NotFoundMessage);

        return (await _authorisations.ListAsync(_currentUser.UserId, query.CardId, Shown, ct))
            .Select(CardPaymentReasons.ToResponse)
            .ToList();
    }
}

/// <summary>Why a card payment was refused, worded for the customer, who can usually change it.</summary>
public static class CardPaymentReasons
{
    public static string? For(AuthorisationOutcome outcome) => outcome switch
    {
        AuthorisationOutcome.Approved => null,
        AuthorisationOutcome.CardBlocked => "Kartınız geçici olarak kapalı.",
        AuthorisationOutcome.CardCancelled => "Kartınız iptal edilmiş.",
        AuthorisationOutcome.CardTypeNotSupported => "Bu kartla ödeme henüz desteklenmiyor.",
        AuthorisationOutcome.CurrencyNotSupported => "Kartınızla yalnızca TL ödeme yapılabilir.",
        AuthorisationOutcome.OnlineDisabled => "Kartınızda internet alışverişi kapalı.",
        AuthorisationOutcome.ContactlessDisabled => "Kartınızda temassız ödeme kapalı.",
        AuthorisationOutcome.DailyLimitExceeded => "Kartınızın günlük limiti aşılıyordu.",
        AuthorisationOutcome.MonthlyLimitExceeded => "Kartınızın aylık limiti aşılıyordu.",
        AuthorisationOutcome.AccountNotUsable => "Kartın bağlı olduğu hesap işleme kapalı.",
        AuthorisationOutcome.InsufficientFunds => "Hesap bakiyesi yetersizdi.",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null),
    };

    public static CardPaymentResponse ToResponse(StoredAuthorisation a)
    {
        var outcome = Enum.Parse<AuthorisationOutcome>(a.Outcome);
        return new CardPaymentResponse(
            a.AuthorisationId, a.Amount, a.CurrencyCode, a.Channel, a.MerchantName,
            outcome == AuthorisationOutcome.Approved, a.Outcome, For(outcome), a.CreatedAt);
    }
}
