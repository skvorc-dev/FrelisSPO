-- FrankenSPO migration script: stream 'app', version 2, 'Change', for PostgreSQL.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
BEGIN;
SET LOCAL lock_timeout = '5000ms';
SET LOCAL standard_conforming_strings = on;
SET CONSTRAINTS ALL DEFERRED;
CREATE TABLE "app_CoOrder" ("CompanyId" uuid NOT NULL, "Id" integer NOT NULL, "Customer" integer, "Number" bigint NOT NULL, PRIMARY KEY ("Id"), UNIQUE ("CompanyId", "Id"));
CREATE TABLE "app_CoBranch" ("CompanyId" uuid NOT NULL, "Id" integer NOT NULL, "Country" integer NOT NULL, PRIMARY KEY ("Id"), UNIQUE ("CompanyId", "Id"));
CREATE INDEX "ix_app_CoOrder_CompanyId_Customer" ON "app_CoOrder" ("CompanyId", "Customer");
CREATE UNIQUE INDEX "ux_app_CoOrder_CompanyId_Number" ON "app_CoOrder" ("CompanyId", "Number") WHERE "Number" <> 0;
CREATE UNIQUE INDEX "ux_app_CoBranch_CompanyId_Country" ON "app_CoBranch" ("CompanyId", "Country");
ALTER TABLE "app_CoOrder" ADD CONSTRAINT "fk_app_CoOrder_CompanyId_Customer" FOREIGN KEY ("CompanyId", "Customer") REFERENCES "app_CoCustomer" ("CompanyId", "Id") DEFERRABLE INITIALLY IMMEDIATE;
ALTER TABLE "app_CoBranch" ADD CONSTRAINT "fk_app_CoBranch_Country" FOREIGN KEY ("Country") REFERENCES "app_CoCountry" ("Id") DEFERRABLE INITIALLY IMMEDIATE;
SET CONSTRAINTS ALL IMMEDIATE;
COMMIT;
