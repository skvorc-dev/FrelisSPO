-- FrankenSPO migration script: stream 'app', version 2, 'Change', for SQLite.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
-- Needs SQLite 3.35.0 or later (SELECT sqlite_version()).
BEGIN;
PRAGMA defer_foreign_keys = ON;
-- EnableCompanyMode: rebuilds "app_spo_sequence" when it exists with the company column "CompanyId" behind the tenant column in its key; the counters there have no company.
-- Foreign-key enforcement must be off (PRAGMA foreign_keys = OFF before BEGIN).
-- MarkCompanyOwned: rebuilds "app_CoCustomer", "app_CoTag", "app_CoOrder", "app_CoBranch", "app_CoCustomerTags" (and every company-owned table that refers to them) with the company column "CompanyId" behind the tenant column in the company key, the references between company-owned tables and the indexes; the counters of the classes move to the company.
-- The shape of each table is read from the database when Migrate runs; foreign-key enforcement must be off (PRAGMA foreign_keys = OFF before BEGIN).
-- Check: PRAGMA foreign_key_check returns no row before the commit.
COMMIT;
