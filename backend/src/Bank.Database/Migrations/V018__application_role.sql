-- The rights the API runs with, as a role (docs/adr/0017).
--
-- The API used to connect as the server administrator, so a flaw in it would have handed over every database on
-- the server. It now connects with a login in this role, which the migrator creates (Database:ApplicationLogin).
-- The role may read and change rows in the application's schemas, and nothing else: no schema changes, no other
-- databases, no server settings.
--
-- Rights are granted per schema, so tables and sequences added by later scripts are covered without a grant of
-- their own.

CREATE ROLE fingen_app;
GO

GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::dbo TO fingen_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::finance TO fingen_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::payments TO fingen_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::messaging TO fingen_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::savings TO fingen_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::splits TO fingen_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::compliance TO fingen_app;

-- Erasure switches system versioning off for a moment, which needs more than row rights. The procedure runs as
-- its owner (WITH EXECUTE AS OWNER), so the role only needs to be allowed to call it.
GRANT EXECUTE ON OBJECT::compliance.EraseUser TO fingen_app;

-- The ledger and the transfers are only ever added to (docs/adr/0008). The database now holds the application to
-- that: a bug or an attacker inside the API cannot rewrite a posted movement. Erasure is not affected, because it
-- runs as the owner.
DENY UPDATE, DELETE ON OBJECT::payments.LedgerEntries TO fingen_app;
DENY UPDATE, DELETE ON OBJECT::payments.Transfers TO fingen_app;

-- The API reads which scripts ran, to refuse to start on an old schema; only the migrator writes them.
DENY INSERT, UPDATE, DELETE ON OBJECT::dbo.SchemaVersions TO fingen_app;
