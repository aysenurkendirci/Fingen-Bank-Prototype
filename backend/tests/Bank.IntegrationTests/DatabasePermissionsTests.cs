using Bank.IntegrationTests.Infrastructure;
using Dapper;
using Microsoft.Data.SqlClient;

namespace Bank.IntegrationTests;

/// <summary>
/// The login the API runs with (V018, docs/adr/0017). The rest of the suite shows it can do its work; these show
/// what it cannot do.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class DatabasePermissionsTests
{
    // SQL Server's "permission was denied" error.
    private const int PermissionDenied = 229;

    private readonly ApiFactory _factory;

    public DatabasePermissionsTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task TheApiLogin_IsInTheApplicationRole_AndNoServerRole()
    {
        await using var connection = new SqlConnection(ApiFactory.ApiConnectionString);

        var (app, sysadmin, owner) = await connection.QuerySingleAsync<(int, int, int)>(
            "SELECT IS_ROLEMEMBER('fingen_app'), IS_SRVROLEMEMBER('sysadmin'), IS_ROLEMEMBER('db_owner')");

        Assert.Equal((1, 0, 0), (app, sysadmin, owner));
    }

    [Theory]
    [InlineData("UPDATE payments.LedgerEntries SET Amount = Amount WHERE 1 = 0")]
    [InlineData("DELETE FROM payments.LedgerEntries WHERE 1 = 0")]
    [InlineData("UPDATE payments.Transfers SET Amount = Amount WHERE 1 = 0")]
    [InlineData("DELETE FROM payments.Transfers WHERE 1 = 0")]
    [InlineData("DELETE FROM dbo.SchemaVersions WHERE 1 = 0")]
    public async Task PostedMoneyAndTheSchemaHistory_CannotBeRewritten(string sql)
    {
        await using var connection = new SqlConnection(ApiFactory.ApiConnectionString);

        var error = await Assert.ThrowsAsync<SqlException>(() => connection.ExecuteAsync(sql));

        Assert.Equal(PermissionDenied, error.Number);
    }

    [Theory]
    [InlineData("CREATE TABLE dbo.Intruder (Id INT)")]
    [InlineData("ALTER TABLE finance.CreditCards SET (SYSTEM_VERSIONING = OFF)")]
    [InlineData("DROP TABLE payments.LedgerEntries")]
    public async Task TheSchema_CannotBeChanged(string sql)
    {
        await using var connection = new SqlConnection(ApiFactory.ApiConnectionString);

        await Assert.ThrowsAsync<SqlException>(() => connection.ExecuteAsync(sql));
    }

    [Fact]
    public async Task ErasureStillWorks_BecauseTheProcedureRunsAsItsOwner()
    {
        var (client, userId) = await _factory.CreateUserAsync();

        var erased = await client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/me")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { password = TestUsers.Password }),
        });

        Assert.Equal(System.Net.HttpStatusCode.NoContent, erased.StatusCode);
        await using var admin = new SqlConnection(ApiFactory.ConnectionString);
        Assert.Equal(1, await admin.QuerySingleAsync<int>(
            "SELECT COUNT(*) FROM compliance.ErasedIdentities WHERE UserId = @UserId", new { UserId = userId }));
    }
}
