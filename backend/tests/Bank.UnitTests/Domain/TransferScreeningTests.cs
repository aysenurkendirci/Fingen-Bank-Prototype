using Bank.Domain.Monitoring;

namespace Bank.UnitTests.Domain;

public sealed class TransferScreeningTests
{
    // An ordinary lira transfer to someone paid before, with plenty left in the account.
    private static readonly TransferFacts Ordinary = new(
        Amount: 1_500m, CurrencyCode: "TRY", IsCardPayment: false, SourceBalanceAfter: 20_000m,
        PaymentsInWindow: 1, FirstPaymentToRecipient: false, ToOwnAccount: false);

    [Fact]
    public void AnOrdinaryTransfer_IsNotFlagged()
        => Assert.Empty(TransferScreening.Screen(Ordinary));

    [Theory]
    [InlineData(4, false)]
    [InlineData(5, true)]
    public void FivePaymentsWithinTheWindow_AreRapidSuccession(int payments, bool flagged)
        => Assert.Equal(flagged, TransferScreening.Screen(Ordinary with { PaymentsInWindow = payments }).Contains(ScreeningFlag.RapidSuccession));

    [Fact]
    public void RapidCardPayments_AreFlaggedToo_TheyAreHowAStolenCardIsTested()
        => Assert.Equal(
            [ScreeningFlag.RapidSuccession],
            TransferScreening.Screen(Ordinary with { IsCardPayment = true, PaymentsInWindow = 6, FirstPaymentToRecipient = true, Amount = 20_000m }));

    [Theory]
    [InlineData(9_999.99, false)]
    [InlineData(10_000, true)]
    public void ALargeFirstPayment_IsFlagged_FromTenThousandLira(decimal amount, bool flagged)
        => Assert.Equal(
            flagged,
            TransferScreening.Screen(Ordinary with { Amount = amount, FirstPaymentToRecipient = true }).Contains(ScreeningFlag.LargeFirstPayment));

    [Fact]
    public void ALargePayment_ToSomeonePaidBefore_IsNotAFirstPayment()
        => Assert.DoesNotContain(ScreeningFlag.LargeFirstPayment, TransferScreening.Screen(Ordinary with { Amount = 50_000m }));

    [Theory]
    // 9.000 of 10.000 sent leaves exactly a tenth.
    [InlineData(9_000, 1_000, true)]
    [InlineData(9_000, 1_001, false)]
    // Emptying a small account is not worth an alert.
    [InlineData(4_999, 0, false)]
    public void SendingNearlyEverything_EmptiesTheAccount(decimal amount, decimal left, bool flagged)
        => Assert.Equal(
            flagged,
            TransferScreening.Screen(Ordinary with { Amount = amount, SourceBalanceAfter = left }).Contains(ScreeningFlag.AccountEmptied));

    [Fact]
    public void MovingMoneyBetweenOnesOwnAccounts_IsNeverFlagged()
        => Assert.Empty(TransferScreening.Screen(Ordinary with
        {
            ToOwnAccount = true,
            Amount = 50_000m,
            SourceBalanceAfter = 0m,
            FirstPaymentToRecipient = true,
            PaymentsInWindow = 9,
        }));

    [Fact]
    public void TheAmountRules_AreInLira_SoAForeignCurrencyTransferOnlyCountsForFrequency()
        => Assert.Empty(TransferScreening.Screen(Ordinary with
        {
            CurrencyCode = "USD",
            Amount = 50_000m,
            SourceBalanceAfter = 0m,
            FirstPaymentToRecipient = true,
        }));

    [Fact]
    public void EveryRuleThatApplies_IsReported()
        => Assert.Equal(
            [ScreeningFlag.RapidSuccession, ScreeningFlag.LargeFirstPayment, ScreeningFlag.AccountEmptied],
            TransferScreening.Screen(new TransferFacts(30_000m, "TRY", false, 0m, 5, true, false)));
}
