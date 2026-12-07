-- FrankenSPO migration script: stream 'app', version 2, 'Change', for PostgreSQL.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
-- This script loses data: it drops tables or columns.
BEGIN;
SET LOCAL lock_timeout = '5000ms';
SET LOCAL standard_conforming_strings = on;
SET CONSTRAINTS ALL DEFERRED;
-- Check: the column is in no primary key, index or foreign key, or the executor refuses the drop.
ALTER TABLE "app_ScNote" DROP COLUMN "Obsolete";
SET CONSTRAINTS ALL IMMEDIATE;
COMMIT;
