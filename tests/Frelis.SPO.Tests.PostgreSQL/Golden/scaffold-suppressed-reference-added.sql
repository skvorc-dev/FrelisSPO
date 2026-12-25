-- FrankenSPO migration script: stream 'app', version 2, 'Change', for PostgreSQL.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
BEGIN;
SET LOCAL lock_timeout = '5000ms';
SET LOCAL standard_conforming_strings = on;
SET CONSTRAINTS ALL DEFERRED;
ALTER TABLE "app_SrSource" ADD COLUMN "Target" integer;
-- MarkCompanyOwned: changes "app_SrSource" (and every company-owned table that refers to them) with ALTER TABLE: the company column "CompanyId" is added behind the tenant column in the company key, the references between company-owned tables and the indexes; the counters of the classes move to the company.
-- The shape of each table is read from the database when Migrate runs.
CREATE INDEX "ix_app_SrSource_Target" ON "app_SrSource" ("Target");
SET CONSTRAINTS ALL IMMEDIATE;
COMMIT;
