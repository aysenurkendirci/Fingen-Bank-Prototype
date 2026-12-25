-- A session ends a fixed time after the password was typed, however often it is refreshed (docs/adr/0004).
--
-- Each refresh issues a new token, and until now each new token got the full lifetime again, so a session that
-- was used at least once every eight hours never ended. Every token now carries the moment its session began,
-- copied from token to token, and no token of a session may outlive that moment plus the maximum.
--
-- Tokens issued before this script are treated as sessions that began when they were issued.

ALTER TABLE dbo.RefreshTokens ADD SessionStartedAt DATETIME2(3) NULL;
GO

UPDATE dbo.RefreshTokens SET SessionStartedAt = CreatedAt WHERE SessionStartedAt IS NULL;
GO

ALTER TABLE dbo.RefreshTokens ALTER COLUMN SessionStartedAt DATETIME2(3) NOT NULL;
GO

ALTER TABLE dbo.RefreshTokens ADD CONSTRAINT CK_RefreshTokens_SessionStart CHECK (SessionStartedAt <= CreatedAt);
