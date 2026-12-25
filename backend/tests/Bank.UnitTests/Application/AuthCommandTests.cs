using Bank.Application.Abstractions.Repositories;
using Bank.Application.Abstractions.Security;
using Bank.Application.Common.Exceptions;
using Bank.Application.Features.Auth;
using Bank.Application.Features.Notifications;
using Bank.Contracts.Auth;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Bank.UnitTests.Application;

public sealed class AuthCommandTests
{
    private const string TcNo = "12345678901";
    private const string StoredHash = "stored-hash";

    private readonly IAuthRepository _repo = Substitute.For<IAuthRepository>();
    private readonly IPasswordHasher _hasher = Substitute.For<IPasswordHasher>();
    private readonly ITokenGenerator _tokens = Substitute.For<ITokenGenerator>();
    private readonly IRefreshTokenRepository _refreshTokens = Substitute.For<IRefreshTokenRepository>();
    private readonly ISessionPolicy _policy = Substitute.For<ISessionPolicy>();
    private readonly IBreachedPasswords _breached = Substitute.For<IBreachedPasswords>();
    private readonly IUserSecurityRepository _security = Substitute.For<IUserSecurityRepository>();
    private readonly RecordingLogger<LoginCommandHandler> _log = new();
    private readonly LoginCommandHandler _login;
    private readonly RegisterCommandHandler _register;

    private static readonly UserRow ExistingUser = new()
    {
        UserId = 7,
        TcNo = TcNo,
        FirstName = "Ayşe Nur",
        LastName = "Kendirci",
        Email = "aysenur@example.com"
    };

    public AuthCommandTests()
    {
        _policy.RefreshTokenLifetime.Returns(TimeSpan.FromHours(8));
        _policy.MaxSessionLifetime.Returns(TimeSpan.FromHours(12));
        var issuer = new RefreshTokenIssuer(_refreshTokens, _policy, TimeProvider.System);
        _security.GetAsync(Arg.Any<long>(), Arg.Any<CancellationToken>()).Returns(new UserSecurityRow());
        var notices = new Notices(Substitute.For<INotificationRepository>(), TimeProvider.System);
        _login = new LoginCommandHandler(
            _repo, _security, _hasher, Substitute.For<ISecretProtector>(), _tokens, issuer, notices,
            new FailedPasswordGuard(_security, _refreshTokens, notices, Options.Create(new SignInPolicy()), TimeProvider.System,
                new RecordingLogger<FailedPasswordGuard>()),
            TimeProvider.System, _log);
        _register = new RegisterCommandHandler(_repo, _hasher, _tokens, issuer, _breached, new RecordingLogger<RegisterCommandHandler>());
        _tokens.Generate(Arg.Any<long>()).Returns("jwt");
    }

    [Fact]
    public async Task Login_WithCorrectPassword_ReturnsTokenAndRecordsLogin()
    {
        GivenExistingUserWithPassword("correct");

        var response = await Login(new LoginRequest(TcNo, "correct"));

        Assert.Equal(7, response.UserId);
        Assert.Equal("Ayşe Nur Kendirci", response.FullName);
        Assert.Equal("jwt", response.Token);
        await _repo.Received(1).UpdateLastLoginAsync(7, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Login_WithWrongPassword_FailsWithoutRecordingLogin()
    {
        GivenExistingUserWithPassword("correct");

        await Assert.ThrowsAsync<AuthenticationFailedException>(
            () => Login(new LoginRequest(TcNo, "wrong")));

        await _repo.DidNotReceive().UpdateLastLoginAsync(Arg.Any<long>(), Arg.Any<CancellationToken>());
    }

    // Unknown users and wrong passwords must be indistinguishable to the caller,
    // otherwise the endpoint reveals which identity numbers are registered.
    [Fact]
    public async Task Login_UnknownUserAndWrongPassword_FailIdentically()
    {
        GivenExistingUserWithPassword("correct");

        var wrongPassword = await Assert.ThrowsAsync<AuthenticationFailedException>(
            () => Login(new LoginRequest(TcNo, "wrong")));
        var unknownUser = await Assert.ThrowsAsync<AuthenticationFailedException>(
            () => Login(new LoginRequest("99999999999", "anything")));

        Assert.Equal(wrongPassword.Message, unknownUser.Message);
    }

    // Answering an unknown identity number faster than a known one would let anyone time their way through
    // the list of customers; both cost a password check.
    [Fact]
    public async Task Login_UnknownUser_StillChecksAPassword()
    {
        _hasher.Hash(Arg.Any<string>()).Returns("decoy-hash");

        await Assert.ThrowsAsync<AuthenticationFailedException>(() => Login(new LoginRequest("99999999999", "anything")));

        _hasher.Received(1).Verify("anything", Arg.Any<string>());
    }

    [Fact]
    public async Task Register_WithExistingTcNo_ThrowsConflictAndCreatesNothing()
    {
        _repo.GetUserByTcOrDefaultAsync(TcNo, Arg.Any<CancellationToken>()).Returns(ExistingUser);

        await Assert.ThrowsAsync<ConflictException>(() => _register.Handle(new RegisterCommand(NewRegistration()), default));

        await _repo.DidNotReceive().CreateUserAsync(Arg.Any<NewUser>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Register_StoresHashNotPlainPassword()
    {
        _hasher.Hash("P@ssw0rd!").Returns("hashed-value");
        _repo.CreateUserAsync(Arg.Any<NewUser>(), Arg.Any<CancellationToken>())
             .Returns(ExistingUser);

        await _register.Handle(new RegisterCommand(NewRegistration()), default);

        await _repo.Received(1).CreateUserAsync(Arg.Is<NewUser>(u => u.PasswordHash == "hashed-value"), Arg.Any<CancellationToken>());
    }

    // KVKK: security events are logged, but an identity number never appears in full.
    [Fact]
    public async Task SecurityEvents_AreLogged_WithTheIdentityNumberMasked()
    {
        GivenExistingUserWithPassword("correct");

        await Assert.ThrowsAsync<AuthenticationFailedException>(() => Login(new LoginRequest(TcNo, "wrong")));
        await Assert.ThrowsAsync<AuthenticationFailedException>(() => Login(new LoginRequest("99999999990", "x")));
        await Login(new LoginRequest(TcNo, "correct"));

        Assert.Equal(3, _log.Messages.Count);
        Assert.Contains(_log.Messages, m => m.Contains("wrong password") && m.Contains("123******01"));
        Assert.Contains(_log.Messages, m => m.Contains("unknown identity number") && m.Contains("999******90"));
        Assert.DoesNotContain(_log.Messages, m => m.Contains(TcNo) || m.Contains("99999999990"));
    }

    private async Task<AuthResponse> Login(LoginRequest credentials)
        => (await _login.Handle(new LoginCommand(credentials), default)).Response;

    private void GivenExistingUserWithPassword(string password)
    {
        _repo.GetUserByTcOrDefaultAsync(TcNo, Arg.Any<CancellationToken>()).Returns(ExistingUser);
        _repo.GetCredentialsAsync(ExistingUser.UserId, Arg.Any<CancellationToken>())
             .Returns(new CredentialRow { UserId = ExistingUser.UserId, PasswordHash = StoredHash });
        _hasher.Verify(Arg.Any<string>(), StoredHash).Returns(call => call.ArgAt<string>(0) == password);
    }

    [Fact]
    public async Task Register_WithABreachedPassword_IsRefusedAndCreatesNothing()
    {
        _breached.IsBreachedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(true);

        var e = await Assert.ThrowsAsync<BadRequestException>(() => _register.Handle(new RegisterCommand(NewRegistration()), default));

        Assert.Equal(BreachedPasswordMessages.Refused, e.Message);
        await _repo.DidNotReceive().CreateUserAsync(Arg.Any<NewUser>(), Arg.Any<CancellationToken>());
    }

    // The breach list being out of reach is no reason to turn a customer away.
    [Fact]
    public async Task Register_WhenTheBreachCheckCannotAnswer_GoesAhead()
    {
        _breached.IsBreachedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((bool?)null);
        _hasher.Hash(Arg.Any<string>()).Returns("hashed-value");
        _repo.CreateUserAsync(Arg.Any<NewUser>(), Arg.Any<CancellationToken>()).Returns(ExistingUser);

        await _register.Handle(new RegisterCommand(NewRegistration()), default);

        await _repo.Received(1).CreateUserAsync(Arg.Any<NewUser>(), Arg.Any<CancellationToken>());
    }

    private static RegisterRequest NewRegistration()
        => new(TcNo, "Ayşe Nur", "Kendirci", "aysenur@example.com", "5550000000", "P@ssw0rd!", "Personal");
}

/// <summary>Keeps the rendered log lines so tests can check what would reach the log store.</summary>
internal sealed class RecordingLogger<T> : ILogger<T>
{
    public List<string> Messages { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        => Messages.Add(formatter(state, exception));
}
