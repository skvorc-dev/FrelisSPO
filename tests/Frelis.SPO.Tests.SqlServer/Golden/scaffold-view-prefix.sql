-- FrankenSPO migration script: stream 'app', version 2, 'Change', for SQL Server.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
SET LOCK_TIMEOUT 5000;
CREATE VIEW [dbo].[app_v_VdPathView] AS SELECT [t].[Id] AS [Id], [t_r2].[Name] AS [Country], [t_r1].[Name] AS [Customer] FROM [dbo].[app_VdInvoice] AS [t] LEFT JOIN [dbo].[app_VdCustomer] AS [t_r1] ON [t].[Customer] = [t_r1].[Id] LEFT JOIN [dbo].[app_VdCountry] AS [t_r2] ON [t_r1].[Country] = [t_r2].[Id] WHERE ([t].[IsDeleted] IS NOT DISTINCT FROM CAST(0 AS bit));
COMMIT TRANSACTION;
