using Bank.Domain.Accounts;
using Bank.Domain.Common;
using Bank.Domain.ValueObjects;

namespace Bank.UnitTests.Domain;

public sealed class IncomingPaymentTests
{
    private static Money Try(decimal amount) => new(amount, Currency.TRY);

    private static Account Clearing(decimal balance = 0m)
        => new(2, userId: 1, ClearingAccounts.Fast, "FinGen FAST Takas", AccountStatus.Active, Try(balance));

    private static Account Customer(decimal balance = 0m, AccountStatus status = AccountStatus.Active, Currency? currency = null)
        => new(1_000_001, userId: 7, Iban.For("00099", 1_000_001), "Ayşe Nur Kendirci", status, new Money(balance, currency ?? Currency.TRY));

    [Fact]
    public void TheCustomerIsCredited_AndTheClearingAccountGoesBelowZero_ByTheSameAmount()
    {
        var clearing = Clearing();
        var customer = Customer(100m);

        var postings = IncomingPayment.Post(clearing, customer, Try(2_500m));

        Assert.Equal(Try(-2_500m), clearing.Balance);
        Assert.Equal(Try(2_600m), customer.Balance);
        Assert.Equal(postings.Debit.Amount, postings.Credit.Amount);
        Assert.Equal((clearing.Id, customer.Id), (postings.Debit.AccountId, postings.Credit.AccountId));
    }

    [Fact]
    public void OnlyTheFastClearingAccount_MayGoBelowZero()
    {
        var card = new Account(1, userId: 1, ClearingAccounts.Card, "FinGen Kart Takas", AccountStatus.Active, Try(0m));

        Assert.True(Clearing().IsClearing);
        Assert.False(card.IsClearing);
        Assert.False(Customer().IsClearing);
        Assert.Throws<DomainException>(() => card.Withdraw(Try(1m)));
        Assert.Throws<DomainException>(() => Customer().Withdraw(Try(1m)));
    }

    [Fact]
    public void MoneyIsPaidOut_OfTheFastClearingAccount_Only()
        => Assert.Throws<InvalidOperationException>(() => IncomingPayment.Post(Customer(5_000m), Customer(), Try(10m)));

    [Theory]
    [InlineData("Ayşe Nur Kendirci", IncomingPaymentOutcome.Credited)]
    [InlineData("AYSE  NUR KENDIRCI", IncomingPaymentOutcome.Credited)]
    [InlineData("Ayşe Kendirci", IncomingPaymentOutcome.NameMismatch)]
    public void TheRecipientsName_MustBeTheHolders(string name, IncomingPaymentOutcome expected)
        => Assert.Equal(expected, IncomingPayment.Decide(Customer(), Try(10m), name));

    [Fact]
    public void AFrozenAccount_TakesNothing()
        => Assert.Equal(IncomingPaymentOutcome.AccountNotUsable,
            IncomingPayment.Decide(Customer(status: AccountStatus.Frozen), Try(10m), "Ayşe Nur Kendirci"));

    [Fact]
    public void LiraIsNotPaidIntoADollarAccount()
        => Assert.Equal(IncomingPaymentOutcome.CurrencyNotSupported,
            IncomingPayment.Decide(Customer(currency: Currency.USD), Try(10m), "Ayşe Nur Kendirci"));

    [Fact]
    public void TheNameIsCheckedFirst_SoNothingElseAboutTheAccountIsTold()
        => Assert.Equal(IncomingPaymentOutcome.NameMismatch,
            IncomingPayment.Decide(Customer(status: AccountStatus.Closed, currency: Currency.USD), Try(10m), "Başka Biri"));

    [Theory]
    [InlineData(0)]
    [InlineData(10.005)]
    public void TheAmount_IsPositive_InWholeKurus(decimal amount)
        => Assert.Throws<DomainException>(() => IncomingPayment.Post(Clearing(), Customer(), Try(amount)));
}
