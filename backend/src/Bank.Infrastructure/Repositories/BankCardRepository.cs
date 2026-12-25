using Bank.Application.Abstractions.Repositories;
using Bank.Domain.Cards;
using Bank.Infrastructure.Persistence;
using Dapper;

namespace Bank.Infrastructure.Repositories;

/// <summary>Settings of issued cards in dbo.Cards.</summary>
public sealed class BankCardRepository : IBankCardRepository
{
    private readonly SqlConnectionFactory _connections;
    // Issuing a card is a command and joins its unit of work; the other calls open their own connection.
    private readonly DbSession _session;

    public BankCardRepository(SqlConnectionFactory connections, DbSession session)
    {
        _connections = connections;
        _session = session;
    }

    public async Task<BankCard?> GetAsync(long userId, long cardId, CancellationToken ct = default)
    {
        const string sql = """
            SELECT CardId, UserId, Status, Contactless, OnlineUse, DailyLimit, MonthlyLimit
            FROM dbo.Cards
            WHERE CardId = @CardId AND UserId = @UserId
            """;

        await using var connection = await _connections.OpenAsync(ct);
        var row = await connection.QuerySingleOrDefaultAsync<CardRow>(
            new CommandDefinition(sql, new { CardId = cardId, UserId = userId }, cancellationToken: ct));

        return row is null
            ? null
            : new BankCard(row.CardId, row.UserId, Enum.Parse<BankCardStatus>(row.Status),
                           row.Contactless, row.OnlineUse, row.DailyLimit, row.MonthlyLimit);
    }

    public async Task UpdateAsync(BankCard card, CancellationToken ct = default)
    {
        const string sql = """
            UPDATE dbo.Cards
            SET Status = @Status, Contactless = @Contactless, OnlineUse = @OnlineUse,
                DailyLimit = @DailyLimit, MonthlyLimit = @MonthlyLimit
            WHERE CardId = @Id AND UserId = @UserId
            """;

        await using var connection = await _connections.OpenAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition(sql, new
        {
            card.Id,
            card.UserId,
            Status = card.Status.ToString(),
            card.Contactless,
            card.OnlineUse,
            card.DailyLimit,
            card.MonthlyLimit
        }, cancellationToken: ct));
    }

    public async Task<IssueCardResult> IssueDebitCardAsync(NewDebitCard card, CancellationToken ct = default)
    {
        // A debit card spends lira from a demand account. A goal's savings account is not one (money leaves it only
        // through the goal), nor is a foreign currency account. One card per account that is not cancelled.
        const string sql = """
            DECLARE @Type VARCHAR(20), @Currency CHAR(3), @Status VARCHAR(10);

            SELECT @Type = AccountType, @Currency = CurrencyCode, @Status = Status
            FROM dbo.Accounts WITH (UPDLOCK, ROWLOCK)
            WHERE AccountId = @AccountId AND UserId = @UserId;

            IF @Type IS NULL SELECT 1 AS Outcome, CAST(NULL AS BIGINT) AS CardId;
            ELSE IF @Status <> 'Active' SELECT 2, NULL;
            ELSE IF @Type <> 'Demand' OR @Currency <> 'TRY' SELECT 3, NULL;
            ELSE IF EXISTS (SELECT 1 FROM dbo.Cards WHERE AccountId = @AccountId AND CardType = 'Debit' AND Status <> 'Cancelled')
                SELECT 4, NULL;
            ELSE
            BEGIN
                INSERT INTO dbo.Cards (UserId, AccountId, CardLastFour, CardType, IsVirtual, DailyLimit, MonthlyLimit)
                VALUES (@UserId, @AccountId, @LastFour, 'Debit', 0, @DailyLimit, @MonthlyLimit);
                SELECT 0, CAST(SCOPE_IDENTITY() AS BIGINT);
            END
            """;

        var transaction = _session.Transaction
                          ?? throw new InvalidOperationException("Issuing a card must run inside a unit of work; mark the command ITransactionalCommand.");
        var connection = await _session.GetConnectionAsync(ct);
        var (outcome, cardId) = await connection.QuerySingleAsync<(int, long?)>(new CommandDefinition(sql, new
        {
            card.UserId,
            card.AccountId,
            LastFour = new DbString { Value = card.LastFour, IsAnsi = true, IsFixedLength = true, Length = 4 },
            card.DailyLimit,
            card.MonthlyLimit,
        }, transaction, cancellationToken: ct));

        return new IssueCardResult(outcome switch
        {
            0 => IssueCardOutcome.Issued,
            1 => IssueCardOutcome.AccountNotFound,
            2 => IssueCardOutcome.AccountNotUsable,
            3 => IssueCardOutcome.NotLiraDemandAccount,
            _ => IssueCardOutcome.AlreadyHasCard,
        }, cardId);
    }

    private sealed class CardRow
    {
        public long CardId { get; init; }
        public long UserId { get; init; }
        public string Status { get; init; } = string.Empty;
        public bool Contactless { get; init; }
        public bool OnlineUse { get; init; }
        public decimal DailyLimit { get; init; }
        public decimal MonthlyLimit { get; init; }
    }
}
