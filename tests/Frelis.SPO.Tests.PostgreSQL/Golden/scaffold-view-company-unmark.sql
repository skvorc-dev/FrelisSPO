-- FrankenSPO migration script: stream 'app', version 2, 'Change', for PostgreSQL.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
-- This script loses data: it drops tables or columns.
BEGIN;
SET LOCAL lock_timeout = '5000ms';
SET LOCAL standard_conforming_strings = on;
SET CONSTRAINTS ALL DEFERRED;
DROP VIEW "v_CoCustomerView";
-- UnmarkCompanyOwned: changes "CoCustomer", "CoTag", "CoOrder", "CoBranch", "CoCustomerTags" (and every company-owned table that refers to them) with ALTER TABLE: the company column "CompanyId" is dropped from every key, foreign key and index, and then from the table; each counter series of the classes is merged at its highest next number.
-- The shape of each table is read from the database when Migrate runs.
-- DisableCompanyMode: changes "spo_sequence" when it exists with ALTER TABLE: the company column "CompanyId" is dropped from its key and then from the table; refused while a counter has a company.
-- The shape of the table is read from the database when Migrate runs.
CREATE VIEW "v_CoCustomerView" AS SELECT "Id" AS "Id", "Code" AS "Code", "TenantId" AS "TenantId" FROM "CoCustomer";
SET CONSTRAINTS ALL IMMEDIATE;
COMMIT;
