CREATE TABLE [dbo].[DeclaredDefaultItem] ([Id] int NOT NULL, [Amount] int NOT NULL CONSTRAINT [df_DeclaredDefaultItem_Amount] DEFAULT (44), CONSTRAINT [pk_DeclaredDefaultItem] PRIMARY KEY CLUSTERED ([Id]));
-- FrankenSPO migration script: stream 'app', version 1, 'DeclareInitialDefault', for SQL Server.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
SET LOCK_TIMEOUT 5000;
CREATE TABLE [dbo].[DeclaredDefaultItem] ([Id] int NOT NULL, [Amount] int NOT NULL CONSTRAINT [df_DeclaredDefaultItem_Amount] DEFAULT (44), CONSTRAINT [pk_DeclaredDefaultItem] PRIMARY KEY CLUSTERED ([Id]));
COMMIT TRANSACTION;
-- FrankenSPO migration script: stream 'app', version 2, 'ChangeDeclaredDefault', for SQL Server.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
SET LOCK_TIMEOUT 5000;
EXEC sys.sp_executesql N'DECLARE @spo_default sysname, @spo_sql nvarchar(max); SELECT @spo_default = d.name FROM sys.default_constraints d JOIN sys.columns c ON c.object_id = d.parent_object_id AND c.column_id = d.parent_column_id WHERE d.parent_object_id = OBJECT_ID(N''[dbo].[DeclaredDefaultItem]'', N''U'') AND c.name = N''Amount''; IF @spo_default IS NOT NULL BEGIN SET @spo_sql = N''ALTER TABLE [dbo].[DeclaredDefaultItem] DROP CONSTRAINT '' + QUOTENAME(@spo_default); EXEC(@spo_sql); END';
ALTER TABLE [dbo].[DeclaredDefaultItem] ADD CONSTRAINT [df_DeclaredDefaultItem_Amount] DEFAULT (44) FOR [Amount];
COMMIT TRANSACTION;
