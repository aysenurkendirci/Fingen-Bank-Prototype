using Bank.Application.Abstractions.Repositories;
using Bank.Domain.Cards;
using Bank.Infrastructure.Persistence;
using Dapper;
using Microsoft.Data.SqlClient;

namespace Bank.Infrastructure.Repositories.Payments;

/// <remarks>Works on the scope's <see cref="DbSession"/>, so an authorisation and its ledger posting commit together.</remarks>
public sealed class CardAuthorisationRepository : ICardAuthorisationRepository
{
    private const string Select = """
        SELECT a.AuthorisationId, a.CardId, a.UserId, a.Reference, a.RequestHash, a.Amount, a.CurrencyCode, a.Channel,
               a.MerchantName, a.Outcome, a.TransferId, a.CreatedAt
        FROM payments.CardAuthorisations a {0}
        """;

    // The Istanbul day and month as UTC ranges, worked out once so the index can seek to them.
    private const string IstanbulPeriods = """
        DECLARE @NowLocal DATETIME2 = CAST(SYSUTCDATETIME() AT TIME ZONE 'UTC' AT TIME ZONE 'Turkey Standard Time' AS DATETIME2);
        DECLARE @DayLocal DATETIME2 = CAST(CAST(@NowLocal AS DATE) AS DATETIME2);
        DECLARE @MonthLocal DATETIME2 = DATEADD(DAY, 1 - DAY(@DayLocal), @DayLocal);
        DECLARE @DayFromUtc DATETIME2 = CAST(@DayLocal AT TIME ZONE 'Turkey Standard Time' AT TIME ZONE 'UTC' AS DATETIME2);
        DECLARE @MonthFromUtc DATETIME2 = CAST(@MonthLocal AT TIME ZONE 'Turkey Standard Time' AT TIME ZONE 'UTC' AS DATETIME2);
        """;

    private readonly DbSession _session;

    public CardAuthorisationRepository(DbSession session) => _session = session;

    public async Task<StoredAuthorisation?> FindByReferenceAsync(string reference, CancellationToken ct = default)
    {
        // HOLDLOCK keeps the reference locked even when no row exists yet: a retry arriving while the first request
        // runs waits here, then finds its answer.
        var sql = string.Format(Select, "WITH (UPDLOCK, HOLDLOCK)") + " WHERE a.Reference = @Reference";
        return await QuerySingleAsync<StoredAuthorisation>(sql, new { Reference = Ansi(reference, 64) }, RequireTransaction(), ct);
    }

    public async Task<CardForAuthorisation?> LockCardAsync(long cardId, CancellationToken ct = default)
    {
        const string sql = """
            SELECT CardId, UserId, AccountId, CardType, Status, Contactless, OnlineUse, DailyLimit, MonthlyLimit
            FROM dbo.Cards WITH (UPDLOCK, ROWLOCK)
            WHERE CardId = @CardId
            """;

        var row = await QuerySingleAsync<CardRow>(sql, new { CardId = cardId }, RequireTransaction(), ct);
        return row is null
            ? null
            : new CardForAuthorisation(
                new BankCard(row.CardId, row.UserId, Enum.Parse<BankCardStatus>(row.Status), row.Contactless, row.OnlineUse, row.DailyLimit, row.MonthlyLimit),
                row.AccountId,
                row.CardType == "Debit");
    }

    public async Task<long> SettlementAccountIdAsync(string currencyCode, CancellationToken ct = default)
    {
        var id = await QuerySingleAsync<long?>(
            "SELECT AccountId FROM dbo.Accounts WHERE AccountType = 'Settlement' AND CurrencyCode = @CurrencyCode",
            new { CurrencyCode = Ansi(currencyCode, 3) }, _session.Transaction, ct);

        return id ?? throw new InvalidOperationException($"There is no card settlement account in {currencyCode}; V019 creates the lira one.");
    }

    public async Task<(decimal Today, decimal ThisMonth)> SumApprovedAsync(long cardId, CancellationToken ct = default)
    {
        const string sql = IstanbulPeriods + """
            SELECT COALESCE(SUM(CASE WHEN CreatedAt >= @DayFromUtc THEN Amount END), 0) AS Today,
                   COALESCE(SUM(Amount), 0) AS ThisMonth
            FROM payments.CardAuthorisations
            WHERE CardId = @CardId AND Outcome = 'Approved' AND CreatedAt >= @MonthFromUtc
            """;

        var connection = await _session.GetConnectionAsync(ct);
        return await connection.QuerySingleAsync<(decimal, decimal)>(
            new CommandDefinition(sql, new { CardId = cardId }, _session.Transaction, cancellationToken: ct));
    }

    public async Task<StoredAuthorisation> AddAsync(NewAuthorisation authorisation, CancellationToken ct = default)
    {
        const string sql = """
            INSERT INTO payments.CardAuthorisations
                (CardId, UserId, Reference, RequestHash, Amount, CurrencyCode, Channel, MerchantName, Outcome, TransferId)
            OUTPUT INSERTED.AuthorisationId, INSERTED.CardId, INSERTED.UserId, INSERTED.Reference, INSERTED.RequestHash,
                   INSERTED.Amount, INSERTED.CurrencyCode, INSERTED.Channel, INSERTED.MerchantName, INSERTED.Outcome,
                   INSERTED.TransferId, INSERTED.CreatedAt
            VALUES (@CardId, @UserId, @Reference, @RequestHash, @Amount, @CurrencyCode, @Channel, @MerchantName, @Outcome, @TransferId)
            """;

        var connection = await _session.GetConnectionAsync(ct);
        return await connection.QuerySingleAsync<StoredAuthorisation>(new CommandDefinition(sql, new
        {
            authorisation.CardId,
            authorisation.UserId,
            Reference = Ansi(authorisation.Reference, 64),
            authorisation.RequestHash,
            authorisation.Amount,
            CurrencyCode = Ansi(authorisation.CurrencyCode, 3),
            Channel = Ansi(authorisation.Channel.ToString(), 12),
            authorisation.MerchantName,
            Outcome = Ansi(authorisation.Outcome.ToString(), 24),
            authorisation.TransferId,
        }, RequireTransaction(), cancellationToken: ct));
    }

    public async Task<IReadOnlyList<StoredAuthorisation>> ListAsync(long userId, long cardId, int take, CancellationToken ct = default)
    {
        var sql = string.Format(Select, string.Empty)
                  + " WHERE a.UserId = @UserId AND a.CardId = @CardId ORDER BY a.AuthorisationId DESC OFFSET 0 ROWS FETCH NEXT @Take ROWS ONLY";
        return await QueryAsync(sql, new { UserId = userId, CardId = cardId, Take = take }, ct);
    }

    public async Task<IReadOnlyList<StoredAuthorisation>> ListAllAsync(long userId, CancellationToken ct = default)
        => await QueryAsync(string.Format(Select, string.Empty) + " WHERE a.UserId = @UserId ORDER BY a.AuthorisationId", new { UserId = userId }, ct);

    private async Task<IReadOnlyList<StoredAuthorisation>> QueryAsync(string sql, object parameters, CancellationToken ct)
    {
        var connection = await _session.GetConnectionAsync(ct);
        return (await connection.QueryAsync<StoredAuthorisation>(
            new CommandDefinition(sql, parameters, _session.Transaction, cancellationToken: ct))).AsList();
    }

    private async Task<T?> QuerySingleAsync<T>(string sql, object parameters, SqlTransaction? transaction, CancellationToken ct)
    {
        var connection = await _session.GetConnectionAsync(ct);
        return await connection.QuerySingleOrDefaultAsync<T>(new CommandDefinition(sql, parameters, transaction, cancellationToken: ct));
    }

    private SqlTransaction RequireTransaction()
        => _session.Transaction
           ?? throw new InvalidOperationException("Card authorisations must run inside a unit of work; mark the command ITransactionalCommand.");

    private static DbString Ansi(string value, int length) => new() { Value = value, IsAnsi = true, Length = length };

    private sealed class CardRow
    {
        public long CardId { get; init; }
        public long UserId { get; init; }
        public long AccountId { get; init; }
        public string CardType { get; init; } = string.Empty;
        public string Status { get; init; } = string.Empty;
        public bool Contactless { get; init; }
        public bool OnlineUse { get; init; }
        public decimal DailyLimit { get; init; }
        public decimal MonthlyLimit { get; init; }
    }
}
