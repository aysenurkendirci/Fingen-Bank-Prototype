namespace Bank.Domain.Accounts;

/// <summary>
/// The bank's own accounts that money passes through on its way to and from other banks. They belong to the bank
/// (a user nobody can sign in as), are never a transfer's recipient, and are found by IBAN, which never changes.
/// </summary>
public static class ClearingAccounts
{
    /// <summary>Card payments are collected here before the bank pays them on to the merchants' banks (V019).</summary>
    public static readonly Iban Card = Iban.Parse("TR809999900000000000000001");

    /// <summary>
    /// Money from other banks is paid out of here to the customer (V023). The clearing house settles with the bank
    /// later, so until then the balance is below zero.
    /// </summary>
    public static readonly Iban Fast = Iban.Parse("TR539999900000000000000002");

    /// <summary>The database applies the same rule to the balance and to every ledger entry.</summary>
    public static bool MayGoNegative(Iban iban) => iban == Fast;
}
