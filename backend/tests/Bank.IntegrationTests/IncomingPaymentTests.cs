using System.Net;
using System.Net.Http.Json;
using Bank.Contracts.Finance;
using Bank.Contracts.Payments;
using Bank.Contracts.Savings;
using Bank.IntegrationTests.Infrastructure;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;

namespace Bank.IntegrationTests;

/// <summary>The clearing system delivering money from other banks (docs/adr/0021).</summary>
[Collection(ApiCollection.Name)]
public sealed class IncomingPaymentTests
{
    private const string Url = "/api/payment-network/incoming";
    private const string Holder = "Test Kullanıcı";
    private const string SenderIban = "TR330006100519786457841326";

    private readonly ApiFactory _factory;

    public IncomingPaymentTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task MoneyFromAnotherBank_IsCredited_FromTheClearingAccount_AndTheCustomerIsTold()
    {
        var (client, userId) = await _factory.CreateUserAsync();
        var (accountId, iban) = await TestData.AddAccountAsync(userId, 100m);
        var clearingBefore = await ClearingBalanceAsync();

        var response = await DeliverAsync(Payment(iban, 25_000m, description: "Aralık maaşı"));
        var answer = await response.Content.ReadFromJsonAsync<IncomingPaymentResponse>();
        var statement = await client.GetFromJsonAsync<PagedResponse<StatementEntryResponse>>($"/api/accounts/{accountId}/statement");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((true, "Credited"), (answer!.Credited, answer.Outcome));
        Assert.Equal(25_100m, await BalanceAsync(accountId));
        Assert.Equal(clearingBefore - 25_000m, await ClearingBalanceAsync());
        var entry = Assert.Single(statement!.Items);
        Assert.Equal(("Credit", 25_000m, "ACME Yazılım A.Ş.: Aralık maaşı"), (entry.Side, entry.Amount, entry.Description));
        Assert.Null(entry.CounterpartyIban);
        Assert.Contains("Hesabınıza para geldi", await NotificationTitlesAsync(userId));
    }

    [Fact]
    public async Task TheSameReference_GetsTheFirstAnswer_AndTheMoneyArrivesOnce()
    {
        var (_, userId) = await _factory.CreateUserAsync();
        var (accountId, iban) = await TestData.AddAccountAsync(userId, 0m);
        var payment = Payment(iban, 1_000m);

        var first = await (await DeliverAsync(payment)).Content.ReadFromJsonAsync<IncomingPaymentResponse>();
        var resend = await DeliverAsync(payment);
        var again = await resend.Content.ReadFromJsonAsync<IncomingPaymentResponse>();

        Assert.Equal(first!.TransferId, again!.TransferId);
        Assert.Equal("true", resend.Headers.GetValues("Idempotent-Replayed").Single());
        Assert.Equal(1_000m, await BalanceAsync(accountId));
    }

    [Fact]
    public async Task AReferenceReused_ForADifferentPayment_IsRejected()
    {
        var (_, userId) = await _factory.CreateUserAsync();
        var (accountId, iban) = await TestData.AddAccountAsync(userId, 0m);
        var payment = Payment(iban, 1_000m);

        await DeliverAsync(payment);
        var reused = await DeliverAsync(payment with { Amount = 9_000m });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, reused.StatusCode);
        Assert.Equal(1_000m, await BalanceAsync(accountId));
    }

    [Theory]
    [InlineData("name")]
    [InlineData("iban")]
    [InlineData("currency")]
    [InlineData("frozen")]
    public async Task APaymentTheBankCannotTake_IsAnsweredWithTheReason_AndMovesNothing(string problem)
    {
        var (_, userId) = await _factory.CreateUserAsync();
        var (accountId, iban) = await TestData.AddAccountAsync(userId, 0m);
        if (problem == "frozen")
            await SetStatusAsync(accountId, "Frozen");
        var payment = problem switch
        {
            "name" => Payment(iban, 500m) with { RecipientName = "Başka Biri" },
            "iban" => Payment("TR750009900000000000000099", 500m),
            "currency" => Payment(iban, 500m) with { CurrencyCode = "USD" },
            _ => Payment(iban, 500m),
        };
        var clearingBefore = await ClearingBalanceAsync();

        var response = await DeliverAsync(payment);
        var answer = await response.Content.ReadFromJsonAsync<IncomingPaymentResponse>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(answer!.Credited);
        Assert.Null(answer.TransferId);
        Assert.Equal(problem switch
        {
            "name" => "NameMismatch",
            "iban" => "UnknownAccount",
            "currency" => "CurrencyNotSupported",
            _ => "AccountNotUsable",
        }, answer.Outcome);
        Assert.Equal(0m, await BalanceAsync(accountId));
        Assert.Equal(clearingBefore, await ClearingBalanceAsync());
    }

    [Fact]
    public async Task TheClearingAccount_IsNoRecipient()
    {
        var response = await DeliverAsync(Payment("TR539999900000000000000002", 500m) with { RecipientName = "FinGen FAST Takas" });

        Assert.Equal("UnknownAccount", (await response.Content.ReadFromJsonAsync<IncomingPaymentResponse>())!.Outcome);
    }

    [Fact]
    public async Task ASalaryFromAnotherBank_FeedsAnAutoSaveRule()
    {
        var (client, userId) = await _factory.CreateUserAsync();
        var (salaryAccount, salaryIban) = await TestData.AddAccountAsync(userId, 0m);
        var goal = await (await client.PostAsJsonAsync("/api/goals", new GoalRequest("Tatil", 50_000m, null, null)))
            .Content.ReadFromJsonAsync<GoalResponse>();
        await client.PutAsJsonAsync($"/api/goals/{goal!.Id}/auto-save", new AutoSaveRequest(salaryAccount, "Percent", 10m, 10_000m));

        await DeliverAsync(Payment(salaryIban, 30_000m, description: "Maaş"));

        var saved = (await client.GetFromJsonAsync<List<GoalResponse>>("/api/goals"))!.Single();
        Assert.Equal(3_000m, saved.SavedAmount);
        Assert.Equal(27_000m, await BalanceAsync(salaryAccount));
    }

    [Fact]
    public async Task WithoutTheKey_TheNetworkIsRefused_AndWithoutConfiguration_TheEndpointDoesNotExist()
    {
        var (_, userId) = await _factory.CreateUserAsync();
        var (_, iban) = await TestData.AddAccountAsync(userId, 0m);
        var customer = await _factory.CreateAuthenticatedClientAsync();
        await using var unconfigured = _factory.WithWebHostBuilder(b => b.UseSetting("PaymentNetwork:ApiKey", ""));

        var signedIn = await customer.PostAsJsonAsync(Url, Payment(iban, 10m));
        var wrongKey = await DeliverAsync(Payment(iban, 10m), key: "not-the-key");
        var missing = await DeliverAsync(Payment(iban, 10m), host: unconfigured);

        Assert.Equal(HttpStatusCode.Unauthorized, signedIn.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongKey.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task AnInvalidIban_IsAMalformedRequest()
    {
        var response = await DeliverAsync(Payment("TR000000000000000000000000", 10m));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static IncomingPaymentRequest Payment(string iban, decimal amount, string? description = null)
        => new($"fast-{Guid.NewGuid():N}"[..36], iban, Holder, "ACME Yazılım A.Ş.", SenderIban, amount, "TRY", description);

    private Task<HttpResponseMessage> DeliverAsync(
        IncomingPaymentRequest payment, string key = ApiFactory.PaymentNetworkKey, WebApplicationFactory<Program>? host = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Url) { Content = JsonContent.Create(payment) };
        request.Headers.Add("X-Payment-Network-Key", key);
        return (host ?? _factory).CreateClient().SendAsync(request);
    }

    private static async Task<decimal> BalanceAsync(long accountId)
    {
        await using var connection = new SqlConnection(ApiFactory.ConnectionString);
        return await connection.QuerySingleAsync<decimal>("SELECT Balance FROM dbo.Accounts WHERE AccountId = @AccountId", new { AccountId = accountId });
    }

    private static async Task<decimal> ClearingBalanceAsync()
    {
        await using var connection = new SqlConnection(ApiFactory.ConnectionString);
        return await connection.QuerySingleAsync<decimal>("SELECT Balance FROM dbo.Accounts WHERE Iban = 'TR539999900000000000000002'");
    }

    private static async Task SetStatusAsync(long accountId, string status)
    {
        await using var connection = new SqlConnection(ApiFactory.ConnectionString);
        await connection.ExecuteAsync("UPDATE dbo.Accounts SET Status = @Status WHERE AccountId = @AccountId", new { AccountId = accountId, Status = status });
    }

    private static async Task<List<string>> NotificationTitlesAsync(long userId)
    {
        await using var connection = new SqlConnection(ApiFactory.ConnectionString);
        return (await connection.QueryAsync<string>("SELECT Title FROM dbo.Notifications WHERE UserId = @UserId", new { UserId = userId })).ToList();
    }
}
