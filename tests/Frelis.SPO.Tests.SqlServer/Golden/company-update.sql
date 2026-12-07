UPDATE [dbo].[Ledger] SET [Title] = @p0 WHERE [TenantId] = @p1 AND [Id] = @p2 AND ([CompanyId] IN (@p3, @p4))
