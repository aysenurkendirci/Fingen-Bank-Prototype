using System.Text;
using Bank.Infrastructure.Messaging;

namespace Bank.UnitTests.Infrastructure;

public sealed class TransferMonitorConsumerTests
{
    [Fact]
    public void TheTransferId_IsReadFromThePublishedPayload()
    {
        // The shape the outbox writes: web defaults, camelCase.
        var body = """{"transferId":981,"sourceAccountId":1,"targetAccountId":2,"amount":15000.0,"currencyCode":"TRY","occurredAt":"2026-03-31T09:00:00Z"}""";

        Assert.True(TransferMonitorConsumer.TryReadTransferId(Encoding.UTF8.GetBytes(body), out var transferId));
        Assert.Equal(981, transferId);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"transferId":0}""")]
    [InlineData("""{"amount":1}""")]
    [InlineData("null")]
    public void AnUnreadablePayload_IsRefused_SoItCanBeDeadLettered(string body)
        => Assert.False(TransferMonitorConsumer.TryReadTransferId(Encoding.UTF8.GetBytes(body), out _));
}
