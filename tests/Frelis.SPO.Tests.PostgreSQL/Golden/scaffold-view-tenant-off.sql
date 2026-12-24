-- FrankenSPO migration script: stream 'app', version 2, 'Change', for PostgreSQL.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
-- This script loses data: it drops tables or columns.
BEGIN;
SET LOCAL lock_timeout = '5000ms';
SET LOCAL standard_conforming_strings = on;
SET CONSTRAINTS ALL DEFERRED;
DROP VIEW "v_CoCustomerView";
-- DisableTenantMode: changes "CoCustomer", "CoCountry", "CoTag", "CoOrder", "CoBranch", "CoCustomerTags" (and "spo_sequence" when it exists) with ALTER TABLE: the tenant column "TenantId" is dropped from every key, foreign key and index, and then from the table.
-- The shape of each table is read from the database when Migrate runs.
CREATE VIEW "v_CoCustomerView" AS SELECT "Id" AS "Id", "Code" AS "Code" FROM "CoCustomer";
SET CONSTRAINTS ALL IMMEDIATE;
COMMIT;
