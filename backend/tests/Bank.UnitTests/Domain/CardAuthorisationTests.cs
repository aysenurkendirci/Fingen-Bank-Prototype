using Bank.Domain.Accounts;
using Bank.Domain.Cards;
using Bank.Domain.ValueObjects;

namespace Bank.UnitTests.Domain;

public sealed class CardAuthorisationTests
{
    private static Money Try(decimal amount) => new(amount, Currency.TRY);

    private static BankCard Card(
        BankCardStatus status = BankCardStatus.Active, bool contactless = true, bool online = true,
        decimal daily = 5_000m, decimal monthly = 50_000m)
        => new(1, userId: 10, status, contactless, online, daily, monthly);

    private static Account Account(decimal balance = 1_000m, AccountStatus status = AccountStatus.Active, Currency? currency = null)
        => new(1, 10, Iban.For("99999", 1_000_001), "Ayşe Nur Kendirci", status, new Money(balance, currency ?? Currency.TRY));

    private static Account Settlement()
        => new(2, 1, Iban.For("99999", 1), "FinGen Kart Takas", AccountStatus.Active, Try(0m));

    private static AuthorisationOutcome Decide(
        BankCard? card = null, bool debit = true, Account? account = null, decimal amount = 100m,
        CardChannel channel = CardChannel.InStore, decimal today = 0m, decimal month = 0m)
        => CardAuthorisation.Decide(card ?? Card(), debit, account ?? Account(), Try(amount), channel, today, month);

    [Fact]
    public void APaymentWithinEverything_IsApproved()
        => Assert.Equal(AuthorisationOutcome.Approved, Decide());

    [Fact]
    public void ABlockedCard_IsRefused_EvenWhenOtherRulesWouldRefuseToo()
        => Assert.Equal(AuthorisationOutcome.CardBlocked,
            Decide(Card(BankCardStatus.Blocked, online: false), channel: CardChannel.Online, amount: 9_000m));

    [Fact]
    public void ACancelledCard_IsRefused()
        => Assert.Equal(AuthorisationOutcome.CardCancelled, Decide(Card(BankCardStatus.Cancelled)));

    [Fact]
    public void ACreditCard_IsNotAuthorisedHere()
        => Assert.Equal(AuthorisationOutcome.CardTypeNotSupported, Decide(debit: false));

    [Fact]
    public void ACardOnAForeignCurrencyAccount_IsRefused()
        => Assert.Equal(AuthorisationOutcome.CurrencyNotSupported, Decide(account: Account(currency: Currency.USD)));

    [Theory]
    [InlineData(CardChannel.Online, false, true, AuthorisationOutcome.OnlineDisabled)]
    [InlineData(CardChannel.Contactless, true, false, AuthorisationOutcome.ContactlessDisabled)]
    [InlineData(CardChannel.InStore, false, false, AuthorisationOutcome.Approved)]
    public void TheCustomersSwitches_DecideTheChannels(CardChannel channel, bool online, bool contactless, AuthorisationOutcome expected)
        => Assert.Equal(expected, Decide(Card(online: online, contactless: contactless), channel: channel));

    [Theory]
    [InlineData(4_900, 100, AuthorisationOutcome.Approved)]
    [InlineData(4_900, 100.01, AuthorisationOutcome.DailyLimitExceeded)]
    public void TheDailyLimit_CountsWhatWasSpentToday(decimal today, decimal amount, AuthorisationOutcome expected)
        => Assert.Equal(expected, Decide(account: Account(10_000m), amount: amount, today: today, month: today));

    [Fact]
    public void TheMonthlyLimit_CountsWhatWasSpentThisMonth()
        => Assert.Equal(AuthorisationOutcome.MonthlyLimitExceeded, Decide(amount: 100m, today: 0m, month: 49_950m));

    [Fact]
    public void AFrozenAccount_IsRefused()
        => Assert.Equal(AuthorisationOutcome.AccountNotUsable, Decide(account: Account(status: AccountStatus.Frozen)));

    [Fact]
    public void MoreThanTheBalance_IsRefused()
        => Assert.Equal(AuthorisationOutcome.InsufficientFunds, Decide(account: Account(99.99m)));

    [Fact]
    public void Posting_MovesTheAmountToTheSettlementAccount()
    {
        var account = Account(1_000m);
        var settlement = Settlement();

        var postings = CardAuthorisation.Post(account, settlement, Try(250m));

        Assert.Equal((750m, 250m), (account.Balance.Amount, settlement.Balance.Amount));
        Assert.Equal((750m, 250m), (postings.Debit.BalanceAfter.Amount, postings.Credit.BalanceAfter.Amount));
    }
}
