-- FrankenSPO migration script: stream 'app', version 1, 'Initial', for PostgreSQL.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
BEGIN;
SET LOCAL lock_timeout = '5000ms';
SET LOCAL standard_conforming_strings = on;
SET CONSTRAINTS ALL DEFERRED;
CREATE TABLE "app_CoCustomer" ("CompanyId" uuid NOT NULL, "Id" integer NOT NULL, "Code" character varying(20) COLLATE "C" NOT NULL, "Parent" integer, "Country" integer, PRIMARY KEY ("Id"), UNIQUE ("CompanyId", "Id"));
CREATE TABLE "app_CoCountry" ("Id" integer NOT NULL, "Name" character varying(40) COLLATE "C" NOT NULL, PRIMARY KEY ("Id"));
CREATE TABLE "app_CoTag" ("CompanyId" uuid NOT NULL, "Id" character varying(40) COLLATE "C" NOT NULL, "Name" text COLLATE "C" NOT NULL, PRIMARY KEY ("Id"), UNIQUE ("CompanyId", "Id"));
CREATE TABLE "app_CoOrder" ("CompanyId" uuid NOT NULL, "Id" integer NOT NULL, "Customer" integer, "Number" bigint NOT NULL, PRIMARY KEY ("Id"), UNIQUE ("CompanyId", "Id"));
CREATE TABLE "app_CoBranch" ("CompanyId" uuid NOT NULL, "Id" integer NOT NULL, "Country" integer NOT NULL, PRIMARY KEY ("Id"), UNIQUE ("CompanyId", "Id"));
CREATE TABLE "app_CoCustomerTags" ("CompanyId" uuid NOT NULL, "CoCustomer" integer NOT NULL, "CoTag" character varying(40) COLLATE "C" NOT NULL, PRIMARY KEY ("CompanyId", "CoCustomer", "CoTag"));
CREATE UNIQUE INDEX "ux_app_CoCustomer_CompanyId_Code" ON "app_CoCustomer" ("CompanyId", "Code");
CREATE INDEX "ix_app_CoCustomer_CompanyId_Parent" ON "app_CoCustomer" ("CompanyId", "Parent");
CREATE INDEX "ix_app_CoCustomer_Country" ON "app_CoCustomer" ("Country");
CREATE INDEX "ix_app_CoOrder_CompanyId_Customer" ON "app_CoOrder" ("CompanyId", "Customer");
CREATE UNIQUE INDEX "ux_app_CoOrder_CompanyId_Number" ON "app_CoOrder" ("CompanyId", "Number") WHERE "Number" <> 0;
CREATE UNIQUE INDEX "ux_app_CoBranch_CompanyId_Country" ON "app_CoBranch" ("CompanyId", "Country");
CREATE INDEX "ix_app_CoCustomerTags_CompanyId_CoTag" ON "app_CoCustomerTags" ("CompanyId", "CoTag");
ALTER TABLE "app_CoCustomer" ADD CONSTRAINT "fk_app_CoCustomer_CompanyId_Parent" FOREIGN KEY ("CompanyId", "Parent") REFERENCES "app_CoCustomer" ("CompanyId", "Id") DEFERRABLE INITIALLY IMMEDIATE;
ALTER TABLE "app_CoCustomer" ADD CONSTRAINT "fk_app_CoCustomer_Country" FOREIGN KEY ("Country") REFERENCES "app_CoCountry" ("Id") DEFERRABLE INITIALLY IMMEDIATE;
ALTER TABLE "app_CoOrder" ADD CONSTRAINT "fk_app_CoOrder_CompanyId_Customer" FOREIGN KEY ("CompanyId", "Customer") REFERENCES "app_CoCustomer" ("CompanyId", "Id") DEFERRABLE INITIALLY IMMEDIATE;
ALTER TABLE "app_CoBranch" ADD CONSTRAINT "fk_app_CoBranch_Country" FOREIGN KEY ("Country") REFERENCES "app_CoCountry" ("Id") DEFERRABLE INITIALLY IMMEDIATE;
ALTER TABLE "app_CoCustomerTags" ADD CONSTRAINT "fk_app_CoCustomerTags_CompanyId_CoCustomer" FOREIGN KEY ("CompanyId", "CoCustomer") REFERENCES "app_CoCustomer" ("CompanyId", "Id") DEFERRABLE INITIALLY IMMEDIATE;
ALTER TABLE "app_CoCustomerTags" ADD CONSTRAINT "fk_app_CoCustomerTags_CompanyId_CoTag" FOREIGN KEY ("CompanyId", "CoTag") REFERENCES "app_CoTag" ("CompanyId", "Id") DEFERRABLE INITIALLY IMMEDIATE;
-- EnableTenantMode: changes "app_CoCustomer", "app_CoCountry", "app_CoTag", "app_CoOrder", "app_CoBranch", "app_CoCustomerTags" (and "app_spo_sequence" when it exists) with ALTER TABLE: the tenant column "TenantId" is added and leads every key, foreign key and index.
-- The shape of each table is read from the database when Migrate runs.
SET CONSTRAINTS ALL IMMEDIATE;
COMMIT;
