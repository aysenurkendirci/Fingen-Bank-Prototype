using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Bank.Application.Abstractions.Repositories;
using Bank.Application.Common.Behaviors;
using Bank.Application.Common.Exceptions;
using Bank.Application.Features.Notifications;
using Bank.Application.Features.Savings;
using Bank.Contracts.Payments;
using Bank.Domain.Accounts;
using Bank.Domain.Common;
using Bank.Domain.ValueObjects;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Bank.Application.Features.Transfers;

/// <summary>Money another bank sent to one of this bank's customers, settled by the clearing system (docs/adr/0021).</summary>
public sealed record ReceiveIncomingPaymentCommand(IncomingPaymentRequest Payment)
    : IRequest<IncomingPaymentResult>, ITransactionalCommand;

/// <param name="Replayed">True when the reference was credited before and that answer is returned again.</param>
public sealed record IncomingPaymentResult(IncomingPaymentResponse Response, bool Replayed);

public sealed class ReceiveIncomingPaymentCommandValidator : AbstractValidator<ReceiveIncomingPaymentCommand>
{
    public ReceiveIncomingPaymentCommandValidator()
    {
        RuleFor(c => c.Payment.TargetIban)
            .Must(iban => Iban.TryParse(iban, out _)).WithMessage("Alıcı IBAN geçerli değil.")
            .OverridePropertyName("targetIban");
        RuleFor(c => c.Payment.SenderIban)
            .Must(iban => Iban.TryParse(iban, out _)).WithMessage("Gönderen IBAN geçerli değil.")
            .OverridePropertyName("senderIban");
        RuleFor(c => c.Payment.Amount)
            .Must(amount => decimal.Round(amount, 2) == amount).WithMessage("Tutar en fazla iki ondalık basamak içerebilir.")
            .OverridePropertyName("amount");
    }
}

public sealed class ReceiveIncomingPaymentCommandHandler : IRequestHandler<ReceiveIncomingPaymentCommand, IncomingPaymentResult>
{
    private readonly ITransferRepository _transfers;
    private readonly IPublisher _publisher;
    private readonly Notices _notices;
    private readonly ILogger<ReceiveIncomingPaymentCommandHandler> _logger;

    public ReceiveIncomingPaymentCommandHandler(
        ITransferRepository transfers, IPublisher publisher, Notices notices, ILogger<ReceiveIncomingPaymentCommandHandler> logger)
    {
        _transfers = transfers;
        _publisher = publisher;
        _notices = notices;
        _logger = logger;
    }

    public async Task<IncomingPaymentResult> Handle(ReceiveIncomingPaymentCommand command, CancellationToken ct)
    {
        var payment = command.Payment;
        var hash = Hash(payment);
        var key = "fast#" + payment.Reference;
        var (clearingId, bankUserId) = await _transfers.ClearingAccountAsync(ClearingAccounts.Fast, ct);

        // The clearing system resends when an answer is lost; the customer must not be credited twice. The key is
        // locked from here on, so a resend arriving meanwhile waits and then finds this payment.
        if (await _transfers.FindByIdempotencyKeyAsync(bankUserId, key, ct) is { } earlier)
        {
            if (!earlier.RequestHash.AsSpan().SequenceEqual(hash))
                throw new IdempotencyKeyReusedException();
            return new IncomingPaymentResult(Answer(payment, IncomingPaymentOutcome.Credited, earlier.TransferId), Replayed: true);
        }

        // A refusal moves nothing and is not kept; asked again, the same account gives the same answer.
        var targetId = await _transfers.FindAccountIdAsync(Iban.Parse(payment.TargetIban), ct);
        if (targetId is null)
            return Refuse(payment, IncomingPaymentOutcome.UnknownAccount);
        if (payment.CurrencyCode != Currency.TRY.Code)
            return Refuse(payment, IncomingPaymentOutcome.CurrencyNotSupported);

        var accounts = await _transfers.LockAccountsAsync([clearingId, targetId.Value], ct);
        var clearing = accounts.Single(a => a.Id == clearingId);
        var target = accounts.Single(a => a.Id == targetId.Value);
        var amount = new Money(payment.Amount, Currency.TRY);

        var outcome = IncomingPayment.Decide(target, amount, payment.RecipientName);
        if (outcome != IncomingPaymentOutcome.Credited)
            return Refuse(payment, outcome);

        var sender = payment.SenderName.Trim();
        var postings = IncomingPayment.Post(clearing, target, amount);
        var stored = await _transfers.AddAsync(
            new NewTransfer(bankUserId, key, hash, clearing, target, amount, Describe(sender, payment.Description), postings, TransferKind.Incoming), ct);

        await _notices.MoneyReceivedAsync(target.UserId, amount, target.Iban, sender, ct);

        // A salary arriving is what auto-save rules wait for; they take their share in this same transaction.
        await _publisher.Publish(new IncomingTransferPosted(stored.TransferId, target.Id, amount.Amount), ct);

        _logger.LogInformation("Incoming payment {Reference}: {Amount} credited to account {AccountId} as transfer {TransferId}",
            payment.Reference, amount, target.Id, stored.TransferId);

        return new IncomingPaymentResult(Answer(payment, IncomingPaymentOutcome.Credited, stored.TransferId), Replayed: false);
    }

    private IncomingPaymentResult Refuse(IncomingPaymentRequest payment, IncomingPaymentOutcome outcome)
    {
        _logger.LogInformation("Incoming payment {Reference} refused: {Outcome}", payment.Reference, outcome);
        return new IncomingPaymentResult(Answer(payment, outcome, null), Replayed: false);
    }

    private static IncomingPaymentResponse Answer(IncomingPaymentRequest payment, IncomingPaymentOutcome outcome, long? transferId)
        => new(payment.Reference, outcome == IncomingPaymentOutcome.Credited, outcome.ToString(), transferId);

    /// <summary>What the customer reads on the statement: who sent it and why, within the ledger's 140 characters.</summary>
    private static string Describe(string sender, string? description)
    {
        var text = string.IsNullOrWhiteSpace(description) ? sender : $"{sender}: {description.Trim()}";
        return text.Length <= FundsTransfer.MaxDescriptionLength ? text : text[..FundsTransfer.MaxDescriptionLength];
    }

    private static byte[] Hash(IncomingPaymentRequest payment)
    {
        var canonical = string.Join('\n',
            Iban.Parse(payment.TargetIban).Value,
            TextFolding.Fold(payment.RecipientName),
            payment.SenderName.Trim(),
            Iban.Parse(payment.SenderIban).Value,
            payment.Amount.ToString("0.00", CultureInfo.InvariantCulture),
            payment.CurrencyCode,
            payment.Description?.Trim() ?? string.Empty);

        return SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
    }
}
