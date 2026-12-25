namespace Bank.Domain.Monitoring;

/// <summary>Why a completed transfer looks unusual. The names are stored with the alert.</summary>
public enum ScreeningFlag
{
    /// <summary>Many payments from the same customer within a few minutes, the pattern of a taken-over session or a tested card.</summary>
    RapidSuccession,

    /// <summary>A large first payment to someone the customer has never paid before, the usual shape of a scam.</summary>
    LargeFirstPayment,

    /// <summary>Nearly everything in the account sent to someone else at once.</summary>
    AccountEmptied,
}

/// <summary>The customer's answer to an alert.</summary>
public enum AlertAnswer
{
    /// <summary>The customer made the payment; the alert is closed.</summary>
    Mine,

    /// <summary>Someone else did: the customer's cards are stopped and every session ends.</summary>
    NotMine,
}

/// <summary>What the screening needs to know about one completed transfer and the customer's recent activity.</summary>
/// <param name="PaymentsInWindow">
/// The customer's payments to others, transfers and card payments, within <see cref="TransferScreening.Window"/> up to and
/// including this one. Moves between their own accounts, such as auto-saves, do not count.
/// </param>
/// <param name="FirstPaymentToRecipient">No earlier transfer from this customer went to the same account.</param>
/// <param name="ToOwnAccount">The money stayed with the customer, e.g. moved into their savings.</param>
public sealed record TransferFacts(
    decimal Amount,
    string CurrencyCode,
    bool IsCardPayment,
    decimal SourceBalanceAfter,
    int PaymentsInWindow,
    bool FirstPaymentToRecipient,
    bool ToOwnAccount);

/// <summary>
/// Looks at a transfer after it is done and says whether it deserves a second look. It never stops a payment: the
/// money has already moved, and a rule that blocked payments would need a way to appeal, a review queue and a
/// hotline. A flag ends up with the fraud team and as a notice to the customer, who is the fastest to know whether it
/// was them.
/// </summary>
/// <remarks>
/// The thresholds are deliberately plain. The amounts are in lira, so the amount rules apply to lira transfers only;
/// the frequency rule applies to every currency and to card payments.
/// </remarks>
public static class TransferScreening
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    public const int RapidSuccessionCount = 5;
    public const decimal LargeFirstPaymentAmount = 10_000m;
    public const decimal EmptiedMinimumAmount = 5_000m;

    /// <summary>What is left after the transfer, as a share of what was there before, at or below which the account counts as emptied.</summary>
    public const decimal EmptiedRemainingShare = 0.1m;

    public static IReadOnlyList<ScreeningFlag> Screen(TransferFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        // Moving money between one's own accounts is not paying anyone.
        if (facts.ToOwnAccount)
            return [];

        var flags = new List<ScreeningFlag>();

        if (facts.PaymentsInWindow >= RapidSuccessionCount)
            flags.Add(ScreeningFlag.RapidSuccession);

        // A card payment goes to the bank's settlement account, not to a recipient the customer chose.
        if (facts.IsCardPayment || facts.CurrencyCode != "TRY")
            return flags;

        if (facts.FirstPaymentToRecipient && facts.Amount >= LargeFirstPaymentAmount)
            flags.Add(ScreeningFlag.LargeFirstPayment);

        var before = facts.SourceBalanceAfter + facts.Amount;
        if (facts.Amount >= EmptiedMinimumAmount && facts.SourceBalanceAfter <= before * EmptiedRemainingShare)
            flags.Add(ScreeningFlag.AccountEmptied);

        return flags;
    }
}
