using Bank.Application.Abstractions.Persistence;
using Bank.Application.Abstractions.Repositories;
using Bank.Application.Abstractions.Security;
using Bank.Application.Common.Exceptions;
using Bank.Application.Features.Auth;
using Bank.Application.Features.Notifications;
using Bank.Contracts.Monitoring;
using Bank.Domain.Monitoring;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Bank.Application.Features.Monitoring;

/// <summary>The signed-in customer's fraud alerts, newest first (docs/adr/0020).</summary>
public sealed record ListSecurityAlertsQuery : IRequest<IReadOnlyList<SecurityAlertResponse>>;

/// <summary>The customer says whether they made a flagged payment.</summary>
public sealed record AnswerSecurityAlertCommand(long AlertId, AlertAnswer Answer, string? Password) : IRequest<SecurityAlertResponse>;

public sealed class AnswerSecurityAlertCommandValidator : AbstractValidator<AnswerSecurityAlertCommand>
{
    public AnswerSecurityAlertCommandValidator()
        => RuleFor(c => c.Password)
            .NotEmpty().When(c => c.Answer == AlertAnswer.Mine)
            .WithMessage("İşlemi sizin yaptığınızı onaylamak için şifrenizi girin.")
            .OverridePropertyName("password");
}

public sealed class ListSecurityAlertsQueryHandler : IRequestHandler<ListSecurityAlertsQuery, IReadOnlyList<SecurityAlertResponse>>
{
    private const int Take = 50;

    private readonly ISecurityAlertRepository _alerts;
    private readonly ICurrentUser _currentUser;

    public ListSecurityAlertsQueryHandler(ISecurityAlertRepository alerts, ICurrentUser currentUser)
    {
        _alerts = alerts;
        _currentUser = currentUser;
    }

    public async Task<IReadOnlyList<SecurityAlertResponse>> Handle(ListSecurityAlertsQuery query, CancellationToken ct)
        => (await _alerts.ListAsync(_currentUser.UserId, Take, ct)).Select(SecurityAlertMapping.ToResponse).ToList();
}

/// <remarks>
/// Not an <c>ITransactionalCommand</c>: a wrong password has to be counted even though the answer is refused, and a
/// transaction around the whole command would roll the count back. The password is checked first, then the answer
/// and what follows from it are stored in one transaction of their own.
/// </remarks>
public sealed class AnswerSecurityAlertCommandHandler : IRequestHandler<AnswerSecurityAlertCommand, SecurityAlertResponse>
{
    private readonly ISecurityAlertRepository _alerts;
    private readonly IRefreshTokenRepository _sessions;
    private readonly IAuthRepository _users;
    private readonly IPasswordHasher _hasher;
    private readonly FailedPasswordGuard _failures;
    private readonly IUnitOfWork _unitOfWork;
    private readonly Notices _notices;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _time;
    private readonly ILogger<AnswerSecurityAlertCommandHandler> _logger;

    public AnswerSecurityAlertCommandHandler(
        ISecurityAlertRepository alerts,
        IRefreshTokenRepository sessions,
        IAuthRepository users,
        IPasswordHasher hasher,
        FailedPasswordGuard failures,
        IUnitOfWork unitOfWork,
        Notices notices,
        ICurrentUser currentUser,
        TimeProvider time,
        ILogger<AnswerSecurityAlertCommandHandler> logger)
    {
        _alerts = alerts;
        _sessions = sessions;
        _users = users;
        _hasher = hasher;
        _failures = failures;
        _unitOfWork = unitOfWork;
        _notices = notices;
        _currentUser = currentUser;
        _time = time;
        _logger = logger;
    }

    public async Task<SecurityAlertResponse> Handle(AnswerSecurityAlertCommand command, CancellationToken ct)
    {
        var userId = _currentUser.UserId;

        // Asked before the password, so a stranger's alert id costs no attempt and tells nothing.
        _ = await _alerts.GetAsync(userId, command.AlertId, ct) ?? throw new NotFoundException("Uyarı bulunamadı.");

        // "It was me" closes the alert, so it asks for the password: someone in a stolen session must not be able to
        // wave their own payments through. "It was not me" only protects the customer and asks for nothing.
        if (command.Answer == AlertAnswer.Mine)
            await VerifyPasswordAsync(userId, command.Password!, ct);

        var now = _time.GetUtcNow().UtcDateTime;
        await using (var transaction = await _unitOfWork.BeginAsync(ct))
        {
            var alert = await _alerts.GetAsync(userId, command.AlertId, ct) ?? throw new NotFoundException("Uyarı bulunamadı.");
            if (alert.Answer is not null)
                throw new ConflictException("Bu uyarıyı daha önce yanıtladınız.");

            await _alerts.AddAnswerAsync(alert.AlertId, command.Answer, now, ct);

            if (command.Answer == AlertAnswer.NotMine)
            {
                var blocked = await _alerts.BlockActiveCardsAsync(userId, ct);
                await _sessions.RevokeAllAsync(userId, now, ct);
                await _notices.PaymentDisownedAsync(userId, blocked, ct);
                _logger.LogWarning(
                    "User {UserId} disowned the payment behind alert {AlertId}; {Cards} cards blocked and every session ended",
                    userId, alert.AlertId, blocked);
            }

            await transaction.CommitAsync(ct);
        }

        var answered = await _alerts.GetAsync(userId, command.AlertId, ct);
        return SecurityAlertMapping.ToResponse(answered!);
    }

    private async Task VerifyPasswordAsync(long userId, string password, CancellationToken ct)
    {
        await _failures.EnsureNotLockedAsync(userId, ct);
        var credentials = await _users.GetCredentialsAsync(userId, ct);
        if (_hasher.Verify(password, credentials.PasswordHash))
        {
            await _failures.ClearAsync(userId, ct);
            return;
        }

        await _failures.RecordAsync(userId, ct);
        throw new BadRequestException("Şifre doğrulanamadı.");
    }
}

internal static class SecurityAlertMapping
{
    public static SecurityAlertResponse ToResponse(SecurityAlertRow row)
    {
        var card = row.Kind == "Card";
        var counterparty = card
            ? row.MerchantName
            : row.RecipientFirstName is null ? null : $"{row.RecipientFirstName} {row.RecipientLastName}";

        return new SecurityAlertResponse(
            row.AlertId,
            row.FlaggedAt,
            Reasons(row.Flags),
            row.Amount,
            row.CurrencyCode,
            counterparty,
            card ? null : row.RecipientIban,
            row.Description,
            row.PaidAt,
            card,
            row.Answer ?? "Open",
            row.AnsweredAt);
    }

    public static IReadOnlyList<string> Reasons(string flags)
        => flags.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(flag => Enum.TryParse<ScreeningFlag>(flag, out var known) ? Reason(known) : flag)
            .ToList();

    private static string Reason(ScreeningFlag flag) => flag switch
    {
        ScreeningFlag.RapidSuccession => "Birkaç dakika içinde art arda çok sayıda ödeme yapıldı.",
        ScreeningFlag.LargeFirstPayment => "Daha önce hiç para göndermediğiniz bir hesaba yüksek tutarlı ilk ödeme yapıldı.",
        ScreeningFlag.AccountEmptied => "Hesaptaki paranın neredeyse tamamı tek seferde gönderildi.",
        _ => flag.ToString(),
    };
}
