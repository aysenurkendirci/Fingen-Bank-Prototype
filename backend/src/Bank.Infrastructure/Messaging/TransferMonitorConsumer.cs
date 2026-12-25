using System.Text.Json;
using Bank.Application.Features.Monitoring;
using Bank.Contracts.Events;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Bank.Infrastructure.Messaging;

/// <summary>
/// Takes completed transfers off the broker and screens them for fraud (docs/adr/0020). It runs next to the API
/// but only through the broker: a slow or failing screening never holds up a transfer, and the consumer could move
/// to a service of its own without a change to the publisher.
/// </summary>
/// <remarks>
/// Messages are acknowledged after the screening commits. One that fails is tried once more; one that fails again,
/// or cannot be read at all, goes to the dead-letter queue so it does not hold up the ones behind it. If the broker
/// goes away the consumer reconnects by itself and the broker hands out whatever was not acknowledged.
/// </remarks>
public sealed class TransferMonitorConsumer : BackgroundService
{
    public const string RoutingKey = "payments.transfer-completed";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly RabbitMqOptions _broker;
    private readonly TransferMonitoringOptions _options;
    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _time;
    private readonly ILogger<TransferMonitorConsumer> _logger;

    public TransferMonitorConsumer(
        IOptions<MessagingOptions> options, IServiceScopeFactory scopes, TimeProvider time, ILogger<TransferMonitorConsumer> logger)
    {
        _broker = options.Value.RabbitMq;
        _options = options.Value.TransferMonitoring;
        _scopes = scopes;
        _time = time;
        _logger = logger;
    }

    public string DeadLetterQueue => $"{_options.Queue}.dead-letter";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ConsumeUntilDisconnectedAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _logger.LogError(e, "Transfer monitoring lost the broker; reconnecting");
            }

            await Task.Delay(_options.ReconnectDelay, _time, stoppingToken);
        }
    }

    private async Task ConsumeUntilDisconnectedAsync(CancellationToken ct)
    {
        // Recovery is done here rather than by the client, so there is one way back after any failure.
        var factory = new ConnectionFactory
        {
            HostName = _broker.Host,
            Port = _broker.Port,
            VirtualHost = _broker.VirtualHost,
            UserName = _broker.UserName,
            Password = _broker.Password,
            ClientProvidedName = "bank-api-transfer-monitoring",
            AutomaticRecoveryEnabled = false,
        };

        await using var connection = await factory.CreateConnectionAsync(ct);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: ct);

        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.ChannelShutdownAsync += (_, _) =>
        {
            closed.TrySetResult();
            return Task.CompletedTask;
        };

        await DeclareAsync(channel, ct);
        await channel.BasicQosAsync(0, _options.Prefetch, global: false, ct);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, delivery) => HandleAsync(channel, delivery, ct);
        await channel.BasicConsumeAsync(_options.Queue, autoAck: false, consumer, ct);

        _logger.LogInformation("Transfer monitoring is consuming {Queue}", _options.Queue);
        await closed.Task.WaitAsync(ct);
    }

    private async Task DeclareAsync(IChannel channel, CancellationToken ct)
    {
        await channel.ExchangeDeclareAsync(_broker.Exchange, ExchangeType.Topic, durable: true, autoDelete: false, cancellationToken: ct);

        await channel.ExchangeDeclareAsync(DeadLetterQueue, ExchangeType.Fanout, durable: true, autoDelete: false, cancellationToken: ct);
        await channel.QueueDeclareAsync(DeadLetterQueue, durable: true, exclusive: false, autoDelete: false, cancellationToken: ct);
        await channel.QueueBindAsync(DeadLetterQueue, DeadLetterQueue, routingKey: string.Empty, cancellationToken: ct);

        await channel.QueueDeclareAsync(
            _options.Queue, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?> { ["x-dead-letter-exchange"] = DeadLetterQueue },
            cancellationToken: ct);
        await channel.QueueBindAsync(_options.Queue, _broker.Exchange, RoutingKey, cancellationToken: ct);
    }

    private async Task HandleAsync(IChannel channel, BasicDeliverEventArgs delivery, CancellationToken ct)
    {
        if (!Guid.TryParse(delivery.BasicProperties.MessageId, out var messageId) || !TryReadTransferId(delivery.Body, out var transferId))
        {
            _logger.LogWarning("Transfer monitoring could not read message {MessageId}; dead-lettered", delivery.BasicProperties.MessageId);
            await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: false, ct);
            return;
        }

        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ISender>().Send(new ScreenTransferCommand(messageId, transferId), ct);
            await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Once more after a database hiccup; a second failure is not a hiccup.
            _logger.LogError(e, "Screening transfer {TransferId} from message {MessageId} failed", transferId, messageId);
            await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: !delivery.Redelivered, ct);
        }
    }

    public static bool TryReadTransferId(ReadOnlyMemory<byte> body, out long transferId)
    {
        transferId = 0;
        try
        {
            var completed = JsonSerializer.Deserialize<TransferCompleted>(body.Span, Json);
            if (completed is null || completed.TransferId <= 0)
                return false;

            transferId = completed.TransferId;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
