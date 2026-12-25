using Bank.Domain.Common;
using Bank.Domain.ValueObjects;

namespace Bank.Domain.Accounts;

/// <summary>Why money from another bank was not credited; the clearing system returns it to the sender.</summary>
public enum IncomingPaymentOutcome
{
    Credited,

    /// <summary>No customer account has the IBAN.</summary>
    UnknownAccount,

    /// <summary>The recipient's name does not match the holder of the IBAN.</summary>
    NameMismatch,

    /// <summary>The account is frozen or closed.</summary>
    AccountNotUsable,

    /// <summary>The payment is not in the account's currency; FAST only carries lira.</summary>
    CurrencyNotSupported,
}

/// <summary>Business rules for crediting a customer with money another bank sent through the clearing system.</summary>
public static class IncomingPayment
{
    /// <summary>
    /// The checks a receiving bank makes before it takes the money, in the order the sender could fix them. Nothing
    /// is changed here, so a refused payment leaves both accounts as they were.
    /// </summary>
    public static IncomingPaymentOutcome Decide(Account target, Money amount, string recipientName)
    {
        if (!FundsTransfer.NamesMatch(recipientName, target.HolderName))
            return IncomingPaymentOutcome.NameMismatch;
        if (amount.Currency != Currency.TRY || target.Currency != amount.Currency)
            return IncomingPaymentOutcome.CurrencyNotSupported;
        if (target.Status != AccountStatus.Active)
            return IncomingPaymentOutcome.AccountNotUsable;
        return IncomingPaymentOutcome.Credited;
    }

    /// <summary>Two postings: out of the bank's FAST clearing account, into the customer's.</summary>
    public static TransferPostings Post(Account clearing, Account target, Money amount)
    {
        if (clearing.Iban != ClearingAccounts.Fast)
            throw new InvalidOperationException("Money from other banks is paid out of the FAST clearing account.");
        if (!amount.IsPositive || amount.Round() != amount)
            throw new DomainException("Tutar sıfırdan büyük olmalı ve en fazla iki ondalık basamak içermelidir.");

        clearing.Withdraw(amount);
        target.Deposit(amount);

        return new TransferPostings(
            new LedgerPosting(clearing.Id, amount, clearing.Balance),
            new LedgerPosting(target.Id, amount, target.Balance));
    }
}
