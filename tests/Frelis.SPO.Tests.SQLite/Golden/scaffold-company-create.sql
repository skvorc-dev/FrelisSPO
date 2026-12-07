-- FrankenSPO migration script: stream 'app', version 1, 'Initial', for SQLite.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
-- Needs SQLite 3.35.0 or later (SELECT sqlite_version()).
BEGIN;
PRAGMA defer_foreign_keys = ON;
CREATE TABLE "app_CoCustomer" ("CompanyId" BLOB NOT NULL, "Id" INTEGER NOT NULL, "Code" TEXT NOT NULL, "Parent" INTEGER, "Country" INTEGER, PRIMARY KEY ("Id"), UNIQUE ("CompanyId", "Id"), CONSTRAINT "fk_app_CoCustomer_CompanyId_Parent" FOREIGN KEY ("CompanyId", "Parent") REFERENCES "app_CoCustomer" ("CompanyId", "Id"), CONSTRAINT "fk_app_CoCustomer_Country" FOREIGN KEY ("Country") REFERENCES "app_CoCountry" ("Id"));
CREATE TABLE "app_CoCountry" ("Id" INTEGER NOT NULL, "Name" TEXT NOT NULL, PRIMARY KEY ("Id"));
CREATE TABLE "app_CoTag" ("CompanyId" BLOB NOT NULL, "Id" TEXT NOT NULL, "Name" TEXT NOT NULL, PRIMARY KEY ("Id"), UNIQUE ("CompanyId", "Id"));
CREATE TABLE "app_CoOrder" ("CompanyId" BLOB NOT NULL, "Id" INTEGER NOT NULL, "Customer" INTEGER, "Number" INTEGER NOT NULL, PRIMARY KEY ("Id"), UNIQUE ("CompanyId", "Id"), CONSTRAINT "fk_app_CoOrder_CompanyId_Customer" FOREIGN KEY ("CompanyId", "Customer") REFERENCES "app_CoCustomer" ("CompanyId", "Id"));
CREATE TABLE "app_CoBranch" ("CompanyId" BLOB NOT NULL, "Id" INTEGER NOT NULL, "Country" INTEGER NOT NULL, PRIMARY KEY ("Id"), UNIQUE ("CompanyId", "Id"), CONSTRAINT "fk_app_CoBranch_Country" FOREIGN KEY ("Country") REFERENCES "app_CoCountry" ("Id"));
CREATE TABLE "app_CoCustomerTags" ("CompanyId" BLOB NOT NULL, "CoCustomer" INTEGER NOT NULL, "CoTag" TEXT NOT NULL, PRIMARY KEY ("CompanyId", "CoCustomer", "CoTag"), CONSTRAINT "fk_app_CoCustomerTags_CompanyId_CoCustomer" FOREIGN KEY ("CompanyId", "CoCustomer") REFERENCES "app_CoCustomer" ("CompanyId", "Id"), CONSTRAINT "fk_app_CoCustomerTags_CompanyId_CoTag" FOREIGN KEY ("CompanyId", "CoTag") REFERENCES "app_CoTag" ("CompanyId", "Id"));
CREATE UNIQUE INDEX "ux_app_CoCustomer_CompanyId_Code" ON "app_CoCustomer" ("CompanyId", "Code");
CREATE INDEX "ix_app_CoCustomer_CompanyId_Parent" ON "app_CoCustomer" ("CompanyId", "Parent");
CREATE INDEX "ix_app_CoCustomer_Country" ON "app_CoCustomer" ("Country");
CREATE INDEX "ix_app_CoOrder_CompanyId_Customer" ON "app_CoOrder" ("CompanyId", "Customer");
CREATE UNIQUE INDEX "ux_app_CoOrder_CompanyId_Number" ON "app_CoOrder" ("CompanyId", "Number") WHERE "Number" <> 0;
CREATE UNIQUE INDEX "ux_app_CoBranch_CompanyId_Country" ON "app_CoBranch" ("CompanyId", "Country");
CREATE INDEX "ix_app_CoCustomerTags_CompanyId_CoTag" ON "app_CoCustomerTags" ("CompanyId", "CoTag");
-- EnableTenantMode: rebuilds "app_CoCustomer", "app_CoCountry", "app_CoTag", "app_CoOrder", "app_CoBranch", "app_CoCustomerTags" (and "app_spo_sequence" when it exists) with the tenant column "TenantId" in front of every key and index.
-- The shape of each table is read from the database when Migrate runs; foreign-key enforcement must be off (PRAGMA foreign_keys = OFF before BEGIN).
-- Check: PRAGMA foreign_key_check returns no row before the commit.
COMMIT;
