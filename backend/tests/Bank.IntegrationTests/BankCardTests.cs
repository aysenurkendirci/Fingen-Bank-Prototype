using System.Net;
using System.Net.Http.Json;
using Bank.Contracts.Cards;
using Bank.Contracts.Dashboard;
using Bank.Contracts.Notifications;
using Bank.IntegrationTests.Infrastructure;

namespace Bank.IntegrationTests;

[Collection(ApiCollection.Name)]
public sealed class BankCardTests
{
    private readonly ApiFactory _factory;

    public BankCardTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Settings_AreSaved_AndShownWithTheCard()
    {
        var (client, cardId) = await UserWithCardAsync();

        var response = await client.PutAsJsonAsync($"/api/cards/{cardId}/settings", new CardSettingsRequest(false, true, 2_500m, 20_000m));
        var card = (await client.GetFromJsonAsync<List<CardItem>>("/api/cards"))!.Single(c => c.CardId == cardId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((false, true), (card.Settings!.Contactless, card.Settings.OnlineUse));
        Assert.Equal((2_500m, 20_000m), (card.Limits!.DailyLimit, card.Limits.MonthlyLimit));
    }

    [Fact]
    public async Task MonthlyLimitBelowDaily_Returns400()
    {
        var (client, cardId) = await UserWithCardAsync();

        var response = await client.PutAsJsonAsync($"/api/cards/{cardId}/settings", new CardSettingsRequest(true, true, 10_000m, 5_000m));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Card_CanBeBlockedAndOpenedAgain()
    {
        var (client, cardId) = await UserWithCardAsync();

        var blocked = await (await client.PostAsync($"/api/cards/{cardId}/block", null)).Content.ReadFromJsonAsync<CardSettingsResponse>();
        var opened = await (await client.PostAsync($"/api/cards/{cardId}/unblock", null)).Content.ReadFromJsonAsync<CardSettingsResponse>();

        Assert.Equal("Blocked", blocked!.Status);
        Assert.Equal("Active", opened!.Status);
    }

    [Fact]
    public async Task CancelledCard_CannotBeReopened()
    {
        var (client, cardId) = await UserWithCardAsync(status: "Cancelled");

        var response = await client.PostAsync($"/api/cards/{cardId}/unblock", null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task SomeoneElsesCard_LooksMissing()
    {
        var (_, cardId) = await UserWithCardAsync();
        var stranger = await _factory.CreateAuthenticatedClientAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PostAsync($"/api/cards/{cardId}/block", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await stranger.PutAsJsonAsync($"/api/cards/{cardId}/settings", new CardSettingsRequest(true, true, 0m, 0m))).StatusCode);
    }

    [Fact]
    public async Task ADebitCard_IsIssuedOnALiraDemandAccount_ActiveWithTheDefaultLimits_AndAnnounced()
    {
        var (client, userId) = await _factory.CreateUserAsync();
        var (accountId, _) = await TestData.AddTryAccountAsync(userId, 0m);

        var response = await client.PostAsJsonAsync("/api/cards", new IssueDebitCardRequest(accountId));
        var issued = await response.Content.ReadFromJsonAsync<CardSettingsResponse>();
        var listed = (await client.GetFromJsonAsync<List<CardItem>>("/api/cards"))!.Single();
        var feed = await client.GetFromJsonAsync<NotificationFeedResponse>("/api/notifications");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(("Active", true, true, 20_000m, 100_000m),
            (issued!.Status, issued.Contactless, issued.OnlineUse, issued.DailyLimit, issued.MonthlyLimit));
        Assert.Equal((issued.Id, accountId, "Debit"), (listed.CardId, listed.AccountId, listed.CardType));
        Assert.Matches(@"^\*{4} \*{4} \*{4} \d{4}$", listed.CardNoMasked);
        Assert.Equal("Banka kartınız hazır", Assert.Single(feed!.Items).Title);
    }

    [Fact]
    public async Task AnAccountHasOneCard_UntilThatCardIsCancelled()
    {
        var (client, userId) = await _factory.CreateUserAsync();
        var (accountId, _) = await TestData.AddTryAccountAsync(userId, 0m);
        var existing = await TestData.AddCardAsync(userId, accountId);

        var second = await client.PostAsJsonAsync("/api/cards", new IssueDebitCardRequest(accountId));
        await TestData.SetCardStatusAsync(existing, "Cancelled");
        var replacement = await client.PostAsJsonAsync("/api/cards", new IssueDebitCardRequest(accountId));

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal(HttpStatusCode.Created, replacement.StatusCode);
    }

    [Fact]
    public async Task OnlyALiraDemandAccount_GetsADebitCard()
    {
        var (client, userId) = await _factory.CreateUserAsync();
        var (dollars, _) = await TestData.AddAccountAsync(userId, 0m, "USD");

        var response = await client.PostAsJsonAsync("/api/cards", new IssueDebitCardRequest(dollars));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<List<CardItem>>("/api/cards"))!);
    }

    [Fact]
    public async Task SomeoneElsesAccount_GetsNoCard_AndLooksMissing()
    {
        var (_, ownerId) = await _factory.CreateUserAsync();
        var (accountId, _) = await TestData.AddTryAccountAsync(ownerId, 0m);
        var stranger = await _factory.CreateAuthenticatedClientAsync();

        var response = await stranger.PostAsJsonAsync("/api/cards", new IssueDebitCardRequest(accountId));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task ClosingAnAccount_CancelsItsCard()
    {
        var (client, userId) = await _factory.CreateUserAsync();
        await TestData.AddTryAccountAsync(userId, 0m);
        var (closing, _) = await TestData.AddTryAccountAsync(userId, 0m);
        var issued = await (await client.PostAsJsonAsync("/api/cards", new IssueDebitCardRequest(closing)))
            .Content.ReadFromJsonAsync<CardSettingsResponse>();

        var closed = await client.PostAsync($"/api/accounts/{closing}/close", null);
        var card = (await client.GetFromJsonAsync<List<CardItem>>("/api/cards"))!.Single(c => c.CardId == issued!.Id);

        Assert.Equal(HttpStatusCode.NoContent, closed.StatusCode);
        Assert.Equal("Cancelled", card.Status);
    }

    private async Task<(HttpClient Client, long CardId)> UserWithCardAsync(string status = "Active")
    {
        var (client, userId) = await _factory.CreateUserAsync();
        var (accountId, _) = await TestData.AddTryAccountAsync(userId, 0m);
        return (client, await TestData.AddCardAsync(userId, accountId, status));
    }
}
