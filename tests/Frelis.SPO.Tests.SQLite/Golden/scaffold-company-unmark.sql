-- FrankenSPO migration script: stream 'app', version 2, 'Change', for SQLite.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
-- This script loses data: it drops tables or columns.
-- Needs SQLite 3.35.0 or later (SELECT sqlite_version()).
BEGIN;
PRAGMA defer_foreign_keys = ON;
-- UnmarkCompanyOwned: rebuilds "app_CoCustomer", "app_CoTag", "app_CoOrder", "app_CoBranch", "app_CoCustomerTags" (and every company-owned table that refers to them) with the company column "CompanyId" removed; each counter series of the classes is merged at its highest next number.
-- The shape of each table is read from the database when Migrate runs; foreign-key enforcement must be off (PRAGMA foreign_keys = OFF before BEGIN).
-- DisableCompanyMode: rebuilds "app_spo_sequence" when it exists with the company column "CompanyId" removed; refused while a counter has a company.
-- Foreign-key enforcement must be off (PRAGMA foreign_keys = OFF before BEGIN).
-- Check: PRAGMA foreign_key_check returns no row before the commit.
COMMIT;
