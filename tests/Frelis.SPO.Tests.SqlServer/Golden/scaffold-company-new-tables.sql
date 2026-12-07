-- FrankenSPO migration script: stream 'app', version 2, 'Change', for SQL Server.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
SET LOCK_TIMEOUT 5000;
CREATE TABLE [dbo].[app_CoOrder] ([CompanyId] uniqueidentifier NOT NULL, [Id] int NOT NULL, [Customer] int NULL, [Number] bigint NOT NULL, CONSTRAINT [pk_app_CoOrder] PRIMARY KEY CLUSTERED ([Id]), CONSTRAINT [ux_app_CoOrder_CompanyId_Id] UNIQUE ([CompanyId], [Id]));
CREATE TABLE [dbo].[app_CoBranch] ([CompanyId] uniqueidentifier NOT NULL, [Id] int NOT NULL, [Country] int NOT NULL, CONSTRAINT [pk_app_CoBranch] PRIMARY KEY CLUSTERED ([Id]), CONSTRAINT [ux_app_CoBranch_CompanyId_Id] UNIQUE ([CompanyId], [Id]));
CREATE INDEX [ix_app_CoOrder_CompanyId_Customer] ON [dbo].[app_CoOrder] ([CompanyId], [Customer]);
DECLARE @spo_filter nvarchar(max) = (SELECT STRING_AGG(CONVERT(nvarchar(max), QUOTENAME(c.name) + N' IS NOT NULL'), N' AND ') WITHIN GROUP (ORDER BY k.pos) FROM (VALUES (1, N'CompanyId'), (2, N'Number')) k(pos, name) JOIN sys.columns c ON c.object_id = OBJECT_ID(N'[dbo].[app_CoOrder]') AND c.name = k.name AND c.is_nullable = 1); DECLARE @spo_sql nvarchar(max) = N'CREATE UNIQUE INDEX [ux_app_CoOrder_CompanyId_Number] ON [dbo].[app_CoOrder] ([CompanyId], [Number])' + ISNULL(N' WHERE ' + @spo_filter + N' AND [Number] <> 0', N' WHERE [Number] <> 0'); EXEC sp_executesql @spo_sql;
DECLARE @spo_filter nvarchar(max) = (SELECT STRING_AGG(CONVERT(nvarchar(max), QUOTENAME(c.name) + N' IS NOT NULL'), N' AND ') WITHIN GROUP (ORDER BY k.pos) FROM (VALUES (1, N'CompanyId'), (2, N'Country')) k(pos, name) JOIN sys.columns c ON c.object_id = OBJECT_ID(N'[dbo].[app_CoBranch]') AND c.name = k.name AND c.is_nullable = 1); DECLARE @spo_sql nvarchar(max) = N'CREATE UNIQUE INDEX [ux_app_CoBranch_CompanyId_Country] ON [dbo].[app_CoBranch] ([CompanyId], [Country])' + ISNULL(N' WHERE ' + @spo_filter, N''); EXEC sp_executesql @spo_sql;
ALTER TABLE [dbo].[app_CoOrder] ADD CONSTRAINT [fk_app_CoOrder_CompanyId_Customer] FOREIGN KEY ([CompanyId], [Customer]) REFERENCES [dbo].[app_CoCustomer] ([CompanyId], [Id]);
ALTER TABLE [dbo].[app_CoBranch] ADD CONSTRAINT [fk_app_CoBranch_Country] FOREIGN KEY ([Country]) REFERENCES [dbo].[app_CoCountry] ([Id]);
COMMIT TRANSACTION;
