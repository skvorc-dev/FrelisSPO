SELECT [TenantId], [CompanyId], [Id], [Title], [Amount] FROM [dbo].[Ledger] WHERE [TenantId] = @p0 AND [Id] = @p1 AND ([CompanyId] IN (@p2, @p3))
