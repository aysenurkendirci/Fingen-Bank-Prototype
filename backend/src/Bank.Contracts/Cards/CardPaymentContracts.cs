using System.ComponentModel.DataAnnotations;

namespace Bank.Contracts.Cards;

/// <summary>
/// A card processor asking whether a payment may go through. The card is named by the id the bank gave the
/// processor for it, never by its number, which this system does not hold.
/// </summary>
/// <param name="Reference">The processor's id for this request: asked again with it, the first answer is returned.</param>
/// <param name="Channel">InStore, Contactless or Online.</param>
public sealed record CardAuthorisationRequest(
    [Range(1, long.MaxValue, ErrorMessage = "Kart kimliği geçersiz.")]
    long CardId,

    [Required(ErrorMessage = "Referans zorunludur.")]
    [RegularExpression("^[A-Za-z0-9-]{8,40}$", ErrorMessage = "Referans 8 ile 40 arasında harf, rakam ya da tire olmalıdır.")]
    string Reference,

    [Range(typeof(decimal), "0.01", "1000000",
        ParseLimitsInInvariantCulture = true,
        ConvertValueInInvariantCulture = true,
        ErrorMessage = "Tutar 0,01 ile 1.000.000 arasında olmalıdır.")]
    decimal Amount,

    [Required(ErrorMessage = "Para birimi zorunludur.")]
    [RegularExpression("^[A-Z]{3}$", ErrorMessage = "Para birimi üç büyük harfle yazılmalıdır.")]
    string CurrencyCode,

    [Required(ErrorMessage = "Kanal zorunludur.")]
    [RegularExpression("^(InStore|Contactless|Online)$", ErrorMessage = "Kanal InStore, Contactless ya da Online olmalıdır.")]
    string Channel,

    [Required(ErrorMessage = "İşyeri adı zorunludur.")]
    [StringLength(100, MinimumLength = 2, ErrorMessage = "İşyeri adı 2 ile 100 karakter arasında olmalıdır.")]
    [RegularExpression(@"^[^\p{C}]+$", ErrorMessage = "İşyeri adı kontrol karakteri içeremez.")]
    string MerchantName
);

/// <summary>
/// The bank's answer to the processor. A refusal is an answer, not an error: it comes with 200 and a reason code
/// the processor maps to its own. Nothing about the customer's balance is told.
/// </summary>
public sealed record CardAuthorisationResponse(long AuthorisationId, string Reference, bool Approved, string Outcome);

/// <summary>A payment on one of the customer's cards, as the customer sees it.</summary>
/// <param name="Reason">Why it was refused, in words the customer can act on; null when it went through.</param>
public sealed record CardPaymentResponse(
    long Id,
    decimal Amount,
    string CurrencyCode,
    string Channel,
    string MerchantName,
    bool Approved,
    string Outcome,
    string? Reason,
    DateTime CreatedAt
);
