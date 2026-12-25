-- Card payments (docs/adr/0018).
--
-- A card processor asks whether a payment may go through. The answer, approved or not, is kept in
-- payments.CardAuthorisations; an approved payment also moves the money in the ledger, from the customer's
-- account to the bank's card settlement account, as a transfer of its own kind.

-- Card payments are transfers in the ledger, but they are not internet banking transfers: the daily transfer
-- limit must not count them, and the card has limits of its own.
ALTER TABLE payments.Transfers ADD Kind VARCHAR(10) NOT NULL
    CONSTRAINT DF_Transfers_Kind DEFAULT 'Transfer'
    CONSTRAINT CK_Transfers_Kind CHECK (Kind IN ('Transfer', 'Card'));
GO

DROP INDEX IX_Transfers_User_CreatedAt ON payments.Transfers;
CREATE INDEX IX_Transfers_User_CreatedAt
    ON payments.Transfers (UserId, CreatedAt)
    INCLUDE (CurrencyCode, Amount, TargetAccountId, Kind);
GO

-- The bank's own account that card payments are collected on before they are paid on to merchants' banks.
-- Accounts belong to a user, so the bank is one: an identity number no person can have (it starts with 0) and a
-- password hash that matches no password, so nobody can sign in as it.
ALTER TABLE dbo.Accounts DROP CONSTRAINT CK_Accounts_AccountType;
ALTER TABLE dbo.Accounts ADD CONSTRAINT CK_Accounts_AccountType
    CHECK (AccountType IN ('Demand', 'Time', 'ForeignCurrency', 'Savings', 'Settlement'));
GO

INSERT INTO dbo.Users (TcNo, FirstName, LastName, Email, Phone, Membership, PasswordHash)
VALUES ('00000000000', N'FinGen', N'Kart Takas', N'kart-takas@fingen.invalid', '0000000000', 'Corporate', 'AA==');

-- Account number 1 lies below the sequence customers' numbers come from (payments.AccountNumbers starts at 1000000).
INSERT INTO dbo.Accounts (UserId, AccountType, CurrencyCode, Iban)
VALUES (SCOPE_IDENTITY(), 'Settlement', 'TRY', 'TR809999900000000000000001');
GO

CREATE TABLE payments.CardAuthorisations
(
    AuthorisationId  BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_CardAuthorisations PRIMARY KEY,
    CardId           BIGINT         NOT NULL CONSTRAINT FK_CardAuthorisations_Cards REFERENCES dbo.Cards (CardId),
    UserId           BIGINT         NOT NULL CONSTRAINT FK_CardAuthorisations_Users REFERENCES dbo.Users (UserId),
    -- The processor's own id for the request; asking twice with it gets the first answer again.
    Reference        VARCHAR(64)    NOT NULL,
    -- SHA-256 of the request, to tell a genuine retry from a different request reusing the reference.
    RequestHash      BINARY(32)     NOT NULL,
    Amount           DECIMAL(19,4)  NOT NULL,
    CurrencyCode     CHAR(3)        NOT NULL,
    Channel          VARCHAR(12)    NOT NULL,
    MerchantName     NVARCHAR(100)  NOT NULL,
    Outcome          VARCHAR(24)    NOT NULL,
    TransferId       BIGINT         NULL CONSTRAINT FK_CardAuthorisations_Transfers REFERENCES payments.Transfers (TransferId),
    CreatedAt        DATETIME2(3)   NOT NULL CONSTRAINT DF_CardAuthorisations_CreatedAt DEFAULT SYSUTCDATETIME(),

    CONSTRAINT UQ_CardAuthorisations_Reference UNIQUE (Reference),
    CONSTRAINT CK_CardAuthorisations_Amount CHECK (Amount > 0),
    CONSTRAINT CK_CardAuthorisations_Channel CHECK (Channel IN ('InStore', 'Contactless', 'Online')),
    CONSTRAINT CK_CardAuthorisations_Outcome CHECK (Outcome IN (
        'Approved', 'CardBlocked', 'CardCancelled', 'CardTypeNotSupported', 'CurrencyNotSupported', 'OnlineDisabled', 'ContactlessDisabled',
        'DailyLimitExceeded', 'MonthlyLimitExceeded', 'AccountNotUsable', 'InsufficientFunds')),
    -- Money moved if and only if the payment was approved.
    CONSTRAINT CK_CardAuthorisations_Transfer CHECK (
        (Outcome = 'Approved' AND TransferId IS NOT NULL) OR (Outcome <> 'Approved' AND TransferId IS NULL))
);

-- The card's limits add up its approved payments of the day and the month; the customer lists them newest first.
CREATE INDEX IX_CardAuthorisations_Card_CreatedAt
    ON payments.CardAuthorisations (CardId, CreatedAt)
    INCLUDE (Amount, Outcome);
GO

-- An answer given to a processor is a record, like the ledger (V018): the API adds to it and never rewrites it.
DENY UPDATE, DELETE ON OBJECT::payments.CardAuthorisations TO fingen_app;
