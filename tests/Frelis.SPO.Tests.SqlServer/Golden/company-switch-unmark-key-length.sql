DROP INDEX [ix_CoLabel_CompanyId_Declared] ON [dbo].[CoLabel]
ALTER TABLE [dbo].[CoLabel] DROP CONSTRAINT [ux_CoLabel_CompanyId_Id]
ALTER TABLE [dbo].[CoLabel] DROP CONSTRAINT [pk_CoLabel]
ALTER TABLE [dbo].[CoLabel] DROP CONSTRAINT IF EXISTS [df_CoLabel_CompanyId]
ALTER TABLE [dbo].[CoLabel] DROP COLUMN [CompanyId]
ALTER TABLE [dbo].[CoLabel] ALTER COLUMN [Id] nvarchar(450) COLLATE Latin1_General_100_BIN2 NOT NULL
ALTER TABLE [dbo].[CoLabel] ADD CONSTRAINT [pk_CoLabel] PRIMARY KEY CLUSTERED ([Id])
CREATE NONCLUSTERED INDEX [ix_CoLabel_Declared] ON [dbo].[CoLabel] ([Declared])
