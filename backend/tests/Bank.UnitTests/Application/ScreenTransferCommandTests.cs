using Bank.Application.Abstractions.Repositories;
using Bank.Application.Features.Monitoring;
using Bank.Application.Features.Notifications;
using Bank.Domain.Monitoring;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Bank.UnitTests.Application;

public sealed class ScreenTransferCommandTests
{
    private static readonly DateTime Now = new(2026, 3, 31, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Guid MessageId = Guid.NewGuid();

    private readonly ITransferMonitoringRepository _monitoring = Substitute.For<ITransferMonitoringRepository>();
    private readonly INotificationRepository _notifications = Substitute.For<INotificationRepository>();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(Now));

    public ScreenTransferCommandTests()
    {
        _monitoring.TryMarkHandledAsync(MessageId, Now, Arg.Any<CancellationToken>()).Returns(true);
        _monitoring.AddAlertAsync(default, default, default!, default, default).ReturnsForAnyArgs(true);
    }

    private ScreenTransferCommandHandler Handler
        => new(_monitoring, new Notices(_notifications, _time), _time, NullLogger<ScreenTransferCommandHandler>.Instance);

    private void Transfer(TransferFacts facts)
        => _monitoring.GetAsync(42, TransferScreening.Window, Arg.Any<CancellationToken>()).Returns(new ScreenedTransfer(42, 7, facts));

    [Fact]
    public async Task AFlaggedTransfer_RaisesAnAlert_AndTellsTheCustomer()
    {
        Transfer(new TransferFacts(15_000m, "TRY", false, 30_000m, 1, true, false));

        var outcome = await Handler.Handle(new ScreenTransferCommand(MessageId, 42), CancellationToken.None);

        Assert.Equal(ScreeningOutcome.Flagged, outcome);
        await _monitoring.Received(1).AddAlertAsync(
            42, 7, Arg.Is<IReadOnlyList<ScreeningFlag>>(f => f.SequenceEqual(new[] { ScreeningFlag.LargeFirstPayment })), Now, Arg.Any<CancellationToken>());
        await _notifications.Received(1).AddAsync(
            Arg.Is<NewNotification>(n => n.UserId == 7 && n.Kind == "security" && n.Body.Contains("15.000,00 TL")), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AClearTransfer_LeavesNothingBehind_ButTheHandledMark()
    {
        Transfer(new TransferFacts(150m, "TRY", false, 30_000m, 1, false, false));

        var outcome = await Handler.Handle(new ScreenTransferCommand(MessageId, 42), CancellationToken.None);

        Assert.Equal(ScreeningOutcome.Clear, outcome);
        await _monitoring.DidNotReceiveWithAnyArgs().AddAlertAsync(default, default, default!, default, default);
        await _notifications.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
    }

    [Fact]
    public async Task AMessageSeenBefore_IsNotScreenedAgain()
    {
        _monitoring.TryMarkHandledAsync(MessageId, Now, Arg.Any<CancellationToken>()).Returns(false);

        var outcome = await Handler.Handle(new ScreenTransferCommand(MessageId, 42), CancellationToken.None);

        Assert.Equal(ScreeningOutcome.AlreadyHandled, outcome);
        await _monitoring.DidNotReceiveWithAnyArgs().GetAsync(default, default, default);
    }

    [Fact]
    public async Task ATransferAlreadyFlaggedByAnotherMessage_DoesNotTellTheCustomerTwice()
    {
        Transfer(new TransferFacts(15_000m, "TRY", false, 30_000m, 1, true, false));
        _monitoring.AddAlertAsync(default, default, default!, default, default).ReturnsForAnyArgs(false);

        var outcome = await Handler.Handle(new ScreenTransferCommand(MessageId, 42), CancellationToken.None);

        Assert.Equal(ScreeningOutcome.AlreadyHandled, outcome);
        await _notifications.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
    }

    [Fact]
    public async Task AnUnknownTransfer_IsMarkedHandled_SoItIsNotRetriedForever()
    {
        var outcome = await Handler.Handle(new ScreenTransferCommand(MessageId, 42), CancellationToken.None);

        Assert.Equal(ScreeningOutcome.UnknownTransfer, outcome);
        await _monitoring.Received(1).TryMarkHandledAsync(MessageId, Now, Arg.Any<CancellationToken>());
    }
}
