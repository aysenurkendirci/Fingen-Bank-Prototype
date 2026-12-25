using Bank.Domain.Accounts;
using Microsoft.Data.SqlClient;

namespace Bank.IntegrationTests.Infrastructure;

public static class TestData
{
    /// <summary>
    /// Accounts are opened empty through the API, and money reaches them through the payment network or a transfer;
    /// tests about something else seed funded accounts directly. The IBAN is valid, but uses a different bank code
    /// than the API so the two can never collide.
    /// </summary>
    public static async Task<(long AccountId, string Iban)> AddAccountAsync(long userId, decimal balance, string currencyCode = "TRY")
    {
        var iban = Iban.For("99998", Random.Shared.NextInt64(1, 9_999_999_999_999_999)).Value;

        await using var connection = new SqlConnection(ApiFactory.ConnectionString);
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO dbo.Accounts (UserId, AccountType, CurrencyCode, Iban, Balance)
            OUTPUT INSERTED.AccountId
            VALUES (@UserId, CASE WHEN @CurrencyCode = 'TRY' THEN 'Demand' ELSE 'ForeignCurrency' END, @CurrencyCode, @Iban, @Balance)
            """;
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.AddWithValue("@CurrencyCode", currencyCode);
        command.Parameters.AddWithValue("@Iban", iban);
        command.Parameters.AddWithValue("@Balance", balance);

        return ((long)(await command.ExecuteScalarAsync())!, iban);
    }

    /// <summary>Sets a balance directly, e.g. to empty an account a test seeded with money.</summary>
    public static async Task SetBalanceAsync(long accountId, decimal balance)
    {
        await using var connection = new SqlConnection(ApiFactory.ConnectionString);
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE dbo.Accounts SET Balance = @Balance WHERE AccountId = @AccountId";
        command.Parameters.AddWithValue("@AccountId", accountId);
        command.Parameters.AddWithValue("@Balance", balance);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>A card seeded directly, for tests about what a card does rather than how it is issued.</summary>
    public static async Task<long> AddCardAsync(long userId, long accountId, string status = "Active", string cardType = "Debit")
    {
        await using var connection = new SqlConnection(ApiFactory.ConnectionString);
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO dbo.Cards (UserId, AccountId, CardLastFour, CardType, Status, DailyLimit, MonthlyLimit)
            OUTPUT INSERTED.CardId
            VALUES (@UserId, @AccountId, '4242', @CardType, @Status, 5000, 50000)
            """;
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.AddWithValue("@AccountId", accountId);
        command.Parameters.AddWithValue("@Status", status);
        command.Parameters.AddWithValue("@CardType", cardType);

        return (long)(await command.ExecuteScalarAsync())!;
    }

    public static async Task SetCardStatusAsync(long cardId, string status)
    {
        await using var connection = new SqlConnection(ApiFactory.ConnectionString);
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE dbo.Cards SET Status = @Status WHERE CardId = @CardId";
        command.Parameters.AddWithValue("@CardId", cardId);
        command.Parameters.AddWithValue("@Status", status);
        await command.ExecuteNonQueryAsync();
    }

    public static Task<(long AccountId, string Iban)> AddTryAccountAsync(long userId, decimal balance)
        => AddAccountAsync(userId, balance);
}
