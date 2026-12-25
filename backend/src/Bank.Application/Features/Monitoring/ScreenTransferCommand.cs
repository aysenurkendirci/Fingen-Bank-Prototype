using Bank.Application.Abstractions.Repositories;
using Bank.Application.Common.Behaviors;
using Bank.Application.Features.Notifications;
using Bank.Domain.Monitoring;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Bank.Application.Features.Monitoring;

/// <summary>
/// A completed transfer arrived from the broker (docs/adr/0020). Not a request a customer can make: only the
/// event consumer sends it.
/// </summary>
/// <param name="MessageId">The broker message's id, so a message delivered twice is handled once.</param>
public sealed record ScreenTransferCommand(Guid MessageId, long TransferId) : IRequest<ScreeningOutcome>, ITransactionalCommand;

public enum ScreeningOutcome
{
    /// <summary>Looked at; nothing unusual.</summary>
    Clear,

    /// <summary>Looked at and flagged: an alert was recorded and the customer told.</summary>
    Flagged,

    /// <summary>This message was handled before.</summary>
    AlreadyHandled,

    /// <summary>The transfer is not in the live ledger, e.g. the event is older than the ledger's retention.</summary>
    UnknownTransfer,
}

public sealed class ScreenTransferCommandHandler : IRequestHandler<ScreenTransferCommand, ScreeningOutcome>
{
    private readonly ITransferMonitoringRepository _monitoring;
    private readonly Notices _notices;
    private readonly TimeProvider _time;
    private readonly ILogger<ScreenTransferCommandHandler> _logger;

    public ScreenTransferCommandHandler(
        ITransferMonitoringRepository monitoring, Notices notices, TimeProvider time, ILogger<ScreenTransferCommandHandler> logger)
    {
        _monitoring = monitoring;
        _notices = notices;
        _time = time;
        _logger = logger;
    }

    public async Task<ScreeningOutcome> Handle(ScreenTransferCommand command, CancellationToken ct)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        if (!await _monitoring.TryMarkHandledAsync(command.MessageId, now, ct))
            return ScreeningOutcome.AlreadyHandled;

        var transfer = await _monitoring.GetAsync(command.TransferId, TransferScreening.Window, ct);
        if (transfer is null)
        {
            _logger.LogWarning("Transfer {TransferId} from message {MessageId} is not in the ledger", command.TransferId, command.MessageId);
            return ScreeningOutcome.UnknownTransfer;
        }

        var flags = TransferScreening.Screen(transfer.Facts);
        if (flags.Count == 0)
            return ScreeningOutcome.Clear;

        // A second message for the same transfer (published twice by two outbox rows, say) flags it once.
        if (!await _monitoring.AddAlertAsync(transfer.TransferId, transfer.UserId, flags, now, ct))
            return ScreeningOutcome.AlreadyHandled;

        await _notices.UnusualActivityAsync(transfer.UserId, transfer.Facts.Amount, transfer.Facts.CurrencyCode, ct);
        _logger.LogInformation("Transfer {TransferId} flagged: {Flags}", transfer.TransferId, string.Join(", ", flags));
        return ScreeningOutcome.Flagged;
    }
}
