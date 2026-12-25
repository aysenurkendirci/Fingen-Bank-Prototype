-- Fraud screening of completed transfers (docs/adr/0020).
--
-- The screening consumes payments.transfer-completed from the broker. Delivery is at least once, so it records each
-- message id it handled and skips one it sees again. What it finds is kept as an alert for the fraud team; the
-- customer gets a notice through the notification centre.

CREATE SCHEMA monitoring;
GO

-- Only needs to outlive redelivery; housekeeping removes ids after a week.
CREATE TABLE monitoring.HandledMessages
(
    MessageId  UNIQUEIDENTIFIER  NOT NULL CONSTRAINT PK_HandledMessages PRIMARY KEY,
    HandledAt  DATETIME2(3)      NOT NULL
);

CREATE INDEX IX_HandledMessages_HandledAt ON monitoring.HandledMessages (HandledAt);

-- TransferId has no foreign key on purpose: the alert is kept for eight years (5549 sayılı Kanun) and the transfer
-- may move to the archive (V020) without taking its alert along. No personal data here beyond the user id, so an
-- erased customer's alerts stay as they are.
CREATE TABLE monitoring.Alerts
(
    AlertId     BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Alerts PRIMARY KEY,
    TransferId  BIGINT        NOT NULL,
    UserId      BIGINT        NOT NULL CONSTRAINT FK_Alerts_Users REFERENCES dbo.Users (UserId),
    -- Comma separated rule names, e.g. 'RapidSuccession,LargeFirstPayment'.
    Flags       VARCHAR(100)  NOT NULL CONSTRAINT CK_Alerts_Flags CHECK (LEN(Flags) > 0),
    CreatedAt   DATETIME2(3)  NOT NULL,

    CONSTRAINT UQ_Alerts_Transfer UNIQUE (TransferId)
);

CREATE INDEX IX_Alerts_User ON monitoring.Alerts (UserId, CreatedAt DESC);
CREATE INDEX IX_Alerts_CreatedAt ON monitoring.Alerts (CreatedAt);
GO

-- The API adds alerts and housekeeping removes old ones; an alert is never rewritten.
GRANT SELECT, INSERT, DELETE ON SCHEMA::monitoring TO fingen_app;
DENY UPDATE ON OBJECT::monitoring.Alerts TO fingen_app;
