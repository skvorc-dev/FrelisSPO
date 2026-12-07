-- FrankenSPO migration script: stream 'app', version 1, 'Initial', for SQLite.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
-- Needs SQLite 3.35.0 or later (SELECT sqlite_version()).
BEGIN;
PRAGMA defer_foreign_keys = ON;
CREATE TABLE "app_HdDocument" ("Id" BLOB NOT NULL, "CreatedAt" INTEGER NOT NULL, "ModifiedAt" INTEGER NOT NULL, "IsDeleted" INTEGER NOT NULL, "DeletedAt" INTEGER, "Version" INTEGER NOT NULL, "CreatedBy" TEXT, "ModifiedBy" TEXT, "DeletedBy" TEXT, "spo_type" BLOB NOT NULL, "Number" TEXT NOT NULL, "Total" INTEGER, PRIMARY KEY ("Id"));
CREATE TABLE "app_HdCreditNote" ("Id" BLOB NOT NULL, "Reason" TEXT NOT NULL, "Share" INTEGER, PRIMARY KEY ("Id"), CONSTRAINT "fk_app_HdCreditNote_Id" FOREIGN KEY ("Id") REFERENCES "app_HdDocument" ("Id"));
CREATE TABLE "app_HdMemo" ("Id" BLOB NOT NULL, "Text" TEXT NOT NULL, PRIMARY KEY ("Id"));
CREATE INDEX "ix_app_HdDocument_spo_type" ON "app_HdDocument" ("spo_type");
-- Check: PRAGMA foreign_key_check returns no row before the commit.
COMMIT;
