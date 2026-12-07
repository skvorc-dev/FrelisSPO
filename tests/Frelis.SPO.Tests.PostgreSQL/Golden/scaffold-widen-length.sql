-- FrankenSPO migration script: stream 'app', version 2, 'Change', for PostgreSQL.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
BEGIN;
SET LOCAL lock_timeout = '5000ms';
SET LOCAL standard_conforming_strings = on;
SET CONSTRAINTS ALL DEFERRED;
DROP INDEX "ix_app_ScNote_Code";
ALTER TABLE "app_ScNote" ALTER COLUMN "Code" TYPE character varying(20) COLLATE "C";
CREATE INDEX "ix_app_ScNote_Code" ON "app_ScNote" ("Code");
SET CONSTRAINTS ALL IMMEDIATE;
COMMIT;
