-- FrankenSPO migration script: stream 'app', version 1, 'Initial', for SQLite.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
-- Needs SQLite 3.35.0 or later (SELECT sqlite_version()).
BEGIN;
PRAGMA defer_foreign_keys = ON;
CREATE TABLE "CoWord" ("Id" BLOB NOT NULL, "CreatedAt" INTEGER NOT NULL, "ModifiedAt" INTEGER NOT NULL, "IsDeleted" INTEGER NOT NULL, "DeletedAt" INTEGER, "Version" INTEGER NOT NULL, "CreatedBy" TEXT, "ModifiedBy" TEXT, "DeletedBy" TEXT, "Word" TEXT NOT NULL COLLATE "spo_hr_hr", "Title" TEXT NOT NULL COLLATE "spo_unicode", "Code" TEXT NOT NULL COLLATE "spo_hr_hr_ci", PRIMARY KEY ("Id"));
CREATE UNIQUE INDEX "ux_CoWord_Code" ON "CoWord" ("Code");
CREATE INDEX "ix_CoWord_Word" ON "CoWord" ("Word");
-- Check: PRAGMA foreign_key_check returns no row before the commit.
COMMIT;
