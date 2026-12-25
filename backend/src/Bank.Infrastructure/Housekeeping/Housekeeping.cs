using Bank.Infrastructure.Persistence;
using Dapper;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Bank.Infrastructure.Housekeeping;

public sealed class HousekeepingOptions
{
    public const string Section = "Housekeeping";

    public bool Enabled { get; init; } = true;
    public TimeSpan Interval { get; init; } = TimeSpan.FromHours(1);

    /// <summary>Expired refresh tokens are kept this long, so a reused old token can still be recognised.</summary>
    public int RefreshTokenRetentionDays { get; init; } = 30;

    /// <summary>Published events are kept this long, for tracing a delivery after the fact.</summary>
    public int PublishedEventRetentionDays { get; init; } = 7;

    /// <summary>Notifications the customer has read are kept this long; unread ones are never removed.</summary>
    public int ReadNotificationRetentionDays { get; init; } = 90;

    /// <summary>
    /// How long the identity number of an erased customer is kept: eight years, the period the anti money
    /// laundering law sets for identity records after the relationship ends (5549 sayılı Kanun, article 8).
    /// After that nothing justifies keeping it under KVKK.
    /// </summary>
    public int ErasedIdentityRetentionYears { get; init; } = 8;

    /// <summary>
    /// How long transfers and the ledger stay in the live tables: ten years from the end of the year they were made
    /// in (TTK article 82). After that they move to the archive (docs/adr/0019).
    /// </summary>
    public int LedgerRetentionYears { get; init; } = 10;

    /// <summary>Ids of broker messages the fraud screening handled; only needed while a copy could still be redelivered.</summary>
    public int HandledMessageRetentionDays { get; init; } = 7;

    /// <summary>Fraud alerts are kept as long as the anti money laundering law keeps transaction records (5549 sayılı Kanun, article 8).</summary>
    public int FraudAlertRetentionYears { get; init; } = 8;

    /// <summary>Rows removed per statement, so one run never holds long locks on a busy table.</summary>
    public int BatchSize { get; init; } = 1_000;
}

public sealed record HousekeepingResult(
    int RefreshTokens, int PublishedEvents, int ReadNotifications, int ErasedIdentities, int HandledMessages, int FraudAlerts,
    int ArchivedTransfers, int ArchivedRecords)
{
    public bool DidAnything
        => RefreshTokens + PublishedEvents + ReadNotifications + ErasedIdentities + HandledMessages + FraudAlerts
           + ArchivedTransfers + ArchivedRecords > 0;
}

/// <summary>
/// Removes rows that have done their job: refresh tokens long past expiry, events the broker already received,
/// notifications read long ago, broker message ids the fraud screening no longer needs, old fraud alerts, and the
/// identity numbers of erased customers once their retention period is over.
/// None of them is history a customer relies on; left alone they only grow. Deletes run in small batches.
/// The ledger is not deleted: past its retention period it moves to the archive.
/// </summary>
public sealed class HousekeepingRunner
{
    private static readonly TimeZoneInfo Istanbul = TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");

    private readonly SqlConnectionFactory _connections;
    private readonly HousekeepingOptions _options;

    // The ledger cutoff moves once a year. Once everything before it is archived nothing new can fall behind it,
    // since rows are stamped by the database clock, so later runs that year skip the scan.
    private DateTime _ledgerArchivedBefore = DateTime.MinValue;

    public HousekeepingRunner(SqlConnectionFactory connections, IOptions<HousekeepingOptions> options)
    {
        _connections = connections;
        _options = options.Value;
    }

    public async Task<HousekeepingResult> RunOnceAsync(DateTime nowUtc, CancellationToken ct = default)
    {
        await using var connection = await _connections.OpenAsync(ct);

        // A token points at the one that replaced it; that link is cleared first so the delete never trips over it.
        const string tokens = """
            DECLARE @Old TABLE (TokenId BIGINT PRIMARY KEY);
            INSERT INTO @Old SELECT TOP (@Batch) TokenId FROM dbo.RefreshTokens WHERE ExpiresAt < @Cutoff;

            UPDATE dbo.RefreshTokens SET ReplacedByTokenId = NULL WHERE ReplacedByTokenId IN (SELECT TokenId FROM @Old);
            DELETE FROM dbo.RefreshTokens WHERE TokenId IN (SELECT TokenId FROM @Old);
            SELECT @@ROWCOUNT;
            """;

        const string events = """
            DELETE TOP (@Batch) FROM messaging.OutboxMessages WHERE PublishedAt < @Cutoff;
            SELECT @@ROWCOUNT;
            """;

        const string notifications = """
            DELETE TOP (@Batch) FROM dbo.Notifications WHERE ReadAt < @Cutoff;
            SELECT @@ROWCOUNT;
            """;

        var removedTokens = await DeleteInBatchesAsync(connection, tokens, nowUtc.AddDays(-_options.RefreshTokenRetentionDays), ct);
        var removedEvents = await DeleteInBatchesAsync(connection, events, nowUtc.AddDays(-_options.PublishedEventRetentionDays), ct);
        var removedNotifications = await DeleteInBatchesAsync(
            connection, notifications, nowUtc.AddDays(-_options.ReadNotificationRetentionDays), ct);

        // The ledger the erased customer took part in stays: it is the other side's record too. Only the identity
        // number kept apart is removed.
        const string erasedIdentities = """
            DELETE TOP (@Batch) FROM compliance.ErasedIdentities WHERE ErasedAt < @Cutoff;
            SELECT @@ROWCOUNT;
            """;
        var removedIdentities = await DeleteInBatchesAsync(
            connection, erasedIdentities, nowUtc.AddYears(-_options.ErasedIdentityRetentionYears), ct);

        const string handledMessages = """
            DELETE TOP (@Batch) FROM monitoring.HandledMessages WHERE HandledAt < @Cutoff;
            SELECT @@ROWCOUNT;
            """;
        var removedMessages = await DeleteInBatchesAsync(
            connection, handledMessages, nowUtc.AddDays(-_options.HandledMessageRetentionDays), ct);

        const string alerts = """
            DELETE TOP (@Batch) FROM monitoring.Alerts WHERE CreatedAt < @Cutoff;
            SELECT @@ROWCOUNT;
            """;
        var removedAlerts = await DeleteInBatchesAsync(connection, alerts, nowUtc.AddYears(-_options.FraudAlertRetentionYears), ct);

        var (archivedTransfers, archivedRecords) = await ArchiveLedgerAsync(connection, nowUtc, ct);

        return new HousekeepingResult(
            removedTokens, removedEvents, removedNotifications, removedIdentities, removedMessages, removedAlerts,
            archivedTransfers, archivedRecords);
    }

    /// <summary>
    /// The first moment that is still inside the ledger's retention period. A record made in 2016 is kept until the
    /// end of 2026, so in 2027 everything before 1 January 2017, Istanbul time, may go.
    /// </summary>
    public static DateTime LedgerCutoff(DateTime nowUtc, int retentionYears)
    {
        var localYear = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), Istanbul).Year;
        var startOfYear = new DateTime(localYear - retentionYears, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);
        return TimeZoneInfo.ConvertTimeToUtc(startOfYear, Istanbul);
    }

    private async Task<(int Transfers, int Records)> ArchiveLedgerAsync(
        System.Data.Common.DbConnection connection, DateTime nowUtc, CancellationToken ct)
    {
        var cutoff = LedgerCutoff(nowUtc, _options.LedgerRetentionYears);
        if (cutoff <= _ledgerArchivedBefore)
            return (0, 0);

        int transfers = 0, records = 0;
        while (true)
        {
            var batch = await connection.QuerySingleAsync<ArchiveBatch>(new CommandDefinition(
                "payments.ArchiveLedger",
                new { Cutoff = cutoff, Now = nowUtc, BatchSize = _options.BatchSize },
                commandType: System.Data.CommandType.StoredProcedure,
                cancellationToken: ct));
            transfers += batch.Transfers;
            records += batch.OtherRecords;
            if (!batch.More)
                break;
        }

        _ledgerArchivedBefore = cutoff;
        return (transfers, records);
    }

    private sealed record ArchiveBatch(int Transfers, int OtherRecords, bool More);

    private async Task<int> DeleteInBatchesAsync(System.Data.Common.DbConnection connection, string sql, DateTime cutoff, CancellationToken ct)
    {
        var total = 0;
        while (true)
        {
            var removed = await connection.ExecuteScalarAsync<int>(
                new CommandDefinition(sql, new { Cutoff = cutoff, Batch = _options.BatchSize }, cancellationToken: ct));
            total += removed;
            if (removed < _options.BatchSize)
                return total;
        }
    }
}

/// <summary>Runs the housekeeping once an hour for as long as the API is up.</summary>
public sealed class HousekeepingService : BackgroundService
{
    private readonly HousekeepingRunner _runner;
    private readonly HousekeepingOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<HousekeepingService> _logger;

    public HousekeepingService(
        HousekeepingRunner runner, IOptions<HousekeepingOptions> options, TimeProvider time, ILogger<HousekeepingService> logger)
    {
        _runner = runner;
        _options = options.Value;
        _time = time;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var result = await _runner.RunOnceAsync(_time.GetUtcNow().UtcDateTime, stoppingToken);
                if (result.DidAnything)
                    _logger.LogInformation(
                        "Housekeeping removed {RefreshTokens} expired refresh tokens, {PublishedEvents} published events, {ReadNotifications} read notifications, {ErasedIdentities} erased identities, {HandledMessages} handled message ids and {FraudAlerts} fraud alerts past retention, and archived {ArchivedTransfers} transfers and {ArchivedRecords} other ledger records",
                        result.RefreshTokens, result.PublishedEvents, result.ReadNotifications, result.ErasedIdentities,
                        result.HandledMessages, result.FraudAlerts, result.ArchivedTransfers, result.ArchivedRecords);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // An outage only postpones the clean-up; the rows are still there next time.
                _logger.LogError(e, "Housekeeping failed");
            }

            await Task.Delay(_options.Interval, _time, stoppingToken);
        }
    }
}
