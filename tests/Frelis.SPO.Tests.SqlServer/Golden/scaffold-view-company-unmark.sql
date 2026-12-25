-- FrankenSPO migration script: stream 'app', version 2, 'Change', for SQL Server.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
-- This script loses data: it drops tables or columns.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
SET LOCK_TIMEOUT 5000;
DROP VIEW [dbo].[v_CoCustomerView];
-- UnmarkCompanyOwned: changes [CoCustomer], [CoTag], [CoOrder], [CoBranch], [CoCustomerTags] (and every company-owned table that refers to them) with ALTER TABLE: the company column [CompanyId] is dropped from every key, foreign key and index, and then from the table; each counter series of the classes is merged at its highest next number.
-- The shape of each table is read from the database when Migrate runs.
-- DisableCompanyMode: changes [spo_sequence] when it exists with ALTER TABLE: the company column [CompanyId] is dropped from its key and then from the table; refused while a counter has a company.
-- The shape of the table is read from the database when Migrate runs.
CREATE VIEW [dbo].[v_CoCustomerView] AS SELECT [Id] AS [Id], [Code] AS [Code], [TenantId] AS [TenantId] FROM [dbo].[CoCustomer];
COMMIT TRANSACTION;
