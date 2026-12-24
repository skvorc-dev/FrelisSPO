-- FrankenSPO migration script: stream 'app', version 2, 'Change', for SQL Server.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
-- This script loses data: it drops tables or columns.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
SET LOCK_TIMEOUT 5000;
DROP VIEW [dbo].[v_CoCustomerView];
-- DisableTenantMode: changes [CoCustomer], [CoCountry], [CoTag], [CoOrder], [CoBranch], [CoCustomerTags] (and [spo_sequence] when it exists) with ALTER TABLE: the tenant column [TenantId] is dropped from every key, foreign key and index, and then from the table.
-- The shape of each table is read from the database when Migrate runs.
CREATE VIEW [dbo].[v_CoCustomerView] AS SELECT [Id] AS [Id], [Code] AS [Code] FROM [dbo].[CoCustomer];
COMMIT TRANSACTION;
