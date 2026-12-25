using Bank.Application.Abstractions.Repositories;
using Bank.Application.Abstractions.Security;
using Bank.Application.Features.Auth;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Bank.UnitTests.Application;

public sealed class RefreshTokenIssuerTests
{
    private static readonly DateTime SignedInAt = new(2026, 3, 31, 8, 0, 0, DateTimeKind.Utc);

    private readonly IRefreshTokenRepository _tokens = Substitute.For<IRefreshTokenRepository>();
    private readonly ISessionPolicy _policy = Substitute.For<ISessionPolicy>();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(SignedInAt));

    public RefreshTokenIssuerTests()
    {
        _policy.RefreshTokenLifetime.Returns(TimeSpan.FromHours(8));
        _policy.MaxSessionLifetime.Returns(TimeSpan.FromHours(12));
    }

    private RefreshTokenIssuer Issuer => new(_tokens, _policy, _time);

    [Fact]
    public async Task ANewSession_StartsNow_AndGetsTheFullLifetime()
    {
        var issued = await Issuer.IssueAsync(7, CancellationToken.None);

        Assert.Equal(SignedInAt.AddHours(8), issued.ExpiresAt);
        await _tokens.Received(1).AddAsync(7, Arg.Any<byte[]>(), SignedInAt, SignedInAt, SignedInAt.AddHours(8), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ARefreshEarlyInTheSession_SlidesForward()
    {
        _time.Advance(TimeSpan.FromHours(1));

        var issued = await Issuer.IssueAsync(7, SignedInAt, CancellationToken.None);

        Assert.Equal(SignedInAt.AddHours(9), issued.ExpiresAt);
    }

    [Fact]
    public async Task ARefreshLateInTheSession_StopsAtTheSessionMaximum()
    {
        _time.Advance(TimeSpan.FromHours(10));

        var issued = await Issuer.IssueAsync(7, SignedInAt, CancellationToken.None);

        Assert.Equal(SignedInAt.AddHours(12), issued.ExpiresAt);
        await _tokens.Received(1).AddAsync(7, Arg.Any<byte[]>(), SignedInAt, SignedInAt.AddHours(10), SignedInAt.AddHours(12), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EveryToken_IsNew_AndOnlyItsHashIsStored()
    {
        var first = await Issuer.IssueAsync(7, CancellationToken.None);
        var second = await Issuer.IssueAsync(7, CancellationToken.None);

        Assert.NotEqual(first.Value, second.Value);
        await _tokens.Received(1).AddAsync(7, Arg.Is<byte[]>(h => h.SequenceEqual(RefreshTokenIssuer.Hash(first.Value))),
            Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }
}
