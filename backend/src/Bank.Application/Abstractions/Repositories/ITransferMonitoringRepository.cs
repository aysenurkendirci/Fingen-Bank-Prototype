using Bank.Domain.Monitoring;

namespace Bank.Application.Abstractions.Repositories;

/// <summary>The transfer facts the screening reads, and what it leaves behind.</summary>
public interface ITransferMonitoringRepository
{
    /// <summary>
    /// Records that a broker message was handled. False when it already was: delivery is at least once, and a message
    /// seen twice must not raise two alerts. The id stays locked until commit, so a copy handled at the same time by
    /// another consumer waits and then gets false.
    /// </summary>
    Task<bool> TryMarkHandledAsync(Guid messageId, DateTime now, CancellationToken ct = default);

    /// <summary>The transfer with what the rules need to know, or null if it is not in the live ledger.</summary>
    Task<ScreenedTransfer?> GetAsync(long transferId, TimeSpan window, CancellationToken ct = default);

    /// <summary>False if the transfer already has an alert.</summary>
    Task<bool> AddAlertAsync(long transferId, long userId, IReadOnlyList<ScreeningFlag> flags, DateTime now, CancellationToken ct = default);
}

public sealed record ScreenedTransfer(long TransferId, long UserId, TransferFacts Facts);
