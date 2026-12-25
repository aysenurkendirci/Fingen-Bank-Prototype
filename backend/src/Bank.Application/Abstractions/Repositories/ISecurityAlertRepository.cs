using Bank.Domain.Monitoring;

namespace Bank.Application.Abstractions.Repositories;

/// <summary>The customer's side of the fraud alerts: reading them and answering them.</summary>
public interface ISecurityAlertRepository
{
    /// <summary>The user's alerts, newest first.</summary>
    Task<IReadOnlyList<SecurityAlertRow>> ListAsync(long userId, int take, CancellationToken ct = default);

    /// <summary>
    /// The alert, if it belongs to the user. Inside a unit of work the alert stays locked until commit, so two answers
    /// sent at once are decided one after the other.
    /// </summary>
    Task<SecurityAlertRow?> GetAsync(long userId, long alertId, CancellationToken ct = default);

    Task AddAnswerAsync(long alertId, AlertAnswer answer, DateTime now, CancellationToken ct = default);

    /// <summary>Stops every active card of the user; returns how many.</summary>
    Task<int> BlockActiveCardsAsync(long userId, CancellationToken ct = default);
}

/// <param name="Flags">The rule names as stored, comma separated.</param>
public sealed record SecurityAlertRow(
    long AlertId,
    string Flags,
    DateTime FlaggedAt,
    decimal? Amount,
    string? CurrencyCode,
    string? Kind,
    string? Description,
    DateTime? PaidAt,
    string? RecipientFirstName,
    string? RecipientLastName,
    string? RecipientIban,
    string? MerchantName,
    string? Answer,
    DateTime? AnsweredAt);
