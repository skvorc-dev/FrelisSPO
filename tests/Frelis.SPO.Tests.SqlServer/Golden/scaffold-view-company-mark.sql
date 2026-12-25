-- FrankenSPO migration script: stream 'app', version 2, 'Change', for SQL Server.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
SET LOCK_TIMEOUT 5000;
DROP VIEW [dbo].[v_CoCustomerView];
-- EnableCompanyMode: changes [spo_sequence] when it exists with ALTER TABLE: the company column [CompanyId] is added behind the tenant column in its key; the counters there have no company.
-- The shape of the table is read from the database when Migrate runs.
-- MarkCompanyOwned: changes [CoCustomer], [CoTag], [CoOrder], [CoBranch], [CoCustomerTags] (and every company-owned table that refers to them) with ALTER TABLE: the company column [CompanyId] is added behind the tenant column in the company key, the references between company-owned tables and the indexes; the counters of the classes move to the company.
-- The shape of each table is read from the database when Migrate runs.
CREATE VIEW [dbo].[v_CoCustomerView] AS SELECT [Id] AS [Id], [Code] AS [Code], [TenantId] AS [TenantId], [CompanyId] AS [CompanyId] FROM [dbo].[CoCustomer];
COMMIT TRANSACTION;
