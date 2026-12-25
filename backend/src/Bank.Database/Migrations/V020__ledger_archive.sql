-- Archiving the ledger once its retention period is over (docs/adr/0019).
--
-- Commercial records are kept for ten years from the end of the year they were made in (TTK article 82). After
-- that the bank no longer needs them day to day, but it does not throw them away either: a dispute or an
-- authority's request can still ask for them. They move out of the live tables into the archive schema, which
-- the API cannot read or change. The live tables stay the size of the retention period, and a customer's
-- statement ends where the obligation ends.
--
-- Every ledger entry carries the balance after it, so removing the oldest entries leaves the remaining ones and
-- the account balance as they were; nothing has to be carried forward.
--
-- The archive tables have no foreign keys and no CHECK constraints: rows arrive through OUTPUT INTO, which does
-- not allow them, and they were checked when they were first written. A transfer's links survive as plain ids.

CREATE SCHEMA archive;
GO

CREATE TABLE archive.Transfers
(
    TransferId       BIGINT         NOT NULL CONSTRAINT PK_ArchivedTransfers PRIMARY KEY,
    UserId           BIGINT         NOT NULL,
    IdempotencyKey   VARCHAR(64)    NOT NULL,
    RequestHash      BINARY(32)     NOT NULL,
    SourceAccountId  BIGINT         NOT NULL,
    TargetAccountId  BIGINT         NOT NULL,
    Amount           DECIMAL(19,4)  NOT NULL,
    CurrencyCode     CHAR(3)        NOT NULL,
    Description      NVARCHAR(140)  NOT NULL,
    Kind             VARCHAR(10)    NOT NULL,
    CreatedAt        DATETIME2(3)   NOT NULL,
    ArchivedAt       DATETIME2(3)   NOT NULL
);

CREATE TABLE archive.LedgerEntries
(
    EntryId       BIGINT         NOT NULL CONSTRAINT PK_ArchivedLedgerEntries PRIMARY KEY,
    TransferId    BIGINT         NOT NULL,
    AccountId     BIGINT         NOT NULL,
    Side          VARCHAR(6)     NOT NULL,
    Amount        DECIMAL(19,4)  NOT NULL,
    CurrencyCode  CHAR(3)        NOT NULL,
    BalanceAfter  DECIMAL(19,4)  NOT NULL,
    CreatedAt     DATETIME2(3)   NOT NULL,
    ArchivedAt    DATETIME2(3)   NOT NULL
);

-- A request for old records asks for one account's movements.
CREATE INDEX IX_ArchivedLedgerEntries_Account ON archive.LedgerEntries (AccountId, EntryId);

CREATE TABLE archive.CardAuthorisations
(
    AuthorisationId  BIGINT         NOT NULL CONSTRAINT PK_ArchivedCardAuthorisations PRIMARY KEY,
    CardId           BIGINT         NOT NULL,
    UserId           BIGINT         NOT NULL,
    Reference        VARCHAR(64)    NOT NULL,
    RequestHash      BINARY(32)     NOT NULL,
    Amount           DECIMAL(19,4)  NOT NULL,
    CurrencyCode     CHAR(3)        NOT NULL,
    Channel          VARCHAR(12)    NOT NULL,
    MerchantName     NVARCHAR(100)  NOT NULL,
    Outcome          VARCHAR(24)    NOT NULL,
    TransferId       BIGINT         NULL,
    CreatedAt        DATETIME2(3)   NOT NULL,
    ArchivedAt       DATETIME2(3)   NOT NULL
);

CREATE TABLE archive.AutoSaveRuns
(
    GoalId             BIGINT        NOT NULL,
    TriggerTransferId  BIGINT        NOT NULL,
    TransferId         BIGINT        NULL,
    CreatedAt          DATETIME2(3)  NOT NULL,
    ArchivedAt         DATETIME2(3)  NOT NULL,

    CONSTRAINT PK_ArchivedAutoSaveRuns PRIMARY KEY (GoalId, TriggerTransferId)
);

-- A share paid in the app stays paid; only its link to the archived transfer moves here.
CREATE TABLE archive.ShareSettlements
(
    ShareId     BIGINT        NOT NULL CONSTRAINT PK_ArchivedShareSettlements PRIMARY KEY,
    TransferId  BIGINT        NOT NULL,
    ArchivedAt  DATETIME2(3)  NOT NULL
);

CREATE TABLE archive.Transactions
(
    TransactionId  BIGINT         NOT NULL CONSTRAINT PK_ArchivedTransactions PRIMARY KEY,
    AccountId      BIGINT         NOT NULL,
    Amount         DECIMAL(19,4)  NOT NULL,
    Direction      VARCHAR(10)    NOT NULL,
    Category       NVARCHAR(50)   NOT NULL,
    Description    NVARCHAR(200)  NOT NULL,
    CreatedAt      DATETIME2(3)   NOT NULL,
    ArchivedAt     DATETIME2(3)   NOT NULL
);
GO

-- Moves at most @BatchSize transfers older than @Cutoff, with their two ledger entries and everything that points
-- at them, and at most @BatchSize of the records that have no transfer to follow (declined card payments,
-- statement lines). One call is one short transaction; the caller repeats it while More is 1.
--
-- The API's login may neither delete ledger rows nor read the archive (V018), so the procedure runs as its owner
-- and the API only gets EXECUTE. Two API instances may run it at the same time: READPAST lets each take rows the
-- other has not locked, so they never move the same row twice.
CREATE PROCEDURE payments.ArchiveLedger
    @Cutoff     DATETIME2(3),
    @Now        DATETIME2(3),
    @BatchSize  INT
WITH EXECUTE AS OWNER
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    IF @BatchSize < 1
        THROW 50010, 'Batch size must be positive.', 1;

    DECLARE @Transfers TABLE (TransferId BIGINT PRIMARY KEY);
    DECLARE @MovedTransfers INT, @MovedAnswers INT, @MovedLines INT;

    BEGIN TRANSACTION;

    INSERT INTO @Transfers (TransferId)
    SELECT TOP (@BatchSize) TransferId
    FROM payments.Transfers WITH (UPDLOCK, READPAST, ROWLOCK)
    WHERE CreatedAt < @Cutoff
    ORDER BY TransferId;

    -- What points at the transfers goes first, so the foreign keys never see a missing transfer.
    DELETE r
    OUTPUT deleted.GoalId, deleted.TriggerTransferId, deleted.TransferId, deleted.CreatedAt, @Now
        INTO archive.AutoSaveRuns (GoalId, TriggerTransferId, TransferId, CreatedAt, ArchivedAt)
    FROM savings.AutoSaveRuns r
    WHERE r.TriggerTransferId IN (SELECT TransferId FROM @Transfers)
       OR r.TransferId IN (SELECT TransferId FROM @Transfers);

    UPDATE s
    SET TransferId = NULL
    OUTPUT inserted.ShareId, deleted.TransferId, @Now
        INTO archive.ShareSettlements (ShareId, TransferId, ArchivedAt)
    FROM splits.Shares s
    WHERE s.TransferId IN (SELECT TransferId FROM @Transfers);

    DELETE a
    OUTPUT deleted.AuthorisationId, deleted.CardId, deleted.UserId, deleted.Reference, deleted.RequestHash, deleted.Amount,
           deleted.CurrencyCode, deleted.Channel, deleted.MerchantName, deleted.Outcome, deleted.TransferId, deleted.CreatedAt, @Now
        INTO archive.CardAuthorisations (AuthorisationId, CardId, UserId, Reference, RequestHash, Amount,
           CurrencyCode, Channel, MerchantName, Outcome, TransferId, CreatedAt, ArchivedAt)
    FROM payments.CardAuthorisations a
    WHERE a.TransferId IN (SELECT TransferId FROM @Transfers);

    DELETE e
    OUTPUT deleted.EntryId, deleted.TransferId, deleted.AccountId, deleted.Side, deleted.Amount, deleted.CurrencyCode,
           deleted.BalanceAfter, deleted.CreatedAt, @Now
        INTO archive.LedgerEntries (EntryId, TransferId, AccountId, Side, Amount, CurrencyCode, BalanceAfter, CreatedAt, ArchivedAt)
    FROM payments.LedgerEntries e
    WHERE e.TransferId IN (SELECT TransferId FROM @Transfers);

    DELETE t
    OUTPUT deleted.TransferId, deleted.UserId, deleted.IdempotencyKey, deleted.RequestHash, deleted.SourceAccountId,
           deleted.TargetAccountId, deleted.Amount, deleted.CurrencyCode, deleted.Description, deleted.Kind, deleted.CreatedAt, @Now
        INTO archive.Transfers (TransferId, UserId, IdempotencyKey, RequestHash, SourceAccountId,
           TargetAccountId, Amount, CurrencyCode, Description, Kind, CreatedAt, ArchivedAt)
    FROM payments.Transfers t
    WHERE t.TransferId IN (SELECT TransferId FROM @Transfers);
    SET @MovedTransfers = @@ROWCOUNT;

    -- A declined card payment moved no money, and a statement line has no link to its transfer; both go by date.
    DELETE TOP (@BatchSize) FROM payments.CardAuthorisations WITH (READPAST)
    OUTPUT deleted.AuthorisationId, deleted.CardId, deleted.UserId, deleted.Reference, deleted.RequestHash, deleted.Amount,
           deleted.CurrencyCode, deleted.Channel, deleted.MerchantName, deleted.Outcome, deleted.TransferId, deleted.CreatedAt, @Now
        INTO archive.CardAuthorisations (AuthorisationId, CardId, UserId, Reference, RequestHash, Amount,
           CurrencyCode, Channel, MerchantName, Outcome, TransferId, CreatedAt, ArchivedAt)
    WHERE TransferId IS NULL AND CreatedAt < @Cutoff;
    SET @MovedAnswers = @@ROWCOUNT;

    DELETE TOP (@BatchSize) FROM dbo.Transactions WITH (READPAST)
    OUTPUT deleted.TransactionId, deleted.AccountId, deleted.Amount, deleted.Direction, deleted.Category, deleted.Description,
           deleted.CreatedAt, @Now
        INTO archive.Transactions (TransactionId, AccountId, Amount, Direction, Category, Description, CreatedAt, ArchivedAt)
    WHERE CreatedAt < @Cutoff;
    SET @MovedLines = @@ROWCOUNT;

    COMMIT;

    SELECT @MovedTransfers AS Transfers,
           @MovedAnswers + @MovedLines AS OtherRecords,
           CAST(CASE WHEN @MovedTransfers = @BatchSize OR @MovedAnswers = @BatchSize OR @MovedLines = @BatchSize
                     THEN 1 ELSE 0 END AS BIT) AS More;
END;
GO

GRANT EXECUTE ON OBJECT::payments.ArchiveLedger TO fingen_app;

-- The role has no rights on the new schema to begin with; the DENY keeps it that way if a broader grant is ever
-- added by mistake.
DENY SELECT, INSERT, UPDATE, DELETE ON SCHEMA::archive TO fingen_app;
