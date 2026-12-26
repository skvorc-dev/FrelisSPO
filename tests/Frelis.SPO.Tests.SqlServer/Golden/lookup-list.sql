default-order: SELECT [Id], [Name] FROM [dbo].[LkCustomer] WHERE ([IsDeleted] = CAST(0 AS bit)) ORDER BY [Name] ASC, [Id] ASC
filtered-ordered: SELECT [Id], [Name] FROM [dbo].[LkCustomer] WHERE (([Rank] > @p0) AND ([IsDeleted] = CAST(0 AS bit))) ORDER BY [Rank] DESC, [Id] ASC
