-- FrankenSPO migration script: stream 'app', version 1, 'Initial', for SQLite.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
-- Needs SQLite 3.35.0 or later (SELECT sqlite_version()).
BEGIN;
PRAGMA defer_foreign_keys = ON;
CREATE TABLE "app_ScShelf" ("Id" BLOB NOT NULL, "Name" TEXT NOT NULL, PRIMARY KEY ("Id"));
CREATE TABLE "app_ScNote" ("Id" BLOB NOT NULL, "Code" TEXT NOT NULL, "Memo" TEXT, "Body" TEXT NOT NULL, "Rank" INTEGER, "Shelf" BLOB, PRIMARY KEY ("Id"), CONSTRAINT "fk_app_ScNote_Shelf" FOREIGN KEY ("Shelf") REFERENCES "app_ScShelf" ("Id"));
CREATE TABLE "app_Order" ("Id" BLOB NOT NULL, "Select" TEXT, PRIMARY KEY ("Id"));
CREATE INDEX "ix_app_ScNote_Shelf" ON "app_ScNote" ("Shelf");
CREATE INDEX "ix_app_ScNote_Code" ON "app_ScNote" ("Code");
-- Check: PRAGMA foreign_key_check returns no row before the commit.
COMMIT;
