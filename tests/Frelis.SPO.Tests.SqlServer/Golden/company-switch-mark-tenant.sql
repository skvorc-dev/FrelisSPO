UPDATE [dbo].[spo_sequence] SET [CompanyId] = CONVERT(uniqueidentifier, 'ca000000-0000-0080-7000-0195f3a00000') WHERE [entity_id] IN (CONVERT(uniqueidentifier, '045d4b3a-2f1d-0e8c-4f6a-7a1c3e502b4d')) AND [CompanyId] = CONVERT(uniqueidentifier, '00000000-0000-0000-0000-000000000000')
ALTER TABLE [dbo].[CoCustomer] DROP CONSTRAINT [fk_CoCustomer_TenantId_Parent]
ALTER TABLE [dbo].[CoOrder] DROP CONSTRAINT [fk_CoOrder_TenantId_Customer]
ALTER TABLE [dbo].[CoCustomerTags] DROP CONSTRAINT [fk_CoCustomerTags_TenantId_CoCustomer]
ALTER TABLE [dbo].[CoCustomerTags] DROP CONSTRAINT [fk_CoCustomerTags_TenantId_CoTag]
DROP INDEX [ix_CoCustomer_TenantId_Parent] ON [dbo].[CoCustomer]
DROP INDEX [ux_CoCustomer_TenantId_Code] ON [dbo].[CoCustomer]
DROP INDEX [ix_CoOrder_TenantId_Customer] ON [dbo].[CoOrder]
DROP INDEX [ux_CoOrder_TenantId_Number] ON [dbo].[CoOrder]
DROP INDEX [ux_CoBranch_TenantId_Country] ON [dbo].[CoBranch]
DROP INDEX [ix_CoCustomerTags_TenantId_CoTag] ON [dbo].[CoCustomerTags]
ALTER TABLE [dbo].[CoCustomerTags] DROP CONSTRAINT [pk_CoCustomerTags]
ALTER TABLE [dbo].[CoCustomer] ADD [CompanyId] uniqueidentifier NOT NULL CONSTRAINT [df_CoCustomer_CompanyId] DEFAULT CONVERT(uniqueidentifier, 'ca000000-0000-0080-7000-0195f3a00000')
ALTER TABLE [dbo].[CoCustomer] DROP CONSTRAINT [df_CoCustomer_CompanyId]
ALTER TABLE [dbo].[CoTag] ADD [CompanyId] uniqueidentifier NOT NULL CONSTRAINT [df_CoTag_CompanyId] DEFAULT CONVERT(uniqueidentifier, 'ca000000-0000-0080-7000-0195f3a00000')
ALTER TABLE [dbo].[CoTag] DROP CONSTRAINT [df_CoTag_CompanyId]
ALTER TABLE [dbo].[CoOrder] ADD [CompanyId] uniqueidentifier NOT NULL CONSTRAINT [df_CoOrder_CompanyId] DEFAULT CONVERT(uniqueidentifier, 'ca000000-0000-0080-7000-0195f3a00000')
ALTER TABLE [dbo].[CoOrder] DROP CONSTRAINT [df_CoOrder_CompanyId]
ALTER TABLE [dbo].[CoBranch] ADD [CompanyId] uniqueidentifier NOT NULL CONSTRAINT [df_CoBranch_CompanyId] DEFAULT CONVERT(uniqueidentifier, 'ca000000-0000-0080-7000-0195f3a00000')
ALTER TABLE [dbo].[CoBranch] DROP CONSTRAINT [df_CoBranch_CompanyId]
ALTER TABLE [dbo].[CoCustomerTags] ADD [CompanyId] uniqueidentifier NOT NULL CONSTRAINT [df_CoCustomerTags_CompanyId] DEFAULT CONVERT(uniqueidentifier, 'ca000000-0000-0080-7000-0195f3a00000')
ALTER TABLE [dbo].[CoCustomerTags] DROP CONSTRAINT [df_CoCustomerTags_CompanyId]
ALTER TABLE [dbo].[CoCustomer] ADD CONSTRAINT [ux_CoCustomer_TenantId_CompanyId_Id] UNIQUE NONCLUSTERED ([TenantId], [CompanyId], [Id])
CREATE NONCLUSTERED INDEX [ix_CoCustomer_TenantId_CompanyId_Parent] ON [dbo].[CoCustomer] ([TenantId], [CompanyId], [Parent])
CREATE UNIQUE NONCLUSTERED INDEX [ux_CoCustomer_TenantId_CompanyId_Code] ON [dbo].[CoCustomer] ([TenantId], [CompanyId], [Code])
ALTER TABLE [dbo].[CoTag] ADD CONSTRAINT [ux_CoTag_TenantId_CompanyId_Id] UNIQUE NONCLUSTERED ([TenantId], [CompanyId], [Id])
ALTER TABLE [dbo].[CoOrder] ADD CONSTRAINT [ux_CoOrder_TenantId_CompanyId_Id] UNIQUE NONCLUSTERED ([TenantId], [CompanyId], [Id])
CREATE NONCLUSTERED INDEX [ix_CoOrder_TenantId_CompanyId_Customer] ON [dbo].[CoOrder] ([TenantId], [CompanyId], [Customer])
CREATE UNIQUE NONCLUSTERED INDEX [ux_CoOrder_TenantId_CompanyId_Number] ON [dbo].[CoOrder] ([TenantId], [CompanyId], [Number])
ALTER TABLE [dbo].[CoBranch] ADD CONSTRAINT [ux_CoBranch_TenantId_CompanyId_Id] UNIQUE NONCLUSTERED ([TenantId], [CompanyId], [Id])
CREATE UNIQUE NONCLUSTERED INDEX [ux_CoBranch_TenantId_CompanyId_Country] ON [dbo].[CoBranch] ([TenantId], [CompanyId], [Country]) WHERE ([Country] IS NOT NULL)
ALTER TABLE [dbo].[CoCustomerTags] ADD CONSTRAINT [pk_CoCustomerTags] PRIMARY KEY CLUSTERED ([TenantId], [CompanyId], [CoCustomer], [CoTag])
CREATE NONCLUSTERED INDEX [ix_CoCustomerTags_TenantId_CompanyId_CoTag] ON [dbo].[CoCustomerTags] ([TenantId], [CompanyId], [CoTag])
ALTER TABLE [dbo].[CoCustomer] ADD CONSTRAINT [fk_CoCustomer_TenantId_CompanyId_Parent] FOREIGN KEY ([TenantId], [CompanyId], [Parent]) REFERENCES [dbo].[CoCustomer] ([TenantId], [CompanyId], [Id])
ALTER TABLE [dbo].[CoOrder] ADD CONSTRAINT [fk_CoOrder_TenantId_CompanyId_Customer] FOREIGN KEY ([TenantId], [CompanyId], [Customer]) REFERENCES [dbo].[CoCustomer] ([TenantId], [CompanyId], [Id])
ALTER TABLE [dbo].[CoCustomerTags] ADD CONSTRAINT [fk_CoCustomerTags_TenantId_CompanyId_CoCustomer] FOREIGN KEY ([TenantId], [CompanyId], [CoCustomer]) REFERENCES [dbo].[CoCustomer] ([TenantId], [CompanyId], [Id])
ALTER TABLE [dbo].[CoCustomerTags] ADD CONSTRAINT [fk_CoCustomerTags_TenantId_CompanyId_CoTag] FOREIGN KEY ([TenantId], [CompanyId], [CoTag]) REFERENCES [dbo].[CoTag] ([TenantId], [CompanyId], [Id])
