SELECT [Id], [Customer], [Region], [Rank], [Ledger] FROM [dbo].[Order] WHERE ([Id] IS NOT DISTINCT FROM @p0) ORDER BY [Id] ASC
