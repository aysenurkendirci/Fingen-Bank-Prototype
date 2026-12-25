using Bank.Application.Abstractions.Repositories;
using Bank.Domain.Monitoring;
using Bank.Infrastructure.Persistence;
using Dapper;

namespace Bank.Infrastructure.Repositories.Monitoring;

/// <remarks>Works on the scope's <see cref="DbSession"/>, so an answer and the cards it stops commit together.</remarks>
public sealed class SecurityAlertRepository : ISecurityAlertRepository
{
    // The transfer may have moved to the archive (V020) and the API cannot read there; the alert is shown without it.
    private const string Select = """
        SELECT a.AlertId, a.Flags, a.CreatedAt AS FlaggedAt,
               t.Amount, t.CurrencyCode, t.Kind, t.Description, t.CreatedAt AS PaidAt,
               holder.FirstName AS RecipientFirstName, holder.LastName AS RecipientLastName, target.Iban AS RecipientIban,
               card.MerchantName,
               answer.Answer, answer.AnsweredAt
        FROM monitoring.Alerts a {0}
        LEFT JOIN payments.Transfers t ON t.TransferId = a.TransferId
        LEFT JOIN dbo.Accounts target ON target.AccountId = t.TargetAccountId
        LEFT JOIN dbo.Users holder ON holder.UserId = target.UserId
        LEFT JOIN payments.CardAuthorisations card ON card.TransferId = a.TransferId
        LEFT JOIN monitoring.AlertAnswers answer ON answer.AlertId = a.AlertId
        """;

    private readonly DbSession _session;

    public SecurityAlertRepository(DbSession session) => _session = session;

    public async Task<IReadOnlyList<SecurityAlertRow>> ListAsync(long userId, int take, CancellationToken ct = default)
    {
        var sql = string.Format(Select, string.Empty)
                  // Those still waiting for an answer first, then the rest; newest first within each.
                  + " WHERE a.UserId = @UserId"
                  + " ORDER BY CASE WHEN answer.AlertId IS NULL THEN 0 ELSE 1 END, a.AlertId DESC OFFSET 0 ROWS FETCH NEXT @Take ROWS ONLY";
        var connection = await _session.GetConnectionAsync(ct);
        return (await connection.QueryAsync<SecurityAlertRow>(
            new CommandDefinition(sql, new { UserId = userId, Take = take }, _session.Transaction, cancellationToken: ct))).AsList();
    }

    public async Task<SecurityAlertRow?> GetAsync(long userId, long alertId, CancellationToken ct = default)
    {
        var hint = _session.Transaction is null ? string.Empty : "WITH (UPDLOCK, ROWLOCK)";
        var sql = string.Format(Select, hint) + " WHERE a.AlertId = @AlertId AND a.UserId = @UserId";
        var connection = await _session.GetConnectionAsync(ct);
        return await connection.QuerySingleOrDefaultAsync<SecurityAlertRow>(
            new CommandDefinition(sql, new { AlertId = alertId, UserId = userId }, _session.Transaction, cancellationToken: ct));
    }

    public async Task AddAnswerAsync(long alertId, AlertAnswer answer, DateTime now, CancellationToken ct = default)
    {
        var connection = await _session.GetConnectionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition(
            "INSERT INTO monitoring.AlertAnswers (AlertId, Answer, AnsweredAt) VALUES (@AlertId, @Answer, @Now)",
            new { AlertId = alertId, Answer = new DbString { Value = answer.ToString(), IsAnsi = true, Length = 8 }, Now = now },
            _session.Transaction, cancellationToken: ct));
    }

    public async Task<int> BlockActiveCardsAsync(long userId, CancellationToken ct = default)
    {
        var connection = await _session.GetConnectionAsync(ct);
        return await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE dbo.Cards SET Status = 'Blocked' WHERE UserId = @UserId AND Status = 'Active'",
            new { UserId = userId }, _session.Transaction, cancellationToken: ct));
    }
}
