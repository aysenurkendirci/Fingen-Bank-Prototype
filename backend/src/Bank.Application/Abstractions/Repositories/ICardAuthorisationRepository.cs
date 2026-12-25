using Bank.Domain.Cards;

namespace Bank.Application.Abstractions.Repositories;

/// <remarks>
/// Like <see cref="ITransferRepository"/>, the locking methods only make sense inside a unit of work: the card row
/// stays locked until the authorisation is committed, so two payments on one card are decided one after the other
/// and cannot both slip under its limits.
/// </remarks>
public interface ICardAuthorisationRepository
{
    /// <summary>An earlier answer to the same processor reference; the reference stays locked until commit.</summary>
    Task<StoredAuthorisation?> FindByReferenceAsync(string reference, CancellationToken ct = default);

    /// <summary>Loads and locks the card, with the account it spends from and whether it is a debit card.</summary>
    Task<CardForAuthorisation?> LockCardAsync(long cardId, CancellationToken ct = default);

    /// <summary>The bank's account that card payments in the currency are collected on.</summary>
    Task<long> SettlementAccountIdAsync(string currencyCode, CancellationToken ct = default);

    /// <summary>
    /// What was approved on the card in the current Istanbul day and month, by the database clock that stamps every
    /// authorisation.
    /// </summary>
    Task<(decimal Today, decimal ThisMonth)> SumApprovedAsync(long cardId, CancellationToken ct = default);

    Task<StoredAuthorisation> AddAsync(NewAuthorisation authorisation, CancellationToken ct = default);

    /// <summary>The newest payments on one of the user's cards, approved or not.</summary>
    Task<IReadOnlyList<StoredAuthorisation>> ListAsync(long userId, long cardId, int take, CancellationToken ct = default);

    /// <summary>Every payment on any of the user's cards (the personal data export).</summary>
    Task<IReadOnlyList<StoredAuthorisation>> ListAllAsync(long userId, CancellationToken ct = default);
}

public sealed record CardForAuthorisation(BankCard Card, long AccountId, bool Debit);

public sealed record NewAuthorisation(
    long CardId,
    long UserId,
    string Reference,
    byte[] RequestHash,
    decimal Amount,
    string CurrencyCode,
    CardChannel Channel,
    string MerchantName,
    AuthorisationOutcome Outcome,
    long? TransferId);

public sealed class StoredAuthorisation
{
    public long AuthorisationId { get; init; }
    public long CardId { get; init; }
    public long UserId { get; init; }
    public string Reference { get; init; } = string.Empty;
    public byte[] RequestHash { get; init; } = [];
    public decimal Amount { get; init; }
    public string CurrencyCode { get; init; } = string.Empty;
    public string Channel { get; init; } = string.Empty;
    public string MerchantName { get; init; } = string.Empty;
    public string Outcome { get; init; } = string.Empty;
    public long? TransferId { get; init; }
    public DateTime CreatedAt { get; init; }
}
