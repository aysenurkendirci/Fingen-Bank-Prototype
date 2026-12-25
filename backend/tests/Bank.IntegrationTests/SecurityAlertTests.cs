using System.Net;
using System.Net.Http.Json;
using Bank.Application.Features.Monitoring;
using Bank.Contracts.Account;
using Bank.Contracts.Monitoring;
using Bank.Contracts.Payments;
using Bank.IntegrationTests.Infrastructure;
using Dapper;
using MediatR;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;

namespace Bank.IntegrationTests;

/// <summary>The customer reads their fraud alerts and answers them (V022, docs/adr/0020).</summary>
[Collection(ApiCollection.Name)]
public sealed class SecurityAlertTests
{
    private const string Url = "/api/security-alerts";

    private readonly ApiFactory _factory;

    public SecurityAlertTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task TheCustomer_SeesWhatWasFlagged_AndWhy()
    {
        var (client, _, alertId) = await FlaggedCustomerAsync();

        var alert = Assert.Single((await client.GetFromJsonAsync<List<SecurityAlertResponse>>(Url))!);

        Assert.Equal(alertId, alert.Id);
        Assert.Equal("Open", alert.Status);
        Assert.Equal(15_000m, alert.Amount);
        Assert.Equal("Test Kullanıcı", alert.Counterparty);
        Assert.False(alert.CardPayment);
        Assert.Contains("ilk ödeme", Assert.Single(alert.Reasons));
    }

    [Fact]
    public async Task SomeoneElsesAlert_CanBeNeitherSeenNorAnswered()
    {
        var (_, _, alertId) = await FlaggedCustomerAsync();
        var stranger = await _factory.CreateAuthenticatedClientAsync();

        Assert.Empty((await stranger.GetFromJsonAsync<List<SecurityAlertResponse>>(Url))!);
        var response = await AnswerAsync(stranger, alertId, "NotMine");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task ItWasMe_NeedsThePassword_AWrongOneCounts_AndTheAlertIsAnsweredOnce()
    {
        var (client, userId, alertId) = await FlaggedCustomerAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await AnswerAsync(client, alertId, "Mine")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AnswerAsync(client, alertId, "Mine", "wrong-password-1")).StatusCode);
        await using (var admin = new SqlConnection(ApiFactory.ConnectionString))
            Assert.Equal(1, await admin.QuerySingleAsync<int>("SELECT FailedSignIns FROM dbo.UserSecurity WHERE UserId = @UserId", new { UserId = userId }));

        var answered = await AnswerAsync(client, alertId, "Mine", TestUsers.Password);
        var again = await AnswerAsync(client, alertId, "NotMine");

        Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
        Assert.Equal("Mine", (await answered.Content.ReadFromJsonAsync<SecurityAlertResponse>())!.Status);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task ItWasNotMe_StopsTheCards_EndsEverySession_AndTellsTheCustomer()
    {
        var (client, userId, alertId) = await FlaggedCustomerAsync();
        var (accountId, _) = await TestData.AddTryAccountAsync(userId, 0m);
        var active = await TestData.AddCardAsync(userId, accountId);
        var cancelled = await TestData.AddCardAsync(userId, accountId, status: "Cancelled");

        var response = await AnswerAsync(client, alertId, "NotMine");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("NotMine", (await response.Content.ReadFromJsonAsync<SecurityAlertResponse>())!.Status);
        await using var admin = new SqlConnection(ApiFactory.ConnectionString);
        var cards = (await admin.QueryAsync<(long, string)>(
            "SELECT CardId, Status FROM dbo.Cards WHERE CardId IN @Ids ORDER BY CardId", new { Ids = new[] { active, cancelled } })).ToList();
        Assert.Equal([(active, "Blocked"), (cancelled, "Cancelled")], cards);
        Assert.Equal(0, await admin.QuerySingleAsync<int>(
            "SELECT COUNT(*) FROM dbo.RefreshTokens WHERE UserId = @UserId AND RevokedAt IS NULL", new { UserId = userId }));
        Assert.Contains("1 kartınız geçici olarak kapatıldı", await admin.QuerySingleAsync<string>(
            "SELECT Body FROM dbo.Notifications WHERE UserId = @UserId AND Title = N'İşlemi bildirdiniz'", new { UserId = userId }));
    }

    [Fact]
    public async Task TheDataExport_HoldsTheAlerts()
    {
        var (client, _, alertId) = await FlaggedCustomerAsync();

        var export = await client.GetFromJsonAsync<PersonalDataExport>("/api/me/data-export");

        Assert.Equal(alertId, Assert.Single(export!.SecurityAlerts).Id);
    }

    private static Task<HttpResponseMessage> AnswerAsync(HttpClient client, long alertId, string answer, string? password = null)
        => client.PostAsJsonAsync($"{Url}/{alertId}/answer", new AnswerSecurityAlertRequest(answer, password));

    /// <summary>A customer whose large first payment was screened and flagged.</summary>
    private async Task<(HttpClient Client, long UserId, long AlertId)> FlaggedCustomerAsync()
    {
        var (client, userId) = await _factory.CreateUserAsync();
        var (source, _) = await TestData.AddTryAccountAsync(userId, 40_000m);
        var (_, recipientId) = await _factory.CreateUserAsync();
        var (_, targetIban) = await TestData.AddTryAccountAsync(recipientId, 0m);

        var message = new HttpRequestMessage(HttpMethod.Post, "/api/transfers")
        {
            Content = JsonContent.Create(new TransferRequest(source, targetIban, "TEST KULLANICI", 15_000m, "Kira")),
        };
        message.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        var transfer = (await (await client.SendAsync(message)).Content.ReadFromJsonAsync<TransferResponse>())!;

        await using (var scope = _factory.Services.CreateAsyncScope())
            Assert.Equal(
                ScreeningOutcome.Flagged,
                await scope.ServiceProvider.GetRequiredService<ISender>().Send(new ScreenTransferCommand(Guid.NewGuid(), transfer.Id)));

        await using var admin = new SqlConnection(ApiFactory.ConnectionString);
        var alertId = await admin.QuerySingleAsync<long>("SELECT AlertId FROM monitoring.Alerts WHERE TransferId = @Id", new { transfer.Id });
        return (client, userId, alertId);
    }
}
