-- FrankenSPO migration script: stream 'app', version 2, 'Change', for SQL Server.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
SET LOCK_TIMEOUT 5000;
ALTER TABLE [dbo].[app_SrSource] ADD [Target] int NULL;
-- MarkCompanyOwned: changes [app_SrSource] (and every company-owned table that refers to them) with ALTER TABLE: the company column [CompanyId] is added behind the tenant column in the company key, the references between company-owned tables and the indexes; the counters of the classes move to the company.
-- The shape of each table is read from the database when Migrate runs.
CREATE INDEX [ix_app_SrSource_Target] ON [dbo].[app_SrSource] ([Target]);
COMMIT TRANSACTION;
