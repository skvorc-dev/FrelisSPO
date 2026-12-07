-- FrankenSPO migration script: stream 'app', version 2, 'Change', for SQLite.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
-- Needs SQLite 3.35.0 or later (SELECT sqlite_version()).
BEGIN;
PRAGMA defer_foreign_keys = ON;
CREATE TABLE "app_CoOrder" ("CompanyId" BLOB NOT NULL, "Id" INTEGER NOT NULL, "Customer" INTEGER, "Number" INTEGER NOT NULL, PRIMARY KEY ("Id"), UNIQUE ("CompanyId", "Id"), CONSTRAINT "fk_app_CoOrder_CompanyId_Customer" FOREIGN KEY ("CompanyId", "Customer") REFERENCES "app_CoCustomer" ("CompanyId", "Id"));
CREATE TABLE "app_CoBranch" ("CompanyId" BLOB NOT NULL, "Id" INTEGER NOT NULL, "Country" INTEGER NOT NULL, PRIMARY KEY ("Id"), UNIQUE ("CompanyId", "Id"), CONSTRAINT "fk_app_CoBranch_Country" FOREIGN KEY ("Country") REFERENCES "app_CoCountry" ("Id"));
CREATE INDEX "ix_app_CoOrder_CompanyId_Customer" ON "app_CoOrder" ("CompanyId", "Customer");
CREATE UNIQUE INDEX "ux_app_CoOrder_CompanyId_Number" ON "app_CoOrder" ("CompanyId", "Number") WHERE "Number" <> 0;
CREATE UNIQUE INDEX "ux_app_CoBranch_CompanyId_Country" ON "app_CoBranch" ("CompanyId", "Country");
-- Check: PRAGMA foreign_key_check returns no row before the commit.
COMMIT;
