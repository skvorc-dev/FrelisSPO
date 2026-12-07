UPDATE [dbo].[spo_sequence] SET [CompanyId] = CONVERT(uniqueidentifier, 'ca000000-0000-0080-7000-0195f3a00000') WHERE [entity_id] IN (CONVERT(uniqueidentifier, '045d4b3a-2f1d-0e8c-4f6a-7a1c3e502b4d')) AND [CompanyId] = CONVERT(uniqueidentifier, '00000000-0000-0000-0000-000000000000')
ALTER TABLE [dbo].[CoCustomer] DROP CONSTRAINT [fk_CoCustomer_Parent]
ALTER TABLE [dbo].[CoOrder] DROP CONSTRAINT [fk_CoOrder_Customer]
ALTER TABLE [dbo].[CoCustomerTags] DROP CONSTRAINT [fk_CoCustomerTags_CoCustomer]
ALTER TABLE [dbo].[CoCustomerTags] DROP CONSTRAINT [fk_CoCustomerTags_CoTag]
DROP INDEX [ix_CoCustomer_Parent] ON [dbo].[CoCustomer]
DROP INDEX [ux_CoCustomer_Code] ON [dbo].[CoCustomer]
DROP INDEX [ix_CoOrder_Customer] ON [dbo].[CoOrder]
DROP INDEX [ux_CoOrder_Number] ON [dbo].[CoOrder]
DROP INDEX [ux_CoBranch_Country] ON [dbo].[CoBranch]
DROP INDEX [ix_CoCustomerTags_CoTag] ON [dbo].[CoCustomerTags]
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
ALTER TABLE [dbo].[CoCustomer] ADD CONSTRAINT [ux_CoCustomer_CompanyId_Id] UNIQUE NONCLUSTERED ([CompanyId], [Id])
CREATE NONCLUSTERED INDEX [ix_CoCustomer_CompanyId_Parent] ON [dbo].[CoCustomer] ([CompanyId], [Parent])
CREATE UNIQUE NONCLUSTERED INDEX [ux_CoCustomer_CompanyId_Code] ON [dbo].[CoCustomer] ([CompanyId], [Code])
ALTER TABLE [dbo].[CoTag] ADD CONSTRAINT [ux_CoTag_CompanyId_Id] UNIQUE NONCLUSTERED ([CompanyId], [Id])
ALTER TABLE [dbo].[CoOrder] ADD CONSTRAINT [ux_CoOrder_CompanyId_Id] UNIQUE NONCLUSTERED ([CompanyId], [Id])
CREATE NONCLUSTERED INDEX [ix_CoOrder_CompanyId_Customer] ON [dbo].[CoOrder] ([CompanyId], [Customer])
CREATE UNIQUE NONCLUSTERED INDEX [ux_CoOrder_CompanyId_Number] ON [dbo].[CoOrder] ([CompanyId], [Number])
ALTER TABLE [dbo].[CoBranch] ADD CONSTRAINT [ux_CoBranch_CompanyId_Id] UNIQUE NONCLUSTERED ([CompanyId], [Id])
CREATE UNIQUE NONCLUSTERED INDEX [ux_CoBranch_CompanyId_Country] ON [dbo].[CoBranch] ([CompanyId], [Country]) WHERE ([Country] IS NOT NULL)
ALTER TABLE [dbo].[CoCustomerTags] ADD CONSTRAINT [pk_CoCustomerTags] PRIMARY KEY CLUSTERED ([CompanyId], [CoCustomer], [CoTag])
CREATE NONCLUSTERED INDEX [ix_CoCustomerTags_CompanyId_CoTag] ON [dbo].[CoCustomerTags] ([CompanyId], [CoTag])
ALTER TABLE [dbo].[CoCustomer] ADD CONSTRAINT [fk_CoCustomer_CompanyId_Parent] FOREIGN KEY ([CompanyId], [Parent]) REFERENCES [dbo].[CoCustomer] ([CompanyId], [Id])
ALTER TABLE [dbo].[CoOrder] ADD CONSTRAINT [fk_CoOrder_CompanyId_Customer] FOREIGN KEY ([CompanyId], [Customer]) REFERENCES [dbo].[CoCustomer] ([CompanyId], [Id])
ALTER TABLE [dbo].[CoCustomerTags] ADD CONSTRAINT [fk_CoCustomerTags_CompanyId_CoCustomer] FOREIGN KEY ([CompanyId], [CoCustomer]) REFERENCES [dbo].[CoCustomer] ([CompanyId], [Id])
ALTER TABLE [dbo].[CoCustomerTags] ADD CONSTRAINT [fk_CoCustomerTags_CompanyId_CoTag] FOREIGN KEY ([CompanyId], [CoTag]) REFERENCES [dbo].[CoTag] ([CompanyId], [Id])
