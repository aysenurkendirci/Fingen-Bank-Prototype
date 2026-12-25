using System.ComponentModel.DataAnnotations;

namespace Bank.Contracts.Monitoring;

/// <summary>A payment the fraud screening found unusual, as the customer sees it.</summary>
/// <param name="Reasons">Why it was flagged, one sentence per rule.</param>
/// <param name="Amount">Empty once the transfer has moved to the archive.</param>
/// <param name="Counterparty">Who was paid: the account holder for a transfer, the merchant for a card payment.</param>
/// <param name="CounterpartyIban">The account paid into; null for a card payment.</param>
/// <param name="Status"><c>Open</c> until answered, then <c>Mine</c> or <c>NotMine</c>.</param>
public sealed record SecurityAlertResponse(
    long Id,
    DateTime FlaggedAt,
    IReadOnlyList<string> Reasons,
    decimal? Amount,
    string? CurrencyCode,
    string? Counterparty,
    string? CounterpartyIban,
    string? Description,
    DateTime? PaidAt,
    bool CardPayment,
    string Status,
    DateTime? AnsweredAt
);

/// <param name="Answer"><c>Mine</c> or <c>NotMine</c>.</param>
/// <param name="Password">Needed for <c>Mine</c> only: whoever holds a stolen session must not be able to wave the alert away.</param>
public sealed record AnswerSecurityAlertRequest(
    [Required(ErrorMessage = "Cevap zorunludur.")]
    [RegularExpression("^(Mine|NotMine)$", ErrorMessage = "Cevap Mine ya da NotMine olmalıdır.")]
    string Answer,

    [StringLength(128, ErrorMessage = "Şifre en fazla 128 karakter olabilir.")]
    string? Password
);
