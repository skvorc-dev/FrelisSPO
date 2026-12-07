-- FrankenSPO migration script: stream 'app', version 2, 'Change', for SQLite.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
-- This script loses data: it drops tables or columns.
-- Needs SQLite 3.35.0 or later (SELECT sqlite_version()).
BEGIN;
PRAGMA defer_foreign_keys = ON;
-- Check: the column is in no primary key, index or foreign key, or SQLite refuses the drop.
ALTER TABLE "app_ScNote" DROP COLUMN "Obsolete";
-- Check: PRAGMA foreign_key_check returns no row before the commit.
COMMIT;
