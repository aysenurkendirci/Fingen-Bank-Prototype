using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Bank.Contracts.Auth;
using Bank.Contracts.Cards;
using Bank.Contracts.Finance;
using Bank.Contracts.Payments;
using Bank.Domain.Accounts;
using Bank.IntegrationTests.Infrastructure;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;

namespace Bank.IntegrationTests;

/// <summary>The card processor asking the bank about payments (docs/adr/0018), and the customer seeing them.</summary>
[Collection(ApiCollection.Name)]
public sealed class CardPaymentTests
{
    private const string Url = "/api/card-network/authorisations";
    private const string SettlementIban = "TR809999900000000000000001";

    private readonly ApiFactory _factory;

    public CardPaymentTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task AnApprovedPayment_TakesTheMoney_IntoTheLedger_AndTellsTheCustomer()
    {
        var (client, userId, accountId, cardId) = await CustomerWithCardAsync(1_000m);

        var response = await AuthoriseAsync(Payment(cardId, 249.90m, merchant: "MİGROS KADIKÖY"));
        var answer = await response.Content.ReadFromJsonAsync<CardAuthorisationResponse>();
        var statement = await client.GetFromJsonAsync<PagedResponse<StatementEntryResponse>>($"/api/accounts/{accountId}/statement");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(answer!.Approved);
        Assert.Equal(750.10m, await BalanceAsync(accountId));
        var entry = Assert.Single(statement!.Items);
        Assert.Equal(("Debit", 249.90m, "Kart: MİGROS KADIKÖY"), (entry.Side, entry.Amount, entry.Description));
        Assert.Null(entry.CounterpartyIban);
        Assert.Contains("Kartla ödeme", await NotificationTitlesAsync(userId));
    }

    [Fact]
    public async Task TheSameReference_GetsTheFirstAnswer_AndTheMoneyIsTakenOnce()
    {
        var (_, _, accountId, cardId) = await CustomerWithCardAsync(1_000m);
        var payment = Payment(cardId, 100m);

        var first = await (await AuthoriseAsync(payment)).Content.ReadFromJsonAsync<CardAuthorisationResponse>();
        var retry = await AuthoriseAsync(payment);
        var again = await retry.Content.ReadFromJsonAsync<CardAuthorisationResponse>();

        Assert.Equal(first!.AuthorisationId, again!.AuthorisationId);
        Assert.Equal("true", retry.Headers.GetValues("Idempotent-Replayed").Single());
        Assert.Equal(900m, await BalanceAsync(accountId));
    }

    [Fact]
    public async Task TheSameReference_ForADifferentPayment_Returns422()
    {
        var (_, _, _, cardId) = await CustomerWithCardAsync(1_000m);
        var payment = Payment(cardId, 100m);
        await AuthoriseAsync(payment);

        var reused = await AuthoriseAsync(payment with { Amount = 200m });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, reused.StatusCode);
    }

    [Fact]
    public async Task ARefusal_IsAnAnswer_ThatMovesNoMoney_AndTheCustomerSeesWhy()
    {
        var (client, userId, accountId, cardId) = await CustomerWithCardAsync(1_000m);
        await client.PutAsJsonAsync($"/api/cards/{cardId}/settings", new CardSettingsRequest(true, OnlineUse: false, 5_000m, 50_000m));

        var response = await AuthoriseAsync(Payment(cardId, 100m, channel: "Online"));
        var answer = await response.Content.ReadFromJsonAsync<CardAuthorisationResponse>();
        var payments = await client.GetFromJsonAsync<List<CardPaymentResponse>>($"/api/cards/{cardId}/payments");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((false, "OnlineDisabled"), (answer!.Approved, answer.Outcome));
        Assert.Equal(1_000m, await BalanceAsync(accountId));
        Assert.Equal("Kartınızda internet alışverişi kapalı.", Assert.Single(payments!).Reason);
        Assert.Contains("Kart ödemesi onaylanmadı", await NotificationTitlesAsync(userId));
    }

    [Theory]
    [InlineData("Blocked", "Debit", "TRY", 100, "CardBlocked")]
    [InlineData("Active", "Credit", "TRY", 100, "CardTypeNotSupported")]
    [InlineData("Active", "Debit", "GBP", 100, "CurrencyNotSupported")]
    [InlineData("Active", "Debit", "TRY", 5_000.01, "DailyLimitExceeded")]
    [InlineData("Active", "Debit", "TRY", 1_000.01, "InsufficientFunds")]
    public async Task EachRuleOfTheCard_IsApplied(string status, string cardType, string currency, decimal amount, string outcome)
    {
        var (_, userId) = await _factory.CreateUserAsync();
        var (accountId, _) = await TestData.AddAccountAsync(userId, 1_000m);
        var cardId = await TestData.AddCardAsync(userId, accountId, status, cardType);

        var answer = await (await AuthoriseAsync(Payment(cardId, amount) with { CurrencyCode = currency }))
            .Content.ReadFromJsonAsync<CardAuthorisationResponse>();

        Assert.Equal(outcome, answer!.Outcome);
        Assert.Equal(1_000m, await BalanceAsync(accountId));
    }

    [Fact]
    public async Task PaymentsArrivingTogether_CannotPassTheDailyLimitBetweenThem()
    {
        var (_, _, accountId, cardId) = await CustomerWithCardAsync(100_000m);

        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
            (await (await AuthoriseAsync(Payment(cardId, 1_000m))).Content.ReadFromJsonAsync<CardAuthorisationResponse>())!));

        Assert.Equal(5, answers.Count(a => a.Approved));
        Assert.All(answers.Where(a => !a.Approved), a => Assert.Equal("DailyLimitExceeded", a.Outcome));
        Assert.Equal(95_000m, await BalanceAsync(accountId));
    }

    [Fact]
    public async Task CardPayments_DoNotUseUpTheTransferLimit()
    {
        using var bank = _factory.WithWebHostBuilder(b => b
            .UseSetting("Banking:TransferLimits:TRY:Daily", "1000")
            .UseSetting("Banking:TransferLimits:TRY:PerTransfer", "1000"));
        var (client, userId) = await bank.CreateUserAsync();
        var (accountId, _) = await TestData.AddAccountAsync(userId, 5_000m);
        var cardId = await TestData.AddCardAsync(userId, accountId);
        var (_, otherId) = await bank.CreateUserAsync();
        var (_, otherIban) = await TestData.AddAccountAsync(otherId, 0m);

        await AuthoriseAsync(Payment(cardId, 900m), bank);
        var transfer = await TransferAsync(client, accountId, otherIban, "TEST KULLANICI", 800m);

        Assert.Equal(HttpStatusCode.Created, transfer.StatusCode);
    }

    [Fact]
    public async Task TheSettlementAccount_CannotBeSentMoney_AndItsOwnerCannotSignIn()
    {
        var (client, userId) = await _factory.CreateUserAsync();
        var (accountId, _) = await TestData.AddAccountAsync(userId, 100m);

        var transfer = await TransferAsync(client, accountId, SettlementIban, "FinGen Kart Takas", 10m);
        var problem = await transfer.Content.ReadFromJsonAsync<ProblemDetails>();
        var signIn = await _factory.CreateClient().PostAsJsonAsync("/api/auth/login", new LoginRequest("00000000000", "AA=="));

        Assert.Equal(HttpStatusCode.BadRequest, transfer.StatusCode);
        Assert.Equal(FundsTransfer.RecipientMismatch, problem!.Detail);
        Assert.NotEqual(HttpStatusCode.OK, signIn.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong-key")]
    public async Task WithoutTheProcessorsKey_NothingIsAuthorised(string? key)
    {
        var (customer, _, accountId, cardId) = await CustomerWithCardAsync(1_000m);
        var request = new HttpRequestMessage(HttpMethod.Post, Url) { Content = JsonContent.Create(Payment(cardId, 10m)) };
        if (key is not null)
            request.Headers.Add("X-Card-Network-Key", key);

        // A customer's own sign-in is not the processor's key either.
        var refused = await customer.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal(1_000m, await BalanceAsync(accountId));
    }

    [Fact]
    public async Task WithoutAProcessorConfigured_TheEndpointDoesNotExist()
    {
        using var noProcessor = _factory.WithWebHostBuilder(b => b.UseSetting("CardNetwork:ApiKey", ""));
        var (_, _, _, cardId) = await CustomerWithCardAsync(1_000m);

        var response = await AuthoriseAsync(Payment(cardId, 10m), noProcessor);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task AnUnknownCard_Returns404()
        => Assert.Equal(HttpStatusCode.NotFound, (await AuthoriseAsync(Payment(long.MaxValue, 10m))).StatusCode);

    [Fact]
    public async Task OtherCustomers_CannotSeeTheCardsPayments()
    {
        var (_, _, _, cardId) = await CustomerWithCardAsync(1_000m);
        await AuthoriseAsync(Payment(cardId, 10m));
        var stranger = await _factory.CreateAuthenticatedClientAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/cards/{cardId}/payments")).StatusCode);
    }

    [Fact]
    public async Task AnAnswer_CannotBeRewrittenByTheApi()
    {
        await using var connection = new SqlConnection(ApiFactory.ApiConnectionString);

        var error = await Assert.ThrowsAsync<SqlException>(
            () => connection.ExecuteAsync("UPDATE payments.CardAuthorisations SET Outcome = 'Approved' WHERE 1 = 0"));

        Assert.Equal(229, error.Number);
    }

    private async Task<(HttpClient Client, long UserId, long AccountId, long CardId)> CustomerWithCardAsync(decimal balance)
    {
        var (client, userId) = await _factory.CreateUserAsync();
        var (accountId, _) = await TestData.AddAccountAsync(userId, balance);
        var cardId = await TestData.AddCardAsync(userId, accountId);
        return (client, userId, accountId, cardId);
    }

    private static CardAuthorisationRequest Payment(long cardId, decimal amount, string channel = "InStore", string merchant = "KAHVECİ")
        => new(cardId, $"ref-{Guid.NewGuid():N}"[..36], amount, "TRY", channel, merchant);

    private Task<HttpResponseMessage> AuthoriseAsync(CardAuthorisationRequest payment, WebApplicationFactory<Program>? host = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Url) { Content = JsonContent.Create(payment) };
        request.Headers.Add("X-Card-Network-Key", ApiFactory.CardNetworkKey);
        return (host ?? _factory).CreateClient().SendAsync(request);
    }

    private static Task<HttpResponseMessage> TransferAsync(HttpClient client, long source, string iban, string name, decimal amount)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/transfers")
        {
            Content = JsonContent.Create(new TransferRequest(source, iban, name, amount, "Deneme")),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        return client.SendAsync(request);
    }

    private static async Task<decimal> BalanceAsync(long accountId)
    {
        await using var connection = new SqlConnection(ApiFactory.ConnectionString);
        return await connection.QuerySingleAsync<decimal>("SELECT Balance FROM dbo.Accounts WHERE AccountId = @AccountId", new { AccountId = accountId });
    }

    private static async Task<List<string>> NotificationTitlesAsync(long userId)
    {
        await using var connection = new SqlConnection(ApiFactory.ConnectionString);
        return (await connection.QueryAsync<string>("SELECT Title FROM dbo.Notifications WHERE UserId = @UserId", new { UserId = userId })).ToList();
    }
}
