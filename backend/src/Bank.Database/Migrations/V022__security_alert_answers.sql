-- The customer answers a fraud alert (docs/adr/0020): "it was me" or "it was not me".
--
-- An alert itself is never rewritten (V021), so the answer is a row of its own, added once. It goes when its
-- alert goes, after eight years.

CREATE TABLE monitoring.AlertAnswers
(
    AlertId     BIGINT        NOT NULL CONSTRAINT PK_AlertAnswers PRIMARY KEY
                              CONSTRAINT FK_AlertAnswers_Alerts REFERENCES monitoring.Alerts (AlertId) ON DELETE CASCADE,
    Answer      VARCHAR(8)    NOT NULL CONSTRAINT CK_AlertAnswers_Answer CHECK (Answer IN ('Mine', 'NotMine')),
    AnsweredAt  DATETIME2(3)  NOT NULL
);
GO

DENY UPDATE ON OBJECT::monitoring.AlertAnswers TO fingen_app;
