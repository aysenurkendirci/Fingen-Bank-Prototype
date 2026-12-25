using System.ComponentModel.DataAnnotations;

namespace Bank.Contracts.Payments;

/// <summary>
/// The clearing system telling the bank that money for one of its customers has been settled (docs/adr/0021).
/// </summary>
public sealed record IncomingPaymentRequest(
    [Required(ErrorMessage = "Referans zorunludur.")]
    [RegularExpression("^[A-Za-z0-9-]{8,40}$", ErrorMessage = "Referans 8 ile 40 arasında harf, rakam ya da tire olmalıdır.")]
    string Reference,

    [Required(ErrorMessage = "Alıcı IBAN zorunludur.")]
    string TargetIban,

    [Required(ErrorMessage = "Alıcı adı zorunludur.")]
    [StringLength(100, MinimumLength = 2, ErrorMessage = "Alıcı adı 2 ile 100 karakter arasında olmalıdır.")]
    string RecipientName,

    [Required(ErrorMessage = "Gönderen adı zorunludur.")]
    [StringLength(100, MinimumLength = 2, ErrorMessage = "Gönderen adı 2 ile 100 karakter arasında olmalıdır.")]
    [RegularExpression(@"^[^\p{C}]+$", ErrorMessage = "Gönderen adı kontrol karakteri içeremez.")]
    string SenderName,

    [Required(ErrorMessage = "Gönderen IBAN zorunludur.")]
    string SenderIban,

    [Range(typeof(decimal), "0.01", "1000000",
        ParseLimitsInInvariantCulture = true,
        ConvertValueInInvariantCulture = true,
        ErrorMessage = "Tutar 0,01 ile 1.000.000 arasında olmalıdır.")]
    decimal Amount,

    [Required(ErrorMessage = "Para birimi zorunludur.")]
    [RegularExpression("^[A-Z]{3}$", ErrorMessage = "Para birimi üç büyük harfle yazılmalıdır.")]
    string CurrencyCode,

    [StringLength(100, ErrorMessage = "Açıklama en fazla 100 karakter olabilir.")]
    [RegularExpression(@"^[^\p{C}]*$", ErrorMessage = "Açıklama kontrol karakteri içeremez.")]
    string? Description
);

/// <summary>
/// The bank's answer. A payment it will not take is an answer too, with the reason, and the clearing system returns
/// the money to the sender. Nothing about the account beyond that is told.
/// </summary>
public sealed record IncomingPaymentResponse(string Reference, bool Credited, string Outcome, long? TransferId);
