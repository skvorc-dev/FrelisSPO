SELECT [Id], [Title], [Amount] FROM [dbo].[Ledger] WHERE [TenantId] = @p0 AND (([Id] IN (@p1, @p2, @p3, @p4))) ORDER BY [Id] ASC
