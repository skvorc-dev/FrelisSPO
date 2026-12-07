-- FrankenSPO migration script: stream 'app', version 2, 'Change', for SQLite.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
-- Needs SQLite 3.35.0 or later (SELECT sqlite_version()).
BEGIN;
PRAGMA defer_foreign_keys = ON;
ALTER TABLE "app_HmNote" ADD COLUMN "spo_type" BLOB NOT NULL DEFAULT X'4A7B8C102D3E4F508A61B2C3D4E5F701';
ALTER TABLE "app_HmNote" ADD COLUMN "Level" INTEGER;
CREATE INDEX "ix_app_HmNote_spo_type" ON "app_HmNote" ("spo_type");
-- Check: PRAGMA foreign_key_check returns no row before the commit.
COMMIT;
