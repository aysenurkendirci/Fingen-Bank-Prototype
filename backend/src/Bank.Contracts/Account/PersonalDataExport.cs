using Bank.Contracts.Cards;
using Bank.Contracts.Dashboard;
using Bank.Contracts.Finance;
using Bank.Contracts.Monitoring;
using Bank.Contracts.Notifications;
using Bank.Contracts.Payments;
using Bank.Contracts.Savings;
using Bank.Contracts.Splits;

namespace Bank.Contracts.Account;

/// <summary>
/// Everything the platform stores about the requesting user, for the KVKK right of access (article 11).
/// </summary>
public sealed record PersonalDataExport(
    DateTime ExportedAt,
    PersonalProfile Profile,
    PreferencesResponse Preferences,
    IReadOnlyList<CreditCardResponse> CreditCards,
    IReadOnlyList<RecurringCashFlowResponse> RecurringCashFlows,
    IReadOnlyList<InstallmentPlanResponse> InstallmentPlans,
    IReadOnlyList<HistoryTransactionResponse> Transactions,
    IReadOnlyList<GoalResponse> SavingsGoals,
    IReadOnlyList<NotificationResponse> Notifications,
    IReadOnlyList<GoalPhotoExport> GoalPhotos,
    IReadOnlyList<SplitResponse> Splits,
    IReadOnlyList<AccountExport> Accounts,
    IReadOnlyList<CardItem> BankCards,
    IReadOnlyList<CardPaymentResponse> CardPayments,
    IReadOnlyList<ShareRequestResponse> ShareRequests,
    SignInSecurityExport SignInSecurity,
    IReadOnlyList<SecurityAlertResponse> SecurityAlerts
);

/// <summary>A bank account with every movement in its ledger, oldest last as on screen.</summary>
public sealed record AccountExport(AccountResponse Account, IReadOnlyList<StatementEntryResponse> Statement);

/// <summary>What is kept about signing in: the second factor (never its key) and the wrong-password counter.</summary>
public sealed record SignInSecurityExport(bool SecondFactorEnabled, DateTime? SecondFactorEnabledAt, int FailedSignIns, DateTime? LockedUntil);

/// <summary>A photo the customer put on a goal, as uploaded.</summary>
public sealed record GoalPhotoExport(long GoalId, string ContentType, string Base64, DateTime UploadedAt);

public sealed record PersonalProfile(
    string TcNo,
    string FirstName,
    string LastName,
    string Email,
    string Phone,
    string Membership,
    DateTime RegisteredAt,
    DateTime? LastLoginAt
);
