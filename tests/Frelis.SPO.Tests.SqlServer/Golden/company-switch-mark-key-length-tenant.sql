DROP INDEX [ix_CoLabel_TenantId_Declared] ON [dbo].[CoLabel]
ALTER TABLE [dbo].[CoLabel] DROP CONSTRAINT [pk_CoLabel]
ALTER TABLE [dbo].[CoLabel] ADD [CompanyId] uniqueidentifier NOT NULL CONSTRAINT [df_CoLabel_CompanyId] DEFAULT CONVERT(uniqueidentifier, 'ca000000-0000-0080-7000-0195f3a00000')
ALTER TABLE [dbo].[CoLabel] DROP CONSTRAINT [df_CoLabel_CompanyId]
ALTER TABLE [dbo].[CoLabel] ALTER COLUMN [Id] nvarchar(434) COLLATE Latin1_General_100_BIN2 NOT NULL
ALTER TABLE [dbo].[CoLabel] ADD CONSTRAINT [pk_CoLabel] PRIMARY KEY CLUSTERED ([TenantId], [Id])
ALTER TABLE [dbo].[CoLabel] ADD CONSTRAINT [ux_CoLabel_TenantId_CompanyId_Id] UNIQUE NONCLUSTERED ([TenantId], [CompanyId], [Id])
CREATE NONCLUSTERED INDEX [ix_CoLabel_TenantId_CompanyId_Declared] ON [dbo].[CoLabel] ([TenantId], [CompanyId], [Declared])
