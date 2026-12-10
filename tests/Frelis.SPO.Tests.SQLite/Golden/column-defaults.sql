CREATE TABLE "DeclaredDefaultItem" ("Id" INTEGER NOT NULL, "Amount" INTEGER NOT NULL DEFAULT (40 + 2), PRIMARY KEY ("Id"));
-- FrankenSPO migration script: stream 'app', version 1, 'DeclareInitialDefault', for SQLite.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
-- Needs SQLite 3.35.0 or later (SELECT sqlite_version()).
BEGIN;
PRAGMA defer_foreign_keys = ON;
CREATE TABLE "DeclaredDefaultItem" ("Id" INTEGER NOT NULL, "Amount" INTEGER NOT NULL DEFAULT (40 + 2), PRIMARY KEY ("Id"));
-- Check: PRAGMA foreign_key_check returns no row before the commit.
COMMIT;
-- FrankenSPO migration script: stream 'app', version 2, 'ChangeDeclaredDefault', for SQLite.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
-- Needs SQLite 3.35.0 or later (SELECT sqlite_version()).
BEGIN;
PRAGMA defer_foreign_keys = ON;
-- ChangeColumnDefault: rebuilds "DeclaredDefaultItem" for the declared default on "Amount".
-- Run the generated migration class. The SQLite catalog is read at migration time.
-- Check: PRAGMA foreign_key_check returns no row before the commit.
COMMIT;
