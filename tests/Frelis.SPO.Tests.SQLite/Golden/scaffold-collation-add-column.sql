-- FrankenSPO migration script: stream 'app', version 2, 'AddNote', for SQLite.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
-- Needs SQLite 3.35.0 or later (SELECT sqlite_version()).
BEGIN;
PRAGMA defer_foreign_keys = ON;
ALTER TABLE "CoWord" ADD COLUMN "Note" TEXT COLLATE "spo_unicode";
-- Check: PRAGMA foreign_key_check returns no row before the commit.
COMMIT;
