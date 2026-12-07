-- FrankenSPO migration script: stream 'app', version 2, 'Change', for PostgreSQL.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
BEGIN;
SET LOCAL lock_timeout = '5000ms';
SET LOCAL standard_conforming_strings = on;
SET CONSTRAINTS ALL DEFERRED;
CREATE TABLE "app_CoOrder" ("TenantId" uuid NOT NULL, "CompanyId" uuid NOT NULL, "Id" integer NOT NULL, "Customer" integer, "Number" bigint NOT NULL, PRIMARY KEY ("TenantId", "Id"), UNIQUE ("TenantId", "CompanyId", "Id"));
CREATE TABLE "app_CoBranch" ("TenantId" uuid NOT NULL, "CompanyId" uuid NOT NULL, "Id" integer NOT NULL, "Country" integer NOT NULL, PRIMARY KEY ("TenantId", "Id"), UNIQUE ("TenantId", "CompanyId", "Id"));
CREATE INDEX "ix_app_CoOrder_TenantId_CompanyId_Customer" ON "app_CoOrder" ("TenantId", "CompanyId", "Customer");
CREATE UNIQUE INDEX "ux_app_CoOrder_TenantId_CompanyId_Number" ON "app_CoOrder" ("TenantId", "CompanyId", "Number") WHERE "Number" <> 0;
CREATE UNIQUE INDEX "ux_app_CoBranch_TenantId_CompanyId_Country" ON "app_CoBranch" ("TenantId", "CompanyId", "Country");
ALTER TABLE "app_CoOrder" ADD CONSTRAINT "fk_app_CoOrder_TenantId_CompanyId_Customer" FOREIGN KEY ("TenantId", "CompanyId", "Customer") REFERENCES "app_CoCustomer" ("TenantId", "CompanyId", "Id") DEFERRABLE INITIALLY IMMEDIATE;
ALTER TABLE "app_CoBranch" ADD CONSTRAINT "fk_app_CoBranch_TenantId_Country" FOREIGN KEY ("TenantId", "Country") REFERENCES "app_CoCountry" ("TenantId", "Id") DEFERRABLE INITIALLY IMMEDIATE;
SET CONSTRAINTS ALL IMMEDIATE;
COMMIT;
