-- FrankenSPO migration script: stream 'app', version 2, 'Change', for SQLite.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
-- Needs SQLite 3.35.0 or later (SELECT sqlite_version()).
BEGIN;
PRAGMA defer_foreign_keys = ON;
CREATE TABLE "app_CoOrder" ("TenantId" BLOB NOT NULL, "CompanyId" BLOB NOT NULL, "Id" INTEGER NOT NULL, "Customer" INTEGER, "Number" INTEGER NOT NULL, PRIMARY KEY ("TenantId", "Id"), UNIQUE ("TenantId", "CompanyId", "Id"), CONSTRAINT "fk_app_CoOrder_TenantId_CompanyId_Customer" FOREIGN KEY ("TenantId", "CompanyId", "Customer") REFERENCES "app_CoCustomer" ("TenantId", "CompanyId", "Id"));
CREATE TABLE "app_CoBranch" ("TenantId" BLOB NOT NULL, "CompanyId" BLOB NOT NULL, "Id" INTEGER NOT NULL, "Country" INTEGER NOT NULL, PRIMARY KEY ("TenantId", "Id"), UNIQUE ("TenantId", "CompanyId", "Id"), CONSTRAINT "fk_app_CoBranch_TenantId_Country" FOREIGN KEY ("TenantId", "Country") REFERENCES "app_CoCountry" ("TenantId", "Id"));
CREATE INDEX "ix_app_CoOrder_TenantId_CompanyId_Customer" ON "app_CoOrder" ("TenantId", "CompanyId", "Customer");
CREATE UNIQUE INDEX "ux_app_CoOrder_TenantId_CompanyId_Number" ON "app_CoOrder" ("TenantId", "CompanyId", "Number") WHERE "Number" <> 0;
CREATE UNIQUE INDEX "ux_app_CoBranch_TenantId_CompanyId_Country" ON "app_CoBranch" ("TenantId", "CompanyId", "Country");
-- Check: PRAGMA foreign_key_check returns no row before the commit.
COMMIT;
