-- Money arriving from other banks (docs/adr/0021).
--
-- The clearing system (FAST in Turkey) tells the bank that a payment for one of its customers has been settled. The
-- bank credits the customer from its FAST clearing account, the mirror of the card settlement account (V019): card
-- payments collect there before the bank pays them on, incoming payments are drawn from here before the clearing
-- house pays the bank. Its balance is the bank's position with the clearing house and goes below zero as money comes
-- in; every customer account, and the card settlement account, still never does.

ALTER TABLE payments.Transfers DROP CONSTRAINT CK_Transfers_Kind;
ALTER TABLE payments.Transfers ADD CONSTRAINT CK_Transfers_Kind CHECK (Kind IN ('Transfer', 'Card', 'Incoming'));
GO

INSERT INTO dbo.Users (TcNo, FirstName, LastName, Email, Phone, Membership, PasswordHash)
VALUES ('00000000001', N'FinGen', N'FAST Takas', N'fast-takas@fingen.invalid', '0000000000', 'Corporate', 'AA==');

INSERT INTO dbo.Accounts (UserId, AccountType, CurrencyCode, Iban)
VALUES (SCOPE_IDENTITY(), 'Settlement', 'TRY', 'TR539999900000000000000002');
GO

-- Named by IBAN, which never changes, rather than by type: the card settlement account must stay above zero.
ALTER TABLE dbo.Accounts DROP CONSTRAINT CK_Accounts_Balance_NotNegative;
ALTER TABLE dbo.Accounts ADD CONSTRAINT CK_Accounts_Balance_NotNegative
    CHECK (Balance >= 0 OR Iban = 'TR539999900000000000000002');
GO

-- The ledger keeps the same rule. A check cannot read another table, so the account's id is written into it.
DECLARE @FastClearing BIGINT = (SELECT AccountId FROM dbo.Accounts WHERE Iban = 'TR539999900000000000000002');
DECLARE @Check NVARCHAR(400) = N'ALTER TABLE payments.LedgerEntries ADD CONSTRAINT CK_LedgerEntries_BalanceAfter
    CHECK (BalanceAfter >= 0 OR AccountId = ' + CAST(@FastClearing AS NVARCHAR(20)) + N');';

ALTER TABLE payments.LedgerEntries DROP CONSTRAINT CK_LedgerEntries_BalanceAfter;
EXEC sys.sp_executesql @Check;
GO
