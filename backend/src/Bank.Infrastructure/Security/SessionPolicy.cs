using Bank.Application.Abstractions.Security;
using Microsoft.Extensions.Configuration;

namespace Bank.Infrastructure.Security;

/// <summary>Session settings read from configuration.</summary>
public sealed class SessionPolicy : ISessionPolicy
{
    // A working day: long enough that an open session survives a lunch break, short enough that a lost device
    // is not signed in for days.
    private const int DefaultRefreshTokenHours = 8;

    // ASVS 3.3.2 (level 2): a session that is in use still asks for the password again at least every 12 hours.
    private const int DefaultMaxSessionHours = 12;

    public SessionPolicy(IConfiguration config)
    {
        RefreshTokenLifetime = TimeSpan.FromHours(config.GetValue<int?>("Session:RefreshTokenHours") ?? DefaultRefreshTokenHours);
        MaxSessionLifetime = TimeSpan.FromHours(config.GetValue<int?>("Session:MaxSessionHours") ?? DefaultMaxSessionHours);

        if (MaxSessionLifetime < RefreshTokenLifetime)
            throw new InvalidOperationException("Session:MaxSessionHours cannot be shorter than Session:RefreshTokenHours.");
    }

    public TimeSpan RefreshTokenLifetime { get; }

    public TimeSpan MaxSessionLifetime { get; }
}
