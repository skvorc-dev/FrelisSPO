-- FrankenSPO migration script: stream 'app', version 3, 'DisableTenantMode', for SQLite.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
-- This script loses data: it drops tables or columns.
-- Needs SQLite 3.35.0 or later (SELECT sqlite_version()).
BEGIN;
PRAGMA defer_foreign_keys = ON;
-- DisableTenantMode: rebuilds "TnCustomer", "TnTag", "TnOrder", "TnPassport", "TnCustomerTags" (and "spo_sequence" when it exists) with the tenant column "TenantId" removed.
-- The shape of each table is read from the database when Migrate runs; foreign-key enforcement must be off (PRAGMA foreign_keys = OFF before BEGIN).
-- Check: PRAGMA foreign_key_check returns no row before the commit.
COMMIT;
