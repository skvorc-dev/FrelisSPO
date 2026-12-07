-- FrankenSPO migration script: stream 'app', version 2, 'Change', for PostgreSQL.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
-- This script loses data: it drops tables or columns.
BEGIN;
SET LOCAL lock_timeout = '5000ms';
SET LOCAL standard_conforming_strings = on;
SET CONSTRAINTS ALL DEFERRED;
DROP TABLE "app_ScGone";
SET CONSTRAINTS ALL IMMEDIATE;
COMMIT;
