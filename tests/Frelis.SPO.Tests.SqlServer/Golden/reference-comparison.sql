SELECT [Id], [Customer], [Region], [Rank], [Ledger] FROM [dbo].[Order] WHERE ([Customer] IS NOT DISTINCT FROM @p0) ORDER BY [Id] ASC
