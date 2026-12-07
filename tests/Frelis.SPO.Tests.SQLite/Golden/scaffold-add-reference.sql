-- FrankenSPO migration script: stream 'app', version 2, 'Change', for SQLite.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
-- Needs SQLite 3.35.0 or later (SELECT sqlite_version()).
BEGIN;
PRAGMA defer_foreign_keys = ON;
ALTER TABLE "app_ScNote" ADD COLUMN "Shelf" BLOB CONSTRAINT "fk_app_ScNote_Shelf" REFERENCES "app_ScShelf" ("Id");
CREATE INDEX "ix_app_ScNote_Shelf" ON "app_ScNote" ("Shelf");
-- Check: PRAGMA foreign_key_check returns no row before the commit.
COMMIT;
