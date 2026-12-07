DROP INDEX [ix_CoLabel_Declared] ON [dbo].[CoLabel]
ALTER TABLE [dbo].[CoLabel] DROP CONSTRAINT [pk_CoLabel]
ALTER TABLE [dbo].[CoLabel] ADD [CompanyId] uniqueidentifier NOT NULL CONSTRAINT [df_CoLabel_CompanyId] DEFAULT CONVERT(uniqueidentifier, 'ca000000-0000-0080-7000-0195f3a00000')
ALTER TABLE [dbo].[CoLabel] DROP CONSTRAINT [df_CoLabel_CompanyId]
ALTER TABLE [dbo].[CoLabel] ALTER COLUMN [Id] nvarchar(442) COLLATE Latin1_General_100_BIN2 NOT NULL
ALTER TABLE [dbo].[CoLabel] ADD CONSTRAINT [pk_CoLabel] PRIMARY KEY CLUSTERED ([Id])
ALTER TABLE [dbo].[CoLabel] ADD CONSTRAINT [ux_CoLabel_CompanyId_Id] UNIQUE NONCLUSTERED ([CompanyId], [Id])
CREATE NONCLUSTERED INDEX [ix_CoLabel_CompanyId_Declared] ON [dbo].[CoLabel] ([CompanyId], [Declared])
