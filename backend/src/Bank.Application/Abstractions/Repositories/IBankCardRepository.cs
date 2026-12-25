using Bank.Domain.Cards;

namespace Bank.Application.Abstractions.Repositories;

public interface IBankCardRepository
{
    /// <summary>The card, if it belongs to the user.</summary>
    Task<BankCard?> GetAsync(long userId, long cardId, CancellationToken ct = default);

    Task UpdateAsync(BankCard card, CancellationToken ct = default);

    /// <summary>
    /// Issues a debit card on one of the user's accounts, if the account may have one. Joins the unit of work: the
    /// account stays locked until commit, so two requests cannot both put a card on it.
    /// </summary>
    Task<IssueCardResult> IssueDebitCardAsync(NewDebitCard card, CancellationToken ct = default);
}

public sealed record NewDebitCard(long UserId, long AccountId, string LastFour, decimal DailyLimit, decimal MonthlyLimit);

public enum IssueCardOutcome
{
    Issued,
    AccountNotFound,
    AccountNotUsable,
    NotLiraDemandAccount,
    AlreadyHasCard,
}

/// <param name="CardId">Set when the card was issued.</param>
public sealed record IssueCardResult(IssueCardOutcome Outcome, long? CardId);
