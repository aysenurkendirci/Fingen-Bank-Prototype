using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Bank.Application.Features.Monitoring;
using Bank.Contracts.Events;
using Bank.Contracts.Payments;
using Bank.Infrastructure.Messaging;
using Bank.IntegrationTests.Infrastructure;
using Dapper;
using MediatR;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace Bank.IntegrationTests;

/// <summary>
/// Fraud screening of completed transfers (V021, docs/adr/0020). Most tests hand the screening its command the way
/// the consumer does, so they run without a broker; the last one goes through RabbitMQ where one is available.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class TransferMonitoringTests
{
    private const string RecipientName = "TEST KULLANICI";

    private readonly ApiFactory _factory;

    public TransferMonitoringTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task ALargeFirstPayment_IsFlagged_AndTheCustomerIsTold()
    {
        var (sender, senderId, source) = await CustomerAsync(40_000m);
        var (_, _, _, targetIban) = await RecipientAsync();

        var transfer = await TransferAsync(sender, source, targetIban, 15_000m);
        var outcome = await ScreenAsync(Guid.NewGuid(), transfer.Id);

        Assert.Equal(ScreeningOutcome.Flagged, outcome);
        await using var admin = new SqlConnection(ApiFactory.ConnectionString);
        var alert = await admin.QuerySingleAsync<(long UserId, string Flags)>(
            "SELECT UserId, Flags FROM monitoring.Alerts WHERE TransferId = @Id", new { transfer.Id });
        Assert.Equal((senderId, "LargeFirstPayment"), alert);
        Assert.Equal(1, await admin.QuerySingleAsync<int>(
            "SELECT COUNT(*) FROM dbo.Notifications WHERE UserId = @UserId AND Kind = 'security' AND Title = N'Olağan dışı bir işlem'",
            new { UserId = senderId }));
    }

    [Fact]
    public async Task TheSameMessageDeliveredTwice_IsHandledOnce()
    {
        var (sender, senderId, source) = await CustomerAsync(40_000m);
        var (_, _, _, targetIban) = await RecipientAsync();
        var transfer = await TransferAsync(sender, source, targetIban, 15_000m);
        var messageId = Guid.NewGuid();

        var first = await ScreenAsync(messageId, transfer.Id);
        var second = await ScreenAsync(messageId, transfer.Id);

        Assert.Equal((ScreeningOutcome.Flagged, ScreeningOutcome.AlreadyHandled), (first, second));
        await using var admin = new SqlConnection(ApiFactory.ConnectionString);
        Assert.Equal(1, await admin.QuerySingleAsync<int>(
            "SELECT COUNT(*) FROM dbo.Notifications WHERE UserId = @UserId AND Title = N'Olağan dışı bir işlem'", new { UserId = senderId }));
    }

    [Fact]
    public async Task FivePaymentsInAFewMinutes_AreRapidSuccession_TheFourthIsNot()
    {
        var (sender, _, source) = await CustomerAsync(1_000m);
        var (_, _, _, targetIban) = await RecipientAsync();

        var transfers = new List<TransferResponse>();
        for (var i = 0; i < 5; i++)
            transfers.Add(await TransferAsync(sender, source, targetIban, 10m));

        Assert.Equal(ScreeningOutcome.Clear, await ScreenAsync(Guid.NewGuid(), transfers[3].Id));
        Assert.Equal(ScreeningOutcome.Flagged, await ScreenAsync(Guid.NewGuid(), transfers[4].Id));
    }

    [Fact]
    public async Task MovingMoneyToOnesOwnAccount_IsNotScreenedAsAPayment()
    {
        var (sender, senderId, source) = await CustomerAsync(40_000m);
        var (_, ownIban) = await TestData.AddTryAccountAsync(senderId, 0m);

        var transfer = await TransferAsync(sender, source, ownIban, 39_000m);

        Assert.Equal(ScreeningOutcome.Clear, await ScreenAsync(Guid.NewGuid(), transfer.Id));
    }

    [Fact]
    public async Task AnEventForATransferNotInTheLedger_IsMarkedHandled()
        => Assert.Equal(ScreeningOutcome.UnknownTransfer, await ScreenAsync(Guid.NewGuid(), long.MaxValue));

    [Fact]
    public async Task TheApiLogin_CannotRewriteAnAlert()
    {
        await using var connection = new SqlConnection(ApiFactory.ApiConnectionString);

        var error = await Assert.ThrowsAsync<SqlException>(
            () => connection.ExecuteAsync("UPDATE monitoring.Alerts SET Flags = Flags WHERE 1 = 0"));

        Assert.Equal(229, error.Number);
    }

    [RabbitMqFact]
    public async Task APublishedTransfer_IsPickedUpFromTheBroker_AndScreened()
    {
        var (sender, _, source) = await CustomerAsync(40_000m);
        var (_, _, _, targetIban) = await RecipientAsync();
        var transfer = await TransferAsync(sender, source, targetIban, 15_000m);

        var suffix = Guid.NewGuid().ToString("N");
        var options = Options.Create(new MessagingOptions
        {
            RabbitMq = new RabbitMqOptions { Host = Environment.GetEnvironmentVariable("RABBITMQ_HOST")!, Exchange = $"bank.events.test.{suffix}" },
            TransferMonitoring = new TransferMonitoringOptions { Queue = $"fraud-monitoring.test.{suffix}" },
        });
        using var consumer = new TransferMonitorConsumer(
            options, _factory.Services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, NullLogger<TransferMonitorConsumer>.Instance);
        await consumer.StartAsync(CancellationToken.None);

        try
        {
            var messageId = Guid.NewGuid();
            var payload = JsonSerializer.Serialize(
                new TransferCompleted(transfer.Id, transfer.SourceAccountId, 0, transfer.Amount, "TRY", DateTime.UtcNow),
                new JsonSerializerOptions(JsonSerializerDefaults.Web));

            await using var admin = new SqlConnection(ApiFactory.ConnectionString);
            var handled = false;
            for (var attempt = 0; attempt < 100 && !handled; attempt++)
            {
                // The consumer declares the queue once it is connected; until then a publish would go nowhere.
                if (attempt % 10 == 0)
                    await PublishAsync(options.Value, messageId, payload);
                await Task.Delay(100);
                handled = await admin.QuerySingleAsync<int>(
                    "SELECT COUNT(*) FROM monitoring.HandledMessages WHERE MessageId = @Id", new { Id = messageId }) == 1;
            }

            Assert.True(handled);
            Assert.Equal(1, await admin.QuerySingleAsync<int>(
                "SELECT COUNT(*) FROM monitoring.Alerts WHERE TransferId = @Id", new { transfer.Id }));
        }
        finally
        {
            await consumer.StopAsync(CancellationToken.None);
        }
    }

    private static async Task PublishAsync(MessagingOptions options, Guid messageId, string payload)
    {
        var factory = new ConnectionFactory { HostName = options.RabbitMq.Host };
        await using var connection = await factory.CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync();
        await channel.ExchangeDeclareAsync(options.RabbitMq.Exchange, ExchangeType.Topic, durable: true, autoDelete: false);
        await channel.BasicPublishAsync(
            options.RabbitMq.Exchange,
            TransferMonitorConsumer.RoutingKey,
            mandatory: false,
            new BasicProperties { MessageId = messageId.ToString(), ContentType = "application/json" },
            Encoding.UTF8.GetBytes(payload));
    }

    private async Task<ScreeningOutcome> ScreenAsync(Guid messageId, long transferId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(new ScreenTransferCommand(messageId, transferId));
    }

    private async Task<(HttpClient Client, long UserId, long AccountId)> CustomerAsync(decimal balance)
    {
        var (client, userId) = await _factory.CreateUserAsync();
        var (accountId, _) = await TestData.AddTryAccountAsync(userId, balance);
        return (client, userId, accountId);
    }

    private async Task<(HttpClient Client, long UserId, long AccountId, string Iban)> RecipientAsync()
    {
        var (client, userId) = await _factory.CreateUserAsync();
        var (accountId, iban) = await TestData.AddTryAccountAsync(userId, 0m);
        return (client, userId, accountId, iban);
    }

    private static async Task<TransferResponse> TransferAsync(HttpClient client, long source, string targetIban, decimal amount)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, "/api/transfers")
        {
            Content = JsonContent.Create(new TransferRequest(source, targetIban, RecipientName, amount, "Kira")),
        };
        message.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));

        var response = await client.SendAsync(message);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TransferResponse>())!;
    }
}
