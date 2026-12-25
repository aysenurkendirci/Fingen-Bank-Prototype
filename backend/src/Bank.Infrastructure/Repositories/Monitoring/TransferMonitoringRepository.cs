using Bank.Application.Abstractions.Repositories;
using Bank.Domain.Monitoring;
using Bank.Infrastructure.Persistence;
using Dapper;
using Microsoft.Data.SqlClient;

namespace Bank.Infrastructure.Repositories.Monitoring;

/// <remarks>Works on the scope's <see cref="DbSession"/>: marking a message handled and raising its alert commit together.</remarks>
public sealed class TransferMonitoringRepository : ITransferMonitoringRepository
{
    private readonly DbSession _session;

    public TransferMonitoringRepository(DbSession session) => _session = session;

    public async Task<bool> TryMarkHandledAsync(Guid messageId, DateTime now, CancellationToken ct = default)
    {
        // HOLDLOCK locks the id even while no row has it, so a copy handled in parallel waits for this commit.
        const string sql = """
            IF EXISTS (SELECT 1 FROM monitoring.HandledMessages WITH (UPDLOCK, HOLDLOCK) WHERE MessageId = @MessageId)
                SELECT CAST(0 AS BIT);
            ELSE
            BEGIN
                INSERT INTO monitoring.HandledMessages (MessageId, HandledAt) VALUES (@MessageId, @Now);
                SELECT CAST(1 AS BIT);
            END
            """;

        return await ExecuteScalarAsync<bool>(sql, new { MessageId = messageId, Now = now }, ct);
    }

    public async Task<ScreenedTransfer?> GetAsync(long transferId, TimeSpan window, CancellationToken ct = default)
    {
        // Both look-backs seek on IX_Transfers_User_CreatedAt, which carries the target account and the amount.
        const string sql = """
            SELECT t.TransferId, t.UserId, t.Amount, t.CurrencyCode, t.Kind,
                   debit.BalanceAfter AS SourceBalanceAfter,
                   (SELECT COUNT(*)
                    FROM payments.Transfers w
                    JOIN dbo.Accounts wt ON wt.AccountId = w.TargetAccountId
                    WHERE w.UserId = t.UserId
                      AND w.CreatedAt > DATEADD(SECOND, -@WindowSeconds, t.CreatedAt)
                      AND w.CreatedAt <= t.CreatedAt
                      AND wt.UserId <> t.UserId) AS PaymentsInWindow,
                   CAST(CASE WHEN EXISTS (
                        SELECT 1 FROM payments.Transfers p
                        WHERE p.UserId = t.UserId AND p.TargetAccountId = t.TargetAccountId AND p.TransferId < t.TransferId)
                        THEN 0 ELSE 1 END AS BIT) AS FirstPaymentToRecipient,
                   CAST(CASE WHEN target.UserId = t.UserId THEN 1 ELSE 0 END AS BIT) AS ToOwnAccount
            FROM payments.Transfers t
            JOIN payments.LedgerEntries debit ON debit.TransferId = t.TransferId AND debit.Side = 'Debit'
            JOIN dbo.Accounts target ON target.AccountId = t.TargetAccountId
            WHERE t.TransferId = @TransferId
            """;

        var connection = await _session.GetConnectionAsync(ct);
        var row = await connection.QuerySingleOrDefaultAsync<TransferRow>(new CommandDefinition(
            sql, new { TransferId = transferId, WindowSeconds = (int)window.TotalSeconds }, _session.Transaction, cancellationToken: ct));

        return row is null
            ? null
            : new ScreenedTransfer(row.TransferId, row.UserId, new TransferFacts(
                row.Amount, row.CurrencyCode, row.Kind == "Card", row.SourceBalanceAfter, row.PaymentsInWindow,
                row.FirstPaymentToRecipient, row.ToOwnAccount));
    }

    public async Task<bool> AddAlertAsync(
        long transferId, long userId, IReadOnlyList<ScreeningFlag> flags, DateTime now, CancellationToken ct = default)
    {
        const string sql = """
            IF EXISTS (SELECT 1 FROM monitoring.Alerts WITH (UPDLOCK, HOLDLOCK) WHERE TransferId = @TransferId)
                SELECT CAST(0 AS BIT);
            ELSE
            BEGIN
                INSERT INTO monitoring.Alerts (TransferId, UserId, Flags, CreatedAt) VALUES (@TransferId, @UserId, @Flags, @Now);
                SELECT CAST(1 AS BIT);
            END
            """;

        return await ExecuteScalarAsync<bool>(sql, new
        {
            TransferId = transferId,
            UserId = userId,
            Flags = new DbString { Value = string.Join(',', flags), IsAnsi = true, Length = 100 },
            Now = now,
        }, ct);
    }

    private async Task<T> ExecuteScalarAsync<T>(string sql, object parameters, CancellationToken ct)
    {
        var connection = await _session.GetConnectionAsync(ct);
        return (await connection.ExecuteScalarAsync<T>(new CommandDefinition(sql, parameters, RequireTransaction(), cancellationToken: ct)))!;
    }

    private SqlTransaction RequireTransaction()
        => _session.Transaction
           ?? throw new InvalidOperationException("Screening must run inside a unit of work; mark the command ITransactionalCommand.");

    private sealed class TransferRow
    {
        public long TransferId { get; init; }
        public long UserId { get; init; }
        public decimal Amount { get; init; }
        public string CurrencyCode { get; init; } = string.Empty;
        public string Kind { get; init; } = string.Empty;
        public decimal SourceBalanceAfter { get; init; }
        public int PaymentsInWindow { get; init; }
        public bool FirstPaymentToRecipient { get; init; }
        public bool ToOwnAccount { get; init; }
    }
}
