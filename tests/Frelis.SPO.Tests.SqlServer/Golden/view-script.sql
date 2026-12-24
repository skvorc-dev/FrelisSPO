-- FrankenSPO migration script: stream 'app', version 2, 'Views', for SQL Server.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
SET LOCK_TIMEOUT 5000;
CREATE VIEW [dbo].[v_VcoOpenView] AS SELECT [Id] AS [Id], [Amount] AS [Amount], [Code] AS [Code] FROM [dbo].[VcoOrder] WHERE ([Amount] >= 10);
CREATE VIEW [dbo].[v_VcoOverOpenView] AS SELECT [Id] AS [Id], [Code] AS [Code] FROM [dbo].[v_VcoOpenView];
CREATE VIEW [dbo].[v_VcoTotalsView] AS SELECT [Code] AS [Id], COUNT_BIG(*) AS [Orders], COALESCE(SUM(CAST([Amount] AS bigint)), 0) AS [Total] FROM [dbo].[VcoOrder] GROUP BY [Code];
COMMIT TRANSACTION;
