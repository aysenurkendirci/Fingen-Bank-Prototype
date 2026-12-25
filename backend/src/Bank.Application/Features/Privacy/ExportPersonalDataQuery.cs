using Bank.Application.Abstractions.Repositories;
using Bank.Application.Abstractions.Security;
using Bank.Application.Common;
using Bank.Application.Features.Accounts;
using Bank.Application.Features.Cards;
using Bank.Application.Features.CreditCards;
using Bank.Application.Features.InstallmentPlans;
using Bank.Application.Features.Notifications;
using Bank.Application.Features.Preferences;
using Bank.Application.Features.RecurringCashFlows;
using Bank.Application.Features.Savings;
using Bank.Application.Features.Splits;
using Bank.Contracts.Account;
using Bank.Contracts.Finance;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Bank.Application.Features.Privacy;

public sealed record ExportPersonalDataQuery : IRequest<PersonalDataExport>;

/// <summary>
/// Gathers every record held about the current user (KVKK article 11, right of access). Uses the same
/// mappings as the API endpoints, so the export holds exactly the shapes the user sees on screen.
/// </summary>
public sealed class ExportPersonalDataQueryHandler : IRequestHandler<ExportPersonalDataQuery, PersonalDataExport>
{
    // DATE parameters travel as SQL datetime, whose range starts in 1753; 1900 is safely before any real record.
    private static readonly DateOnly EarliestRecord = new(1900, 1, 1);
    private static readonly DateOnly LatestRecord = new(9999, 12, 31);

    private readonly IAuthRepository _users;
    private readonly ICreditCardRepository _cards;
    private readonly IRecurringCashFlowRepository _recurring;
    private readonly IInstallmentPlanRepository _plans;
    private readonly ITransactionHistoryRepository _history;
    private readonly IUserPreferencesRepository _preferences;
    private readonly ISavingsGoalRepository _goals;
    private readonly INotificationRepository _notifications;
    private readonly ISplitRepository _splits;
    private readonly IAccountRepository _accounts;
    private readonly IDashboardRepository _dashboard;
    private readonly ICardAuthorisationRepository _cardPayments;
    private readonly IUserSecurityRepository _security;
    private readonly ISecurityAlertRepository _alerts;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _time;
    private readonly ILogger<ExportPersonalDataQueryHandler> _logger;

    public ExportPersonalDataQueryHandler(
        IAuthRepository users,
        ICreditCardRepository cards,
        IRecurringCashFlowRepository recurring,
        IInstallmentPlanRepository plans,
        ITransactionHistoryRepository history,
        IUserPreferencesRepository preferences,
        ISavingsGoalRepository goals,
        INotificationRepository notifications,
        ISplitRepository splits,
        IAccountRepository accounts,
        IDashboardRepository dashboard,
        ICardAuthorisationRepository cardPayments,
        IUserSecurityRepository security,
        ISecurityAlertRepository alerts,
        ICurrentUser currentUser,
        TimeProvider time,
        ILogger<ExportPersonalDataQueryHandler> logger)
    {
        _users = users;
        _cards = cards;
        _recurring = recurring;
        _plans = plans;
        _history = history;
        _preferences = preferences;
        _goals = goals;
        _notifications = notifications;
        _splits = splits;
        _accounts = accounts;
        _dashboard = dashboard;
        _cardPayments = cardPayments;
        _security = security;
        _alerts = alerts;
        _currentUser = currentUser;
        _time = time;
        _logger = logger;
    }

    public async Task<PersonalDataExport> Handle(ExportPersonalDataQuery query, CancellationToken ct)
    {
        var userId = _currentUser.UserId;
        var profile = await _users.GetProfileAsync(userId, ct);
        var cards = await _cards.ListAsync(userId, ct);
        var recurring = await _recurring.ListAsync(userId, kind: null, ct);
        var plans = await InstallmentPlanMapping.ListAsync(userId, _plans, _cards, ct);
        var transactions = await _history.ListRangeAsync(userId, EarliestRecord, LatestRecord, ct);
        var preferences = await _preferences.GetAsync(userId, ct);
        var goals = await _goals.ListAsync(userId, ct);
        var notifications = await _notifications.ListAsync(userId, int.MaxValue, ct);
        var photos = await _goals.ListPhotosAsync(userId, ct);
        var splits = await _splits.ListOwnedAsync(userId, ct);
        var shareRequests = await _splits.ListRequestsAsync(userId, ct);
        var cardPayments = await _cardPayments.ListAllAsync(userId, ct);
        var bankCards = (await _dashboard.GetDashboardAsync(userId, ct)).Cards;
        var security = await _security.GetAsync(userId, ct);
        var alerts = await _alerts.ListAsync(userId, int.MaxValue, ct);
        var today = BusinessDate.Today(_time);

        // The bank's own records about the person: accounts and every movement in their ledger.
        var accounts = new List<AccountExport>();
        foreach (var account in await _accounts.ListAsync(userId, ct))
        {
            var (entries, _) = await _accounts.ListStatementAsync(account.AccountId, 1, int.MaxValue, ct);
            accounts.Add(new AccountExport(AccountMapping.ToResponse(account), entries.Select(AccountMapping.ToResponse).ToList()));
        }

        // Exports leave the system, so each one is recorded.
        _logger.LogInformation("User {UserId} exported their personal data", userId);

        return new PersonalDataExport(
            _time.GetUtcNow().UtcDateTime,
            new PersonalProfile(
                profile.TcNo, profile.FirstName, profile.LastName, profile.Email, profile.Phone,
                profile.Membership, profile.CreatedAt, profile.LastLoginAt),
            PreferencesMapping.ToResponse(preferences),
            cards.Select(CreditCardMapping.ToResponse).ToList(),
            recurring.Select(RecurringCashFlowMapping.ToResponse).ToList(),
            plans,
            transactions
                .Select(t => new HistoryTransactionResponse(t.Id, t.Date, t.Description, t.Amount, t.CurrencyCode, t.Category))
                .ToList(),
            goals.Select(g => GoalMapping.ToResponse(g, today)).ToList(),
            notifications.Select(NotificationMapping.ToResponse).ToList(),
            photos.Select(p => new GoalPhotoExport(p.GoalId, p.Photo.ContentType, Convert.ToBase64String(p.Photo.Content), p.Photo.UploadedAt)).ToList(),
            splits.Select(SplitMapping.ToResponse).ToList(),
            accounts,
            bankCards,
            cardPayments.Select(CardPaymentReasons.ToResponse).ToList(),
            shareRequests.Select(SplitMapping.ToResponse).ToList(),
            new SignInSecurityExport(security.SecondFactorEnabled, security.TotpEnabledAt, security.FailedSignIns, security.LockedUntil),
            alerts.Select(Monitoring.SecurityAlertMapping.ToResponse).ToList());
    }
}
