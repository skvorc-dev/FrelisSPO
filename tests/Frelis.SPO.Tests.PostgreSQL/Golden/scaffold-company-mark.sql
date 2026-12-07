-- FrankenSPO migration script: stream 'app', version 2, 'Change', for PostgreSQL.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
BEGIN;
SET LOCAL lock_timeout = '5000ms';
SET LOCAL standard_conforming_strings = on;
SET CONSTRAINTS ALL DEFERRED;
-- EnableCompanyMode: changes "app_spo_sequence" when it exists with ALTER TABLE: the company column "CompanyId" is added behind the tenant column in its key; the counters there have no company.
-- The shape of the table is read from the database when Migrate runs.
-- MarkCompanyOwned: changes "app_CoCustomer", "app_CoTag", "app_CoOrder", "app_CoBranch", "app_CoCustomerTags" (and every company-owned table that refers to them) with ALTER TABLE: the company column "CompanyId" is added behind the tenant column in the company key, the references between company-owned tables and the indexes; the counters of the classes move to the company.
-- The shape of each table is read from the database when Migrate runs.
SET CONSTRAINTS ALL IMMEDIATE;
COMMIT;
