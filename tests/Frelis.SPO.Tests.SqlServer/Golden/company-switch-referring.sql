ALTER TABLE [dbo].[CoOrder] DROP CONSTRAINT [fk_CoOrder_Customer]
DROP INDEX [ux_CoCustomer_Code] ON [dbo].[CoCustomer]
DROP INDEX [ix_CoOrder_Customer] ON [dbo].[CoOrder]
ALTER TABLE [dbo].[CoCustomer] ADD [CompanyId] uniqueidentifier NOT NULL CONSTRAINT [df_CoCustomer_CompanyId] DEFAULT CONVERT(uniqueidentifier, 'ca000000-0000-0080-7000-0195f3a00000')
ALTER TABLE [dbo].[CoCustomer] DROP CONSTRAINT [df_CoCustomer_CompanyId]
ALTER TABLE [dbo].[CoTag] ADD [CompanyId] uniqueidentifier NOT NULL CONSTRAINT [df_CoTag_CompanyId] DEFAULT CONVERT(uniqueidentifier, 'ca000000-0000-0080-7000-0195f3a00000')
ALTER TABLE [dbo].[CoTag] DROP CONSTRAINT [df_CoTag_CompanyId]
ALTER TABLE [dbo].[CoCustomer] ADD CONSTRAINT [ux_CoCustomer_CompanyId_Id] UNIQUE NONCLUSTERED ([CompanyId], [Id])
CREATE UNIQUE NONCLUSTERED INDEX [ux_CoCustomer_CompanyId_Code] ON [dbo].[CoCustomer] ([CompanyId], [Code])
ALTER TABLE [dbo].[CoTag] ADD CONSTRAINT [ux_CoTag_CompanyId_Id] UNIQUE NONCLUSTERED ([CompanyId], [Id])
CREATE NONCLUSTERED INDEX [ix_CoOrder_CompanyId_Customer] ON [dbo].[CoOrder] ([CompanyId], [Customer])
ALTER TABLE [dbo].[CoOrder] ADD CONSTRAINT [fk_CoOrder_CompanyId_Customer] FOREIGN KEY ([CompanyId], [Customer]) REFERENCES [dbo].[CoCustomer] ([CompanyId], [Id])
