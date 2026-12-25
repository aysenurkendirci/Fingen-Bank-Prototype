using Bank.Domain.Accounts;
using Bank.Domain.ValueObjects;

namespace Bank.Domain.Cards;

/// <summary>Where the card was used.</summary>
public enum CardChannel
{
    /// <summary>At a terminal, with the chip and PIN.</summary>
    InStore,

    /// <summary>At a terminal, tapped.</summary>
    Contactless,

    /// <summary>Card not present: a web shop or an app.</summary>
    Online
}

public enum AuthorisationOutcome
{
    Approved,
    CardBlocked,
    CardCancelled,
    CardTypeNotSupported,
    CurrencyNotSupported,
    OnlineDisabled,
    ContactlessDisabled,
    DailyLimitExceeded,
    MonthlyLimitExceeded,
    AccountNotUsable,
    InsufficientFunds
}

/// <summary>
/// Whether the bank lets a card payment through. Everything the customer set on the card is applied here: the
/// block, the online and contactless switches and the daily and monthly limits, then the account behind the card.
/// </summary>
/// <remarks>
/// The order is the one a customer can act on: a blocked card is the answer even if the limit is also used up,
/// because unblocking comes first. Only debit cards in lira are modelled; the account is debited at once, without
/// the separate hold and settlement a card scheme uses.
/// </remarks>
public static class CardAuthorisation
{
    /// <param name="debit">Whether the card spends from its account; credit lines are not modelled.</param>
    /// <param name="spentToday">Approved payments on this card in the current Istanbul day.</param>
    /// <param name="spentThisMonth">Approved payments on this card in the current Istanbul month.</param>
    public static AuthorisationOutcome Decide(
        BankCard card, bool debit, Account account, Money amount, CardChannel channel, decimal spentToday, decimal spentThisMonth)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(amount);
        if (!amount.IsPositive)
            throw new ArgumentOutOfRangeException(nameof(amount), "An authorisation is for a positive amount.");

        if (card.Status == BankCardStatus.Cancelled)
            return AuthorisationOutcome.CardCancelled;
        if (card.Status == BankCardStatus.Blocked)
            return AuthorisationOutcome.CardBlocked;
        if (!debit)
            return AuthorisationOutcome.CardTypeNotSupported;
        if (amount.Currency != Currency.TRY || account.Currency != Currency.TRY)
            return AuthorisationOutcome.CurrencyNotSupported;
        if (channel == CardChannel.Online && !card.OnlineUse)
            return AuthorisationOutcome.OnlineDisabled;
        if (channel == CardChannel.Contactless && !card.Contactless)
            return AuthorisationOutcome.ContactlessDisabled;
        if (spentToday + amount.Amount > card.DailyLimit)
            return AuthorisationOutcome.DailyLimitExceeded;
        if (spentThisMonth + amount.Amount > card.MonthlyLimit)
            return AuthorisationOutcome.MonthlyLimitExceeded;
        if (account.Status != AccountStatus.Active)
            return AuthorisationOutcome.AccountNotUsable;
        if (amount > account.Balance)
            return AuthorisationOutcome.InsufficientFunds;

        return AuthorisationOutcome.Approved;
    }

    /// <summary>
    /// The ledger side of an approved payment: the amount leaves the customer's account for the bank's card
    /// settlement account, from where it is paid on to the merchant's bank at clearing.
    /// </summary>
    public static TransferPostings Post(Account cardAccount, Account settlement, Money amount)
    {
        cardAccount.Withdraw(amount);
        settlement.Deposit(amount);

        return new TransferPostings(
            new LedgerPosting(cardAccount.Id, amount, cardAccount.Balance),
            new LedgerPosting(settlement.Id, amount, settlement.Balance));
    }
}
