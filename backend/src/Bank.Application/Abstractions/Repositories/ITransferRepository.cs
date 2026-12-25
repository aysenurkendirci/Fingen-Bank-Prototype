using Bank.Domain.Accounts;
using Bank.Domain.ValueObjects;

namespace Bank.Application.Abstractions.Repositories;

/// <remarks>
/// The locking methods only make sense inside a unit of work: the locks they take are held until the
/// transaction ends, which is what keeps two concurrent transfers from spending the same balance.
/// </remarks>
public interface ITransferRepository
{
    /// <summary>
    /// Finds an earlier transfer with the same idempotency key and locks the key, so a concurrent retry with the
    /// same key waits for this one instead of running in parallel.
    /// </summary>
    Task<StoredTransfer?> FindByIdempotencyKeyAsync(long userId, string idempotencyKey, CancellationToken ct = default);

    /// <summary>A customer's account by IBAN; the bank's own accounts are not something to send money to.</summary>
    Task<long?> FindAccountIdAsync(Iban iban, CancellationToken ct = default);

    /// <summary>One of the bank's clearing accounts (<see cref="ClearingAccounts"/>), with the bank user it belongs to.</summary>
    Task<(long AccountId, long UserId)> ClearingAccountAsync(Iban iban, CancellationToken ct = default);

    /// <summary>Loads and locks the accounts, always in ascending id order so two opposite transfers cannot deadlock.</summary>
    Task<IReadOnlyList<Account>> LockAccountsAsync(IReadOnlyCollection<long> accountIds, CancellationToken ct = default);

    /// <summary>
    /// What the user sent to other customers today in one currency, by transfer; card payments have their own limits. "Today" is the Istanbul business day by the
    /// database clock, the same clock that stamps every transfer.
    /// </summary>
    Task<decimal> SumSentToOthersTodayAsync(long userId, string currencyCode, CancellationToken ct = default);

    Task<StoredTransfer> AddAsync(NewTransfer transfer, CancellationToken ct = default);

    /// <summary>A transfer sent by the user.</summary>
    Task<StoredTransfer?> GetAsync(long userId, long transferId, CancellationToken ct = default);
}

public enum TransferKind
{
    /// <summary>Money the customer sent by IBAN, or moved between their own accounts.</summary>
    Transfer,

    /// <summary>A card payment, collected on the bank's card settlement account.</summary>
    Card,

    /// <summary>Money from another bank, paid out of the bank's FAST clearing account.</summary>
    Incoming
}

public sealed record NewTransfer(
    long UserId,
    string IdempotencyKey,
    byte[] RequestHash,
    Account Source,
    Account Target,
    Money Amount,
    string Description,
    TransferPostings Postings,
    TransferKind Kind = TransferKind.Transfer);

public sealed class StoredTransfer
{
    public long TransferId { get; init; }
    public byte[] RequestHash { get; init; } = [];
    public long SourceAccountId { get; init; }
    public string SourceIban { get; init; } = string.Empty;
    public string TargetIban { get; init; } = string.Empty;
    public string RecipientName { get; init; } = string.Empty;
    public decimal Amount { get; init; }
    public string CurrencyCode { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public decimal SourceBalanceAfter { get; init; }
    public DateTime CreatedAt { get; init; }
}
