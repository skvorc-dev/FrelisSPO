-- FrankenSPO migration script: stream 'app', version 2, 'Change', for PostgreSQL.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
BEGIN;
SET LOCAL lock_timeout = '5000ms';
SET LOCAL standard_conforming_strings = on;
SET CONSTRAINTS ALL DEFERRED;
DROP VIEW "v_CoCustomerView";
-- EnableTenantMode: changes "CoCustomer", "CoCountry", "CoTag", "CoOrder", "CoBranch", "CoCustomerTags" (and "spo_sequence" when it exists) with ALTER TABLE: the tenant column "TenantId" is added and leads every key, foreign key and index.
-- The shape of each table is read from the database when Migrate runs.
CREATE VIEW "v_CoCustomerView" AS SELECT "Id" AS "Id", "Code" AS "Code", "TenantId" AS "TenantId" FROM "CoCustomer";
SET CONSTRAINTS ALL IMMEDIATE;
COMMIT;
