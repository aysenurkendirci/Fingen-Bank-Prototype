using System.Net.Http.Json;
using System.Security.Cryptography;
using Bank.Contracts.Finance;
using Bank.Contracts.Payments;
using Bank.Infrastructure.Housekeeping;
using Bank.IntegrationTests.Infrastructure;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;

namespace Bank.IntegrationTests;

/// <summary>
/// Moving the ledger to the archive once its retention period is over (V020, docs/adr/0019). The test clock stands
/// in 2026, so records made before 2016 in Istanbul may go and records from 2016 on stay.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class LedgerArchiveTests
{
    private static readonly DateTime Now = ApiFactory.Now.UtcDateTime;

    // 23:30 on 31 December 2015 and 00:30 on 1 January 2016 in Istanbul: an hour apart, a year apart in law. Turkey
    // was still on UTC+2 in winter then; it has kept UTC+3 all year only since autumn 2016.
    private static readonly DateTime LastHourOf2015 = new(2015, 12, 31, 21, 30, 0, DateTimeKind.Utc);
    private static readonly DateTime FirstHourOf2016 = new(2015, 12, 31, 22, 30, 0, DateTimeKind.Utc);

    private readonly ApiFactory _factory;

    public LedgerArchiveTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public void TheCutoff_IsTheStartOfTheYearTenYearsBack_InIstanbul()
    {
        // Midnight in Istanbul by the offset of the day: UTC+2 in the winter of 2016, UTC+3 since.
        Assert.Equal(new DateTime(2015, 12, 31, 22, 0, 0, DateTimeKind.Utc), HousekeepingRunner.LedgerCutoff(Now, 10));

        // On 31 December at 22:00 UTC it is already the new year in Istanbul.
        Assert.Equal(
            new DateTime(2016, 12, 31, 21, 0, 0, DateTimeKind.Utc),
            HousekeepingRunner.LedgerCutoff(new DateTime(2026, 12, 31, 22, 0, 0, DateTimeKind.Utc), 10));
    }

    [Fact]
    public async Task RecordsPastRetention_MoveToTheArchive_WithEverythingThatPointsAtThem()
    {
        var (client, userId) = await _factory.CreateUserAsync();
        var (_, friendId) = await _factory.CreateUserAsync();
        var (accountId, _) = await TestData.AddTryAccountAsync(userId, 700m);
        var (friendAccountId, _) = await TestData.AddTryAccountAsync(friendId, 300m);
        var cardId = await TestData.AddCardAsync(userId, accountId);

        await using var admin = new SqlConnection(ApiFactory.ConnectionString);
        var oldTransfer = await AddTransferAsync(admin, userId, accountId, friendAccountId, 100m, 900m, LastHourOf2015);
        var keptTransfer = await AddTransferAsync(admin, userId, accountId, friendAccountId, 200m, 700m, FirstHourOf2016);
        var oldPayment = await AddCardAnswerAsync(admin, cardId, userId, "Approved", oldTransfer, LastHourOf2015);
        var oldDecline = await AddCardAnswerAsync(admin, cardId, userId, "InsufficientFunds", null, LastHourOf2015);
        var keptDecline = await AddCardAnswerAsync(admin, cardId, userId, "InsufficientFunds", null, FirstHourOf2016);
        var settledShare = await AddPaidShareAsync(admin, friendId, friendAccountId, userId, oldTransfer);
        var oldLine = await AddStatementLineAsync(admin, accountId, LastHourOf2015);
        var keptLine = await AddStatementLineAsync(admin, accountId, FirstHourOf2016);

        // A runner of its own: the shared one may already have archived up to this year's cutoff in another test.
        var runner = ActivatorUtilities.CreateInstance<HousekeepingRunner>(_factory.Services);
        var result = await runner.RunOnceAsync(Now);

        Assert.True(result.ArchivedTransfers >= 1);
        Assert.Equal([keptTransfer], await IdsAsync(admin, "payments.Transfers", "TransferId", oldTransfer, keptTransfer));
        Assert.Equal([oldTransfer], await IdsAsync(admin, "archive.Transfers", "TransferId", oldTransfer, keptTransfer));
        Assert.Equal(2, await admin.QuerySingleAsync<int>(
            "SELECT COUNT(*) FROM archive.LedgerEntries WHERE TransferId = @Id", new { Id = oldTransfer }));
        Assert.Equal([keptDecline], await IdsAsync(admin, "payments.CardAuthorisations", "AuthorisationId", oldPayment, oldDecline, keptDecline));
        Assert.Equal([oldPayment, oldDecline],
            await IdsAsync(admin, "archive.CardAuthorisations", "AuthorisationId", oldPayment, oldDecline, keptDecline));
        Assert.Equal([keptLine], await IdsAsync(admin, "dbo.Transactions", "TransactionId", oldLine, keptLine));
        Assert.Equal([oldLine], await IdsAsync(admin, "archive.Transactions", "TransactionId", oldLine, keptLine));

        // The share is still paid; only its link to the transfer moved.
        var share = await admin.QuerySingleAsync<(string Status, long? TransferId)>(
            "SELECT Status, TransferId FROM splits.Shares WHERE ShareId = @Id", new { Id = settledShare });
        Assert.Equal(("Paid", (long?)null), share);
        Assert.Equal(oldTransfer, await admin.QuerySingleAsync<long>(
            "SELECT TransferId FROM archive.ShareSettlements WHERE ShareId = @Id", new { Id = settledShare }));

        // The customer's statement starts where the retention period starts, and the balance is untouched.
        var statement = await client.GetFromJsonAsync<PagedResponse<StatementEntryResponse>>($"/api/accounts/{accountId}/statement");
        var entry = Assert.Single(statement!.Items);
        Assert.Equal(keptTransfer, entry.TransferId);
        Assert.Equal(700m, entry.BalanceAfter);
        Assert.Equal(700m, await admin.QuerySingleAsync<decimal>(
            "SELECT Balance FROM dbo.Accounts WHERE AccountId = @Id", new { Id = accountId }));
    }

    [Fact]
    public async Task ASecondRunInTheSameYear_FindsNothingToMove()
    {
        var runner = ActivatorUtilities.CreateInstance<HousekeepingRunner>(_factory.Services);
        await runner.RunOnceAsync(Now);

        var again = await runner.RunOnceAsync(Now.AddHours(1));

        Assert.Equal((0, 0), (again.ArchivedTransfers, again.ArchivedRecords));
    }

    [Fact]
    public async Task TheApiLogin_CannotReadOrChangeTheArchive()
    {
        await using var connection = new SqlConnection(ApiFactory.ApiConnectionString);

        foreach (var sql in new[]
                 {
                     "SELECT TOP (1) TransferId FROM archive.Transfers",
                     "DELETE FROM archive.LedgerEntries WHERE 1 = 0",
                     "UPDATE archive.CardAuthorisations SET Amount = Amount WHERE 1 = 0",
                 })
        {
            var error = await Assert.ThrowsAsync<SqlException>(() => connection.ExecuteAsync(sql));
            Assert.Equal(229, error.Number);
        }
    }

    private static async Task<long[]> IdsAsync(SqlConnection connection, string table, string idColumn, params long[] ids)
        => (await connection.QueryAsync<long>(
            $"SELECT {idColumn} FROM {table} WHERE {idColumn} IN @Ids ORDER BY {idColumn}", new { Ids = ids })).ToArray();

    private static async Task<long> AddTransferAsync(
        SqlConnection connection, long userId, long from, long to, decimal amount, decimal balanceAfter, DateTime at)
    {
        var transferId = await connection.QuerySingleAsync<long>(
            """
            INSERT INTO payments.Transfers
                (UserId, IdempotencyKey, RequestHash, SourceAccountId, TargetAccountId, Amount, CurrencyCode, Description, CreatedAt)
            OUTPUT INSERTED.TransferId
            VALUES (@UserId, @Key, @Hash, @From, @To, @Amount, 'TRY', N'Kira', @At)
            """,
            new { UserId = userId, Key = Guid.NewGuid().ToString("N"), Hash = RandomNumberGenerator.GetBytes(32), From = from, To = to, Amount = amount, At = at });

        await connection.ExecuteAsync(
            """
            INSERT INTO payments.LedgerEntries (TransferId, AccountId, Side, Amount, CurrencyCode, BalanceAfter, CreatedAt)
            VALUES (@TransferId, @From, 'Debit', @Amount, 'TRY', @BalanceAfter, @At),
                   (@TransferId, @To, 'Credit', @Amount, 'TRY', @Amount, @At)
            """,
            new { TransferId = transferId, From = from, To = to, Amount = amount, BalanceAfter = balanceAfter, At = at });
        return transferId;
    }

    private static Task<long> AddCardAnswerAsync(
        SqlConnection connection, long cardId, long userId, string outcome, long? transferId, DateTime at)
        => connection.QuerySingleAsync<long>(
            """
            INSERT INTO payments.CardAuthorisations
                (CardId, UserId, Reference, RequestHash, Amount, CurrencyCode, Channel, MerchantName, Outcome, TransferId, CreatedAt)
            OUTPUT INSERTED.AuthorisationId
            VALUES (@CardId, @UserId, @Reference, @Hash, 100, 'TRY', 'InStore', N'Market', @Outcome, @TransferId, @At)
            """,
            new { CardId = cardId, UserId = userId, Reference = Guid.NewGuid().ToString("N"), Hash = RandomNumberGenerator.GetBytes(32), Outcome = outcome, TransferId = transferId, At = at });

    private static async Task<long> AddPaidShareAsync(SqlConnection connection, long ownerId, long receivingAccountId, long debtorId, long transferId)
    {
        var splitId = await connection.QuerySingleAsync<long>(
            """
            INSERT INTO splits.Splits (OwnerUserId, ReceivingAccountId, Title, TotalAmount, CurrencyCode, SpentOn, CreatedAt)
            OUTPUT INSERTED.SplitId
            VALUES (@OwnerId, @AccountId, N'Yemek', 200, 'TRY', '2015-12-30', '2015-12-30')
            """,
            new { OwnerId = ownerId, AccountId = receivingAccountId });

        return await connection.QuerySingleAsync<long>(
            """
            INSERT INTO splits.Shares (SplitId, Name, DebtorUserId, Amount, Status, TransferId, SettledAt)
            OUTPUT INSERTED.ShareId
            VALUES (@SplitId, N'Arkadaş', @DebtorId, 100, 'Paid', @TransferId, '2015-12-31')
            """,
            new { SplitId = splitId, DebtorId = debtorId, TransferId = transferId });
    }

    private static Task<long> AddStatementLineAsync(SqlConnection connection, long accountId, DateTime at)
        => connection.QuerySingleAsync<long>(
            """
            INSERT INTO dbo.Transactions (AccountId, Amount, Direction, Category, Description, CreatedAt)
            OUTPUT INSERTED.TransactionId
            VALUES (@AccountId, 100, 'Outbound', N'Transfer', N'Kira', @At)
            """,
            new { AccountId = accountId, At = at });
}
